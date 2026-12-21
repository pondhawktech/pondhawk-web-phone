// Copyright (c) Pond Hawk Technologies Inc. All rights reserved.

using System.Threading.Channels;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.JSInterop;
using Pondhawk.Phone.Providers;

namespace Pondhawk.Phone.WebRtc;

/// <summary>
/// Calls from a browser: WebRTC audio, and JsSIP over a secure WebSocket to the PBX.
/// </summary>
/// <remarks>
/// <para>
/// The browser owns the microphone, the speakers and the encryption, so encryption is always on and
/// certificates are always checked, whatever <see cref="ProviderStartOptions"/> says.
/// </para>
/// <para>
/// The microphone is asked for when the phone registers, not when a call starts. Until the page may
/// use it, the browser hides the computer's address and a call would connect with no sound.
/// </para>
/// <para>One account at a time, and one browser tab at a time.</para>
/// </remarks>
internal sealed partial class WebRtcPhoneProvider : IPhoneProvider, IAudioDeviceProvider
{
    private const int EventCapacity = 1024;

    private readonly IWebRtcEngine _engine;
    private readonly WebRtcPhoneOptions _options;
    private readonly TimeProvider _time;
    private readonly ILogger _logger;
    private readonly Lock _gate = new();
    private readonly CancellationTokenSource _shutdown = new();
    private readonly Dictionary<string, Call> _calls = new(StringComparer.Ordinal);
    private readonly Registration _registration = new();
    private readonly ITimer _timer;
    private readonly Channel<ProviderEvent> _events = Channel.CreateBounded<ProviderEvent>(
        new BoundedChannelOptions(EventCapacity) { SingleReader = true, FullMode = BoundedChannelFullMode.Wait });

    private string? _userAgent;
    private long _sequence;
    private bool _started;
    private bool _stopped;
    private bool _disposed;

    /// <summary>Creates the provider. Nothing loads until it is started.</summary>
    /// <param name="javaScript">The browser that shows the app.</param>
    /// <param name="options">How to reach the PBX.</param>
    /// <param name="timeProvider">The clock.</param>
    /// <param name="logger">Where diagnostics go.</param>
    public WebRtcPhoneProvider(
        IJSRuntime javaScript,
        WebRtcPhoneOptions options,
        TimeProvider? timeProvider = null,
        ILogger<WebRtcPhoneProvider>? logger = null)
        : this(
            new JavaScriptEngine(
                javaScript ?? throw new ArgumentNullException(nameof(javaScript)),
                (options ?? throw new ArgumentNullException(nameof(options))).ModulePath),
            options,
            timeProvider,
            logger)
    {
    }

    internal WebRtcPhoneProvider(
        IWebRtcEngine engine,
        WebRtcPhoneOptions options,
        TimeProvider? timeProvider = null,
        ILogger? logger = null)
    {
        _engine = engine;
        _options = options;
        _time = timeProvider ?? TimeProvider.System;
        _logger = logger ?? NullLogger.Instance;
        _timer = _time.CreateTimer(_ => OnTimer(), null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
    }

    /// <inheritdoc />
    public string ProviderName => "webrtc";

    /// <inheritdoc />
    public Version ProviderVersion => new(1, 0, 0);

    /// <inheritdoc />
    public ProviderCapabilities Capabilities { get; } = new()
    {
        Features = PhoneFeatureSets.RequiredBaseline | PhoneFeatures.Tls | PhoneFeatures.Srtp,
        MaxConcurrentCalls = 4,
        ReportsRemoteHold = true,
        ReportsTransferProgress = true,
        OwnsRegistrationRetry = true,
        ReportsAudioDeviceChanges = true,
        SupportedDtmfTransports = DtmfTransports.Rfc2833,
    };

    /// <inheritdoc />
    public async Task StartAsync(ProviderStartOptions options, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(options);
        ObjectDisposedException.ThrowIf(_disposed, this);

        lock (_gate)
        {
            if (_started)
            {
                throw new InvalidOperationException("The WebRTC provider has already been started.");
            }

            _started = true;
            _userAgent = options.UserAgent;
        }

        await _engine.StartAsync(OnEngineEvent, cancellationToken).ConfigureAwait(false);
        Emit(new ProviderStartedEvent());
    }

    /// <inheritdoc />
    public async Task StopAsync(CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            if (!_started || _stopped)
            {
                return;
            }

            _stopped = true;
            _registration.Wanted = false;
            SetTimer(null);
        }

        await _shutdown.CancelAsync().ConfigureAwait(false);

        try
        {
            await _engine.StopAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is JSException or JSDisconnectedException)
        {
            WebRtcLog.Failed(_logger, "stop", exception);
        }

        lock (_gate)
        {
            _calls.Clear();
        }

        Emit(new ProviderStoppedEvent(null));
        _events.Writer.TryComplete();
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return;
        }

        await StopAsync(CancellationToken.None).ConfigureAwait(false);

        _disposed = true;
        _events.Writer.TryComplete();
        await _timer.DisposeAsync().ConfigureAwait(false);
        await _engine.DisposeAsync().ConfigureAwait(false);
        _shutdown.Dispose();
    }

    /// <inheritdoc />
    public IAsyncEnumerable<ProviderEvent> ReadEventsAsync(CancellationToken cancellationToken) =>
        _events.Reader.ReadAllAsync(cancellationToken);

    // ---------------------------------------------------------------------
    // Calls
    // ---------------------------------------------------------------------

    /// <inheritdoc />
    public async Task<ProviderOperationResult<ProviderCallId>> MakeCallAsync(
        AccountId accountId,
        string destination,
        CallToken token,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(destination);

        var call = new Call(Guid.NewGuid().ToString("N"), CallDirection.Outgoing) { Token = token };

        lock (_gate)
        {
            _calls[call.Id.Value] = call;
        }

        var result = await InvokeAsync("call", cancellationToken, call.Id.Value, destination).ConfigureAwait(false);

        if (result.Accepted)
        {
            return ProviderOperationResult.Success(call.Id);
        }

        lock (_gate)
        {
            _calls.Remove(call.Id.Value);
        }

        return ProviderOperationResult.Refused<ProviderCallId>(result.Failure!);
    }

    /// <inheritdoc />
    public Task<ProviderOperationResult> AnswerAsync(ProviderCallId callId, CancellationToken cancellationToken) =>
        OnCallAsync(callId, "answer", cancellationToken);

    /// <inheritdoc />
    public Task<ProviderOperationResult> RejectAsync(
        ProviderCallId callId,
        RejectReason reason,
        CancellationToken cancellationToken) =>
        OnCallAsync(callId, "reject", cancellationToken, reason switch
        {
            RejectReason.Busy => 486,
            RejectReason.TemporarilyUnavailable => 480,
            RejectReason.NotAcceptableHere => 488,
            _ => 603,
        });

    /// <inheritdoc />
    public Task<ProviderOperationResult> HangUpAsync(ProviderCallId callId, CancellationToken cancellationToken) =>
        OnCallAsync(callId, "hangUp", cancellationToken);

    /// <inheritdoc />
    public Task<ProviderOperationResult> HoldAsync(ProviderCallId callId, CancellationToken cancellationToken) =>
        OnCallAsync(callId, "hold", cancellationToken, true);

    /// <inheritdoc />
    public Task<ProviderOperationResult> ResumeAsync(ProviderCallId callId, CancellationToken cancellationToken) =>
        OnCallAsync(callId, "hold", cancellationToken, false);

    /// <inheritdoc />
    public Task<ProviderOperationResult> SetMuteAsync(
        ProviderCallId callId,
        MuteDirections directions,
        CancellationToken cancellationToken) =>
        OnCallAsync(
            callId,
            "mute",
            cancellationToken,
            directions.HasFlag(MuteDirections.Outgoing),
            directions.HasFlag(MuteDirections.Incoming));

    /// <inheritdoc />
    public Task<ProviderOperationResult> SendDtmfAsync(
        ProviderCallId callId,
        DtmfRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (request.Digit == DtmfDigit.Flash)
        {
            return Task.FromResult(ProviderOperationResult.Refused(
                PhoneFailureReason.Unsupported, "A browser cannot send a hook-flash."));
        }

        var tone = request.Digit switch
        {
            DtmfDigit.Star => "*",
            DtmfDigit.Hash => "#",
            >= DtmfDigit.A => ((char)('A' + (request.Digit - DtmfDigit.A))).ToString(),
            _ => ((char)('0' + (int)request.Digit)).ToString(),
        };

        return OnCallAsync(
            callId, "dtmf", cancellationToken, tone, (int)(request.Duration ?? DtmfTone.DefaultDuration).TotalMilliseconds);
    }

    /// <inheritdoc />
    public Task<ProviderOperationResult> SetRecordingAsync(
        ProviderCallId callId,
        bool enabled,
        CancellationToken cancellationToken) =>
        OnCallAsync(callId, "record", cancellationToken, enabled);

    // ---------------------------------------------------------------------
    // Devices
    // ---------------------------------------------------------------------

    /// <inheritdoc />
    public async Task<IReadOnlyList<AudioDevice>> GetDevicesAsync(CancellationToken cancellationToken)
    {
        var found = await _engine.GetDevicesAsync(cancellationToken).ConfigureAwait(false);
        return [.. found.Devices.Select(ToDevice)];
    }

    /// <inheritdoc />
    public async Task<EffectiveAudioDevices> GetEffectiveDevicesAsync(CancellationToken cancellationToken)
    {
        var found = await _engine.GetDevicesAsync(cancellationToken).ConfigureAwait(false);

        return new EffectiveAudioDevices(Find(found.Input, true), Find(found.Output, false), RingDevice: null);

        AudioDevice? Find(string id, bool input) =>
            found.Devices.FirstOrDefault(device => device.Id == id && device.Input == input) is { } device
                ? ToDevice(device)
                : null;
    }

    /// <inheritdoc />
    public Task<ProviderOperationResult> SelectDevicesAsync(
        AudioDeviceSelection selection,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(selection);
        return InvokeAsync("selectDevices", cancellationToken, selection.InputDeviceId, selection.OutputDeviceId);
    }

    private static AudioDevice ToDevice(EngineDevice device) => new(
        device.Id,
        device.Name.Length > 0 ? device.Name : device.Input ? "Default microphone" : "Default speaker",
        device.Input ? AudioDeviceKind.Input : AudioDeviceKind.Output,
        IsDefault: device.Id == "default",
        IsAvailable: true,
        new Dictionary<string, string>(StringComparer.Ordinal));

    // ---------------------------------------------------------------------
    // Talking to the engine
    // ---------------------------------------------------------------------

    private async Task<ProviderOperationResult> OnCallAsync(
        ProviderCallId callId,
        string operation,
        CancellationToken cancellationToken,
        params object?[] arguments)
    {
        lock (_gate)
        {
            if (!_calls.ContainsKey(callId.Value))
            {
                return ProviderOperationResult.Refused(PhoneFailureReason.NotFound, $"No call {callId}.");
            }
        }

        return await InvokeAsync(operation, cancellationToken, [callId.Value, .. arguments]).ConfigureAwait(false);
    }

    private Task<ProviderOperationResult> InvokeAsync(
        string operation,
        CancellationToken cancellationToken,
        params object?[] arguments) =>
        GuardAsync(operation, () => _engine.InvokeAsync(operation, cancellationToken, arguments));

    private async Task<ProviderOperationResult> GuardAsync(string operation, Func<Task<EngineRefusal?>> action)
    {
        if (!_started || _stopped)
        {
            return ProviderOperationResult.Refused(PhoneFailureReason.InvalidState, "The phone is not running.");
        }

        try
        {
            if (await action().ConfigureAwait(false) is not { } refusal)
            {
                return ProviderOperationResult.Success();
            }

            WebRtcLog.Refused(_logger, operation, refusal.Reason, refusal.Message);
            return ProviderOperationResult.Refused(refusal.Reason, refusal.Message);
        }
        catch (Exception exception) when (exception is JSException or JSDisconnectedException)
        {
            WebRtcLog.Failed(_logger, operation, exception);
            return ProviderOperationResult.Refused(PhoneFailureReason.ProviderFault, "The browser could not do this.");
        }
    }

    /// <summary>Asks the engine for something nobody is waiting on. Failures are logged.</summary>
    private void Send(string operation, params object?[] arguments) =>
        _ = SendAsync(operation, arguments);

    private async Task SendAsync(string operation, object?[] arguments)
    {
        try
        {
            await InvokeAsync(operation, _shutdown.Token, arguments).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is OperationCanceledException or ObjectDisposedException)
        {
            // Shutting down.
        }
    }

    private void Emit(ProviderEvent providerEvent)
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            // The sequence advances even when the event is dropped, so the runtime sees the gap.
            var stamped = providerEvent with
            {
                Sequence = new ProviderEventSequence(++_sequence),
                Timestamp = _time.GetUtcNow(),
            };

            if (!_events.Writer.TryWrite(stamped) && !_stopped)
            {
                WebRtcLog.Dropped(_logger, providerEvent.GetType().Name);
            }
        }
    }
}
