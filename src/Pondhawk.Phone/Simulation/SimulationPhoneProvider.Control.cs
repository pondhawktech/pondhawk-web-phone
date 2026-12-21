// Copyright (c) Pond Hawk Technologies Inc. All rights reserved.

using Pondhawk.Phone.Providers;

namespace Pondhawk.Phone.Simulation;

/// <summary>
/// The controller: everything the far end, the network and the hardware can do to us.
/// </summary>
/// <remarks>
/// Separated from the <see cref="IPhoneProvider"/> surface on purpose. The runtime can never call
/// any of this, which is the point — these are the things that happen <em>to</em> a phone, at
/// moments nobody chose.
/// </remarks>
internal sealed partial class SimulationPhoneProvider
{
    /// <summary>An inbound call arrives.</summary>
    /// <param name="from">Who is calling.</param>
    /// <param name="accountId">Which identity it arrives on.</param>
    /// <returns>The simulated stack's identifier for the new call.</returns>
    public ProviderCallId InjectIncomingCall(string from, AccountId? accountId = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(from);

        var call = NewCall(accountId ?? AccountId.Primary, from, token: null, CallState.IncomingRinging);
        Control("InjectIncomingCall", call.Id, from);

        Emit(new IncomingCallEvent(call.AccountId, call.RemoteParty)
        {
            CallId = call.Id,
            RecordingId = _options.RecordsCalls ? call.Id.Value : null,
        });

        return call.Id;
    }

    /// <summary>The far end starts alerting an outbound call.</summary>
    /// <param name="callId">The call.</param>
    public void RemoteRinging(ProviderCallId callId) =>
        WithCall(callId, "RemoteRinging", call => EmitCallState(call, CallState.OutgoingRinging));

    /// <summary>The far end answers.</summary>
    /// <param name="callId">The call.</param>
    public void RemoteAnswer(ProviderCallId callId) =>
        WithCall(callId, "RemoteAnswer", call =>
        {
            EmitCallState(call, CallState.Connecting);
            EmitCallState(call, CallState.Connected);
        });

    /// <summary>The far end hangs up.</summary>
    /// <param name="callId">The call.</param>
    public void RemoteHangUp(ProviderCallId callId) =>
        WithCall(callId, "RemoteHangUp", call => EmitTerminated(call, CallDisposition.RemoteHangUp, null));

    /// <summary>The call fails.</summary>
    /// <param name="callId">The call.</param>
    /// <param name="reason">Why it failed.</param>
    /// <param name="message">A description of the failure.</param>
    public void RemoteFailure(ProviderCallId callId, PhoneFailureReason reason, string message) =>
        WithCall(callId, "RemoteFailure", call =>
            EmitTerminated(call, CallDisposition.Failed, PhoneFailure.Create(reason, message)));

    /// <summary>The far end places us on hold.</summary>
    /// <param name="callId">The call.</param>
    public void RemoteHold(ProviderCallId callId) =>
        WithCall(callId, "RemoteHold", call => EmitHold(call, call.HoldState | HoldState.RemoteHeld));

    /// <summary>The far end takes us off hold.</summary>
    /// <param name="callId">The call.</param>
    public void RemoteUnhold(ProviderCallId callId) =>
        WithCall(callId, "RemoteUnhold", call => EmitHold(call, call.HoldState & ~HoldState.RemoteHeld));

    /// <summary>The PBX says something about recording.</summary>
    /// <param name="callId">The call.</param>
    /// <param name="state">What is true now.</param>
    /// <param name="recordingId">The id, when it is not the call's own, as after an attended transfer.</param>
    /// <param name="failure">Why a request was refused.</param>
    public void ReportRecording(
        ProviderCallId callId, RecordingState state, string? recordingId = null, PhoneFailure? failure = null) =>
        WithCall(callId, "ReportRecording", call => EmitRecording(call, state, recordingId, failure));

    /// <summary>Forces a registration into a given state, as a registrar or the network might.</summary>
    /// <param name="accountId">The identity.</param>
    /// <param name="state">The state to report.</param>
    /// <param name="failure">The failure to report, when the state is a failing one.</param>
    public void SetRegistrationState(AccountId accountId, RegistrationState state, PhoneFailure? failure = null)
    {
        Control("SetRegistrationState", null, state.ToString());
        EmitRegistration(accountId, state, failure);
    }

    /// <summary>
    /// Registers again, as the real phone does each minute. With <see cref="RegistrationRequest.IsCurrent"/>, it asks
    /// first, and stops with <see cref="PhoneFailureReason.InUseElsewhere"/> when the app says no.
    /// </summary>
    /// <param name="accountId">The identity.</param>
    public async Task RenewRegistrationAsync(AccountId accountId)
    {
        Control("RenewRegistration", null, accountId.Value);
        ProviderRegistrationOptions? login;

        lock (_gate)
        {
            login = _logins.GetValueOrDefault(accountId);
        }

        if (login?.IsCurrent is not { } isCurrent)
        {
            return;
        }

        bool current;

        try
        {
            current = await isCurrent(CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            current = true; // As the real phone: an app that cannot answer does not stop the calls.
        }

        if (!current)
        {
            lock (_gate)
            {
                _logins.Remove(accountId);
            }

            EmitRegistration(
                accountId,
                RegistrationState.Failed,
                Failure(PhoneFailureReason.InUseElsewhere, "This phone is in use on another computer."));
        }
    }

    /// <summary>Replaces the set of audio devices, as a plug or an unplug would.</summary>
    /// <param name="devices">The devices now present.</param>
    public void SetAudioDevices(IReadOnlyList<AudioDevice> devices)
    {
        ArgumentNullException.ThrowIfNull(devices);

        lock (_gate)
        {
            _devices = devices;
        }

        Control("SetAudioDevices", null, devices.Count.ToString(System.Globalization.CultureInfo.InvariantCulture));
        Emit(new ProviderAudioDevicesChangedEvent(devices));
    }

    /// <summary>Removes a device, as unplugging a headset would.</summary>
    /// <param name="deviceId">The device that disappeared.</param>
    public void RemoveAudioDevice(string deviceId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(deviceId);

        IReadOnlyList<AudioDevice> remaining;
        lock (_gate)
        {
            remaining = [.. _devices.Where(device => !string.Equals(device.Id, deviceId, StringComparison.Ordinal))];
        }

        SetAudioDevices(remaining);
    }

    /// <summary>The network goes away.</summary>
    public void LoseNetwork()
    {
        lock (_gate)
        {
            _networkAvailable = false;
        }

        Control("LoseNetwork", null, null);
        Emit(new ProviderHealthChangedEvent(
            ProviderHealth.Degraded,
            PhoneFailure.Create(PhoneFailureReason.NetworkUnavailable, "The network is unavailable.")));
    }

    /// <summary>The network comes back.</summary>
    public void RestoreNetwork()
    {
        lock (_gate)
        {
            _networkAvailable = true;
        }

        Control("RestoreNetwork", null, null);
        Emit(new ProviderHealthChangedEvent(ProviderHealth.Healthy, null));
    }

    /// <summary>Arms a fault.</summary>
    /// <param name="fault">What should go wrong, and how often.</param>
    public void ArmFault(SimulatedFault fault)
    {
        ArgumentNullException.ThrowIfNull(fault);

        lock (_gate)
        {
            _faults.Add(fault);
        }

        Control("ArmFault", null, $"{fault.Operation}:{fault.Kind}");
    }

    /// <summary>
    /// Emits an arbitrary event with correct sequencing, including one that makes no sense.
    /// </summary>
    /// <remarks>
    /// For asserting that the runtime validates transitions rather than trusting them. A stack
    /// that has lost track of a call will happily report it moving backwards, and the runtime has
    /// to survive that with a person listening on the line.
    /// </remarks>
    /// <param name="providerEvent">The event to emit.</param>
    public void EmitUnsolicited(ProviderEvent providerEvent)
    {
        ArgumentNullException.ThrowIfNull(providerEvent);

        Control("EmitUnsolicited", providerEvent.CallId, providerEvent.GetType().Name);
        Emit(providerEvent);
    }

    /// <summary>
    /// Repeats the last event verbatim, sequence number and all.
    /// </summary>
    /// <remarks>
    /// A contract violation on purpose. Real stacks repeat themselves under retransmission, and
    /// the runtime's claim that it survives duplicates should be tested rather than trusted.
    /// </remarks>
    public void EmitDuplicateOfLastEvent()
    {
        ProviderEvent? last;
        lock (_gate)
        {
            last = _lastEvent;
        }

        if (last is null)
        {
            return;
        }

        Control("EmitDuplicateOfLastEvent", last.CallId, last.GetType().Name);
        _events.Writer.TryWrite(last);
    }

    /// <summary>
    /// Emits an event stamped with a sequence the runtime has already passed.
    /// </summary>
    /// <remarks>
    /// The out-of-order case. A runtime that applied this would move a call backwards through its
    /// own state machine.
    /// </remarks>
    /// <param name="providerEvent">The event to emit late.</param>
    /// <param name="sequence">The stale position to stamp it with.</param>
    public void EmitStaleEvent(ProviderEvent providerEvent, long sequence)
    {
        ArgumentNullException.ThrowIfNull(providerEvent);

        Control("EmitStaleEvent", providerEvent.CallId, providerEvent.GetType().Name);

        _events.Writer.TryWrite(providerEvent with
        {
            Sequence = new ProviderEventSequence(sequence),
            Timestamp = _time.GetUtcNow(),
        });
    }

    /// <summary>Every call the simulated stack knows about, in the order it learned of them.</summary>
    public IReadOnlyList<ProviderCallId> KnownCalls
    {
        get
        {
            lock (_gate)
            {
                return [.. _calls.Values.Select(call => call.Id)];
            }
        }
    }

    /// <summary>
    /// Finds the simulated call to or from a number.
    /// </summary>
    /// <remarks>
    /// Naming the party is how a test should identify a call. Indexing into <see cref="KnownCalls"/>
    /// by position looks equivalent and is not: that is a dictionary, so once any call has been
    /// forgotten the order is no longer the order things happened in.
    /// </remarks>
    /// <param name="remoteNumber">The number at the far end.</param>
    /// <returns>The call, or <see langword="null"/> when the stack has none to that number.</returns>
    public ProviderCallId? FindByRemoteNumber(string remoteNumber)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(remoteNumber);

        lock (_gate)
        {
            foreach (var call in _calls.Values)
            {
                if (string.Equals(call.RemoteParty.Number, remoteNumber, StringComparison.Ordinal))
                {
                    return call.Id;
                }
            }
        }

        return null;
    }

    /// <summary>The state the simulated stack believes a call is in.</summary>
    /// <param name="callId">The call.</param>
    /// <returns>Its state, or <see langword="null"/> when the stack has never heard of it.</returns>
    public CallState? StateOf(ProviderCallId callId) => Find(callId)?.State;

    /// <summary>Which directions of a call are muted, as the simulated stack sees it.</summary>
    /// <param name="callId">The call.</param>
    /// <returns>The muted directions, or <see langword="null"/> when the call is unknown.</returns>
    public MuteDirections? MuteOf(ProviderCallId callId) => Find(callId)?.Muted;

    /// <summary>The DTMF digits sent on a call, in order.</summary>
    /// <param name="callId">The call.</param>
    /// <returns>The digits, empty when the call is unknown.</returns>
    public IReadOnlyList<DtmfDigit> DtmfSentOn(ProviderCallId callId) =>
        [.. Find(callId)?.DtmfSent.Select(request => request.Digit) ?? []];

    /// <summary>The DTMF requests sent on a call, in order, with whatever duration was asked for.</summary>
    /// <param name="callId">The call.</param>
    /// <returns>The requests, empty when the call is unknown.</returns>
    public IReadOnlyList<DtmfRequest> DtmfRequestsOn(ProviderCallId callId) => Find(callId)?.DtmfSent ?? [];

    private void WithCall(ProviderCallId callId, string what, Action<SimulatedCall> action)
    {
        var call = Find(callId);
        if (call is null)
        {
            throw new InvalidOperationException($"The simulated stack has no call '{callId}'.");
        }

        Control(what, callId, null);
        action(call);
    }

    private void Control(string what, ProviderCallId? callId, string? detail)
    {
        lock (_gate)
        {
            _history.Add(new SimulationHistoryEntry(
                _time.GetUtcNow(),
                SimulationHistoryKind.Control,
                what,
                callId?.Value,
                detail));
        }
    }
}
