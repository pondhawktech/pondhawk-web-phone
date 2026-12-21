// Copyright (c) Pond Hawk Technologies Inc. All rights reserved.

using Pondhawk.Phone.Providers;

namespace Pondhawk.Phone.Simulation;

/// <summary>
/// Scenario handling: the simulated world reacting on its own, rather than being driven.
/// </summary>
internal sealed partial class SimulationPhoneProvider
{
    private readonly List<string> _violations = [];

    /// <summary>
    /// Everything the runtime did that the scenario did not describe.
    /// </summary>
    /// <remarks>
    /// Empty is the assertion worth making in a strict test: the runtime did exactly what the
    /// scenario said and nothing else. A test that only checks the happy path cannot tell the
    /// difference between "it dialled 1002" and "it dialled 1002 and also somewhere nobody
    /// expected".
    /// </remarks>
    public IReadOnlyList<string> ScenarioViolations
    {
        get
        {
            lock (_gate)
            {
                return [.. _violations];
            }
        }
    }

    /// <summary>Whether a scenario is describing this world.</summary>
    public bool HasScenario => _options.Scenario is not null;

    private void StartScenario()
    {
        if (_options.Scenario is not { } scenario)
        {
            return;
        }

        Control("StartScenario", null, scenario.Name);

        foreach (var inbound in scenario.Inbound)
        {
            var rule = inbound;

            Schedule(rule.At, () =>
            {
                var callId = InjectIncomingCall(rule.From);

                if (rule.AbandonAfter is { } abandonAfter)
                {
                    // The caller gives up. Worth describing, because an abandoned call is the one
                    // an agent notices missing rather than one they answered.
                    Schedule(abandonAfter, () =>
                    {
                        if (Find(callId) is { State: CallState.IncomingRinging })
                        {
                            RemoteHangUp(callId);
                        }
                    });
                }
            });
        }
    }

    /// <summary>
    /// Applies the scenario's registration outcome, if one is described.
    /// </summary>
    /// <returns><see langword="true"/> when the scenario handled it.</returns>
    private bool TryScenarioRegistration(AccountId accountId)
    {
        if (_options.Scenario is not { } scenario)
        {
            return false;
        }

        var rule = scenario.Registration;

        Schedule(rule.After, () => EmitRegistration(
            accountId,
            rule.Succeeds ? RegistrationState.Registered : RegistrationState.Failed,
            rule.Succeeds ? null : Failure(rule.FailureReason, "The scenario refuses this registration.")));

        return true;
    }

    /// <summary>
    /// Applies the scenario's response to a dialled destination, if one is described.
    /// </summary>
    /// <returns>
    /// The outcome to return, or <see langword="null"/> when the scenario has nothing to say and
    /// the ordinary behaviour applies.
    /// </returns>
    private ProviderOperationResult<ProviderCallId>? TryScenarioDial(
        AccountId accountId,
        string destination,
        CallToken token)
    {
        if (_options.Scenario is not { } scenario)
        {
            return null;
        }

        if (scenario.RuleFor(destination) is not { } rule)
        {
            if (scenario.Mode != ScenarioMode.Strict)
            {
                return null;
            }

            // Strict: a destination nobody described is a violation, not a default.
            RecordViolation($"dialled '{destination}', which the scenario does not describe");

            return ProviderOperationResult.Refused<ProviderCallId>(
                Failure(
                    PhoneFailureReason.InvalidDestination,
                    $"The scenario '{scenario.Name}' does not describe dialling '{destination}'."));
        }

        var call = NewCall(accountId, destination, token, CallState.OutgoingDialing);

        if (rule.RingAfter is { } ringAfter)
        {
            Schedule(ringAfter, () => EmitCallState(call, CallState.OutgoingRinging));
        }

        if (rule.ConnectAfter is { } connectAfter)
        {
            Schedule(connectAfter, () =>
            {
                EmitCallState(call, CallState.Connecting);
                EmitCallState(call, CallState.Connected);
            });
        }

        if (rule.FailsWith is { } failsWith)
        {
            Schedule(rule.FailsAfter, () =>
                EmitTerminated(call, CallDisposition.Failed, Failure(failsWith, "The scenario fails this call.")));
        }

        if (rule.RemoteHangUpAfter is { } hangUpAfter)
        {
            Schedule(hangUpAfter, () =>
            {
                if (!CallStateMachineIsTerminal(call.State))
                {
                    EmitTerminated(call, CallDisposition.RemoteHangUp, null);
                }
            });
        }

        return ProviderOperationResult.Success(call.Id);
    }

    /// <summary>
    /// Records that the runtime did something a strict scenario did not describe.
    /// </summary>
    private void RecordViolation(string what)
    {
        lock (_gate)
        {
            _violations.Add(what);
        }

        Control("ScenarioViolation", null, what);
    }

    /// <summary>
    /// In strict mode, an operation nobody described is refused rather than defaulted.
    /// </summary>
    /// <returns><see langword="true"/> when the operation should be refused.</returns>
    private bool IsUndescribed(SimulatedOperation operation)
    {
        if (_options.Scenario is not { Mode: ScenarioMode.Strict })
        {
            return false;
        }

        // Local operations are the phone's own doing and always permitted; a scenario describes the
        // world, not what the agent may press. Only what reaches the far end is checked, and that
        // is handled where the destination is known.
        return operation is SimulatedOperation.MakeCall;
    }

    private static bool CallStateMachineIsTerminal(CallState state) =>
        state is CallState.Disconnected or CallState.Failed;
}
