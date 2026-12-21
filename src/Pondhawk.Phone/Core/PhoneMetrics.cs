// Copyright (c) Pond Hawk Technologies Inc. All rights reserved.

using System.Diagnostics.Metrics;

namespace Pondhawk.Phone.Core;

/// <summary>
/// What the phone measures.
/// </summary>
/// <remarks>
/// <para>
/// Defined against <see cref="System.Diagnostics.Metrics"/> rather than any exporter, per
/// D-3: instrumenting costs nothing without a listener, and where the numbers go can be
/// decided when somebody needs to read them.
/// </para>
/// <para>
/// Instruments are cheap and no-ops when nobody is listening, so the runtime records unconditionally
/// rather than guarding each call site.
/// </para>
/// </remarks>
internal sealed class PhoneMetrics : IDisposable
{
    /// <summary>The meter name to subscribe to.</summary>
    public const string MeterName = "Pondhawk.Phone";

    private readonly Meter _meter;
    private readonly Counter<long> _registrationAttempts;
    private readonly Counter<long> _registrationSuccesses;
    private readonly Counter<long> _registrationFailures;
    private readonly Counter<long> _callsStarted;
    private readonly Counter<long> _holdFailures;
    private readonly Counter<long> _resumeFailures;
    private readonly Counter<long> _blindTransferAttempts;
    private readonly Counter<long> _blindTransferOutcomes;
    private readonly Counter<long> _attendedTransferAttempts;
    private readonly Counter<long> _attendedTransferOutcomes;
    private readonly Counter<long> _providerRestarts;
    private readonly Counter<long> _nativeFaults;
    private readonly Counter<long> _audioDeviceFailures;
    private readonly Histogram<double> _callSetupSeconds;
    private readonly Histogram<double> _callSeconds;
    private readonly Histogram<double> _commandMilliseconds;

    /// <summary>Creates the instruments.</summary>
    /// <param name="activeCalls">Reports how many calls are in progress when observed.</param>
    public PhoneMetrics(Func<int> activeCalls)
    {
        ArgumentNullException.ThrowIfNull(activeCalls);

        _meter = new Meter(MeterName);

        _registrationAttempts = _meter.CreateCounter<long>("pondhawk.phone.registration.attempts");
        _registrationSuccesses = _meter.CreateCounter<long>("pondhawk.phone.registration.successes");
        _registrationFailures = _meter.CreateCounter<long>("pondhawk.phone.registration.failures");
        _callsStarted = _meter.CreateCounter<long>("pondhawk.phone.calls.started");
        _holdFailures = _meter.CreateCounter<long>("pondhawk.phone.hold.failures");
        _resumeFailures = _meter.CreateCounter<long>("pondhawk.phone.resume.failures");
        _blindTransferAttempts = _meter.CreateCounter<long>("pondhawk.phone.transfer.blind.attempts");
        _blindTransferOutcomes = _meter.CreateCounter<long>("pondhawk.phone.transfer.blind.outcomes");
        _attendedTransferAttempts = _meter.CreateCounter<long>("pondhawk.phone.transfer.attended.attempts");
        _attendedTransferOutcomes = _meter.CreateCounter<long>("pondhawk.phone.transfer.attended.outcomes");
        _providerRestarts = _meter.CreateCounter<long>("pondhawk.phone.provider.restarts");
        _nativeFaults = _meter.CreateCounter<long>("pondhawk.phone.provider.native_faults");
        _audioDeviceFailures = _meter.CreateCounter<long>("pondhawk.phone.audio.device_failures");

        _callSetupSeconds = _meter.CreateHistogram<double>(
            "pondhawk.phone.call.setup.duration", "s", "Dial or ring until the call connected.");

        _callSeconds = _meter.CreateHistogram<double>(
            "pondhawk.phone.call.duration", "s", "Connected until the call ended.");

        _commandMilliseconds = _meter.CreateHistogram<double>(
            "pondhawk.phone.command.latency", "ms", "Submission until the command was accepted or refused.");

        _meter.CreateObservableUpDownCounter("pondhawk.phone.calls.active", activeCalls);
    }

    /// <summary>Records a registration attempt.</summary>
    public void RegistrationAttempted() => _registrationAttempts.Add(1);

    /// <summary>Records a registration reaching a settled state.</summary>
    /// <param name="state">The state reached.</param>
    public void RegistrationSettled(RegistrationState state)
    {
        if (state == RegistrationState.Registered)
        {
            _registrationSuccesses.Add(1);
        }
        else if (state is RegistrationState.Failed or RegistrationState.Retrying)
        {
            _registrationFailures.Add(1);
        }
    }

    /// <summary>Records a call beginning.</summary>
    /// <param name="direction">Which way it went.</param>
    public void CallStarted(CallDirection direction) =>
        _callsStarted.Add(1, new KeyValuePair<string, object?>("direction", direction.ToString()));

    /// <summary>Records how long a call took to connect.</summary>
    /// <param name="setup">Time from creation to connection.</param>
    public void CallConnected(TimeSpan setup) => _callSetupSeconds.Record(setup.TotalSeconds);

    /// <summary>Records a call ending.</summary>
    /// <param name="duration">How long it was connected, when it was.</param>
    /// <param name="disposition">How it ended.</param>
    public void CallEnded(TimeSpan? duration, CallDisposition disposition)
    {
        if (duration is { } connected)
        {
            _callSeconds.Record(
                connected.TotalSeconds,
                new KeyValuePair<string, object?>("disposition", disposition.ToString()));
        }
    }

    /// <summary>Records an operation the provider refused or never confirmed.</summary>
    /// <param name="operation">Which operation.</param>
    /// <param name="reason">Why it failed.</param>
    public void OperationFailed(CallOperation operation, PhoneFailureReason reason)
    {
        var tag = new KeyValuePair<string, object?>("reason", reason.ToString());

        switch (operation)
        {
            case CallOperation.Holding:
                _holdFailures.Add(1, tag);
                break;

            case CallOperation.Resuming:
                _resumeFailures.Add(1, tag);
                break;

            default:
                break;
        }

        if (reason == PhoneFailureReason.NativeFault)
        {
            _nativeFaults.Add(1);
        }

        if (reason == PhoneFailureReason.AudioDeviceUnavailable)
        {
            _audioDeviceFailures.Add(1);
        }
    }

    /// <summary>Records a blind transfer being attempted.</summary>
    public void BlindTransferAttempted() => _blindTransferAttempts.Add(1);

    /// <summary>Records how a blind transfer ended.</summary>
    /// <param name="state">The settled state.</param>
    public void BlindTransferSettled(BlindTransferState state) =>
        _blindTransferOutcomes.Add(1, new KeyValuePair<string, object?>("outcome", state.ToString()));

    /// <summary>Records an attended transfer being started.</summary>
    public void AttendedTransferAttempted() => _attendedTransferAttempts.Add(1);

    /// <summary>Records how an attended transfer ended.</summary>
    /// <param name="state">The settled state.</param>
    public void AttendedTransferSettled(AttendedTransferState state) =>
        _attendedTransferOutcomes.Add(1, new KeyValuePair<string, object?>("outcome", state.ToString()));

    /// <summary>Records the provider restarting.</summary>
    public void ProviderRestarted() => _providerRestarts.Add(1);

    /// <summary>Records how long a command took to be accepted or refused.</summary>
    /// <param name="elapsed">The time taken.</param>
    /// <param name="commandType">Which command.</param>
    /// <param name="outcome">What the runtime decided.</param>
    public void CommandCompleted(TimeSpan elapsed, string commandType, CommandOutcome outcome) =>
        _commandMilliseconds.Record(
            elapsed.TotalMilliseconds,
            new KeyValuePair<string, object?>("command", commandType),
            new KeyValuePair<string, object?>("outcome", outcome.ToString()));

    /// <inheritdoc />
    public void Dispose() => _meter.Dispose();
}
