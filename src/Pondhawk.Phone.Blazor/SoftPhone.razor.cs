// Copyright (c) Pond Hawk Technologies Inc. All rights reserved.

using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.JSInterop;

namespace Pondhawk.Phone.Blazor;

/// <summary>
/// The phone. Put it in the app's layout, outside the page body, so it stays while pages change.
/// </summary>
/// <remarks>
/// It shows what <see cref="IPhoneClient"/> reports and submits commands to it, and nothing else:
/// removing it from the page does not end a call. It also plays the sounds (D-6), because no
/// provider does.
/// </remarks>
public partial class SoftPhone
{
    private readonly CancellationTokenSource _closing = new();
    private IReadOnlyList<AudioDevice> _devices = [];
    private AudioDeviceSelection _saved = new();
    private IJSObjectReference? _script;
    private IDisposable? _listening;
    private (bool Notify, PhoneShortcuts? Keys)? _applied;
    private DotNetObjectReference<SoftPhone>? _self;
    private (string Name, string? Device)? _sound;
    private bool _guarded;
    private bool _soundBlocked;
    private bool _showDevices;
    private bool _addCall;
    private string _number = string.Empty;

    /// <summary>
    /// Raised once for each incoming call when it starts to ring. Use it to show who is calling.
    /// </summary>
    /// <remarks>A call the phone refuses by itself, because both lines are busy, is not announced.</remarks>
    /// <remarks>
    /// It is also raised while the agent is on another call. To open the caller's page, use
    /// <see cref="OnCallAnswered"/>, which does not take the agent away from the page of the call they are on.
    /// </remarks>
    [Parameter]
    public EventCallback<PhoneCallSnapshot> OnIncomingCall { get; set; }

    /// <summary>
    /// Raised once for each incoming call when the agent answers it: the time to open the caller's page.
    /// </summary>
    [Parameter]
    public EventCallback<PhoneCallSnapshot> OnCallAnswered { get; set; }

    /// <summary>
    /// Whether the phone floats in the corner behind a button. When off, it is always open and sits
    /// where it is placed.
    /// </summary>
    [Parameter]
    public bool Floating { get; set; } = true;

    /// <summary>
    /// Whether a call that rings while the app's page is hidden shows a notification. The browser asks the agent once,
    /// the first time they click in the phone; clicking the notification brings the page forward. Off by default.
    /// </summary>
    [Parameter]
    public bool NotifyCalls { get; set; }

    /// <summary>
    /// Keys that answer, hang up, mute and hold from anywhere in the app, such as <see cref="PhoneShortcuts.Default"/>.
    /// None by default. The phone's buttons name their keys to screen readers.
    /// </summary>
    [Parameter]
    public PhoneShortcuts? Shortcuts { get; set; }

    private PhoneSnapshot? Snapshot => Phone.CurrentSnapshot;

    private RegistrationSnapshot? Registration =>
        Snapshot?.Registrations.FirstOrDefault(r => r.AccountId == AccountId.Primary);

    private bool IsReady =>
        Phone.ConnectionState == PhoneConnectionState.Connected &&
        Registration?.State is RegistrationState.Registered or RegistrationState.Refreshing;

    private string Status =>
        IsReady ? PhoneText.Of(Snapshot!)
        : Registration?.State is null or RegistrationState.Unregistered && PhoneText.Of(Ui.SignIn?.State) is { } signIn ? signIn
        : PhoneText.Of(Phone.ConnectionState, Registration);

    // What the closed phone shows beside the timer. Muted first: an agent who forgot it talks to nobody.
    private IEnumerable<string> CallNotes
    {
        get
        {
            if (Snapshot?.IsMuted == true)
            {
                yield return "Muted";
            }

            if (LiveCalls.Any(c => c.HoldState.HasFlag(HoldState.LocalHeld)))
            {
                yield return "On hold";
            }

            if (LiveCalls.Any(c => c.Recording.State == RecordingState.Recording))
            {
                yield return "Recording";
            }
        }
    }

    // The button's name says what it shows, so that a screen reader says the same.
    private string LauncherLabel =>
        LiveCalls.Any(c => c.ConnectedAt is not null) ? $"Open the phone: on a call{string.Concat(CallNotes.Select(n => ", " + n))}"
        : LiveCalls.Any(c => c.State == CallState.IncomingRinging) ? "Open the phone: incoming call"
        : $"Open the phone: {Status}";

    private async Task RemedyAsync()
    {
        if (Ui.SignIn is null)
        {
            Navigation.Refresh(forceReload: true);
            return;
        }

        await Ui.SignInAgainAsync();
    }

    private bool TakesCalls => IsReady && Snapshot!.Availability == PhoneAvailability.Available;

    /// <summary>The calls on a line, the ones that ring first. A call refused without a line is not shown.</summary>
    private IEnumerable<PhoneCallSnapshot> ShownCalls => (Snapshot?.Calls ?? [])
        .Where(call => call.LineNumber is not null)
        .OrderBy(call => call.IsTerminal ? 2 : call.State == CallState.IncomingRinging ? 0 : 1)
        .ThenBy(call => call.LineNumber);

    private IEnumerable<PhoneCallSnapshot> LiveCalls => ShownCalls.Where(call => !call.IsTerminal);

    private bool HasFreeLine => Snapshot is { } snapshot && LiveCalls.Count() < snapshot.Lines.Count;

    private AttendedTransferSnapshot? Transfer => Snapshot?.AttendedTransfers.FirstOrDefault(transfer =>
        transfer.State is not (AttendedTransferState.Completed or AttendedTransferState.Cancelled or AttendedTransferState.Failed));

    private EffectiveAudioDevices InEffect => Snapshot?.AudioDevices ?? new EffectiveAudioDevices(null, null, null);

    private IReadOnlyList<AudioDevice> Inputs => [.. _devices.Where(d => d.Kind == AudioDeviceKind.Input)];

    private IReadOnlyList<AudioDevice> Outputs => [.. _devices.Where(d => d.Kind != AudioDeviceKind.Input)];

    /// <summary>One of <see cref="Shortcuts"/> was pressed. Called by the script.</summary>
    /// <param name="action">answer, hangUp, mute or hold.</param>
    /// <returns>When the phone has been asked.</returns>
    [JSInvokable]
    public Task Shortcut(string action)
    {
        var calls = LiveCalls.ToList();
        var talking = calls.FirstOrDefault(c => c is { State: CallState.Connected, HoldState: HoldState.None });
        var held = calls.Where(c => c.State == CallState.Connected && c.HoldState.HasFlag(HoldState.LocalHeld)).ToList();
        Task<CommandResult>? asked = action switch
        {
            "answer" when calls.FirstOrDefault(c => c is { State: CallState.IncomingRinging, LineNumber: not null }) is { } ringing
                => Phone.AnswerAsync(ringing.Id),
            "hangUp" when (talking ?? calls.FirstOrDefault(c => c.Direction == CallDirection.Outgoing && c.ConnectedAt is null)) is { } call
                => Phone.HangUpAsync(call.Id),
            "mute" when talking is not null => Phone.SetMutedAsync(!Snapshot!.IsMuted),
            "hold" when talking is not null => Phone.HoldAsync(talking.Id),
            "hold" when held is [var only] => Phone.SwitchToAsync(only.Id),
            _ => null,
        };

        return asked ?? Task.CompletedTask;
    }

    /// <summary>The browser allows sound now. Called by the script.</summary>
    [JSInvokable]
    public void SoundAllowed()
    {
        _soundBlocked = false;
        StateHasChanged();
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        Phone.SnapshotChanged -= OnSnapshotChanged;
        Phone.ConnectionStateChanged -= OnConnectionChanged;
        Ui.Changed -= Redraw;
        _listening?.Dispose();
        await _closing.CancelAsync();

        if (_script is not null)
        {
            try
            {
                await _script.InvokeVoidAsync("stop");
                await _script.DisposeAsync();
            }
            catch (JSDisconnectedException)
            {
                // The page is gone, and its sounds with it.
            }
        }

        _self?.Dispose();
        _closing.Dispose();
        GC.SuppressFinalize(this);
    }

    /// <inheritdoc />
    protected override void OnInitialized()
    {
        // Set up by AddWebPhone, the phone starts with its user interface. An app that set it up itself starts it.
        _ = Services.GetService<PhoneStartup>()?.StartAsync();
        Phone.SnapshotChanged += OnSnapshotChanged;
        Phone.ConnectionStateChanged += OnConnectionChanged;
        Ui.Changed += Redraw;
    }

    /// <inheritdoc />
    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        if (!firstRender)
        {
            return;
        }

        _self = DotNetObjectReference.Create(this);
        var script = await JavaScript.InvokeAsync<IJSObjectReference>(
            "import", "./_content/Pondhawk.Phone.Blazor/phone.js");
        var saved = await script.InvokeAsync<string?[]?>("loadDevices");

        if (saved is [var input, var output, var ring])
        {
            _saved = new AudioDeviceSelection(input, output, ring);
        }

        _soundBlocked = !await script.InvokeAsync<bool>("start", _self);

        if (_closing.IsCancellationRequested)
        {
            await script.DisposeAsync();
            return;
        }

        _script = script;
        _listening = Feed.Subscribe(new Listener(this));
        await ApplyOptionsAsync();
        await UpdateSoundAsync();
        StateHasChanged();
    }

    private void OnSnapshotChanged(object? sender, PhoneSnapshot snapshot) => _ = InvokeAsync(async () =>
    {
        StateHasChanged();
        await UpdateSoundAsync();
    });

    private void OnConnectionChanged(object? sender, PhoneConnectionState state) => Redraw();

    private void Redraw() => _ = InvokeAsync(StateHasChanged);

    // ---------------------------------------------------------------------
    // What happens, as opposed to what is
    // ---------------------------------------------------------------------

    // The phone tells this component what happens as it tells the app's own listeners: each in its own queue, so
    // a slow listener of the app's delays nothing here. Not called on the renderer, hence InvokeAsync.
    private sealed class Listener(SoftPhone owner) : IPhoneListener
    {
        public Task OnEventAsync(PhoneActivity activity, CancellationToken cancellationToken) =>
            owner._closing.IsCancellationRequested ? Task.CompletedTask : owner.InvokeAsync(() => owner.HandleAsync(activity));
    }

    private async Task HandleAsync(PhoneActivity activity)
    {
        switch (activity)
        {
            case PhoneNotice notice:
                Ui.Show(notice.Message, notice.Severity);
                break;

            case CallStarted started:
                await AnnounceAsync(started.Call);
                break;

            case CallAnswered { Call: { Direction: CallDirection.Incoming } answered } when Ui.TryAnnounceAnswer(answered.Id):
                await ClearNotificationAsync(answered.Id);
                await InvokeAppAsync(OnCallAnswered, answered);
                break;

            case CallEnded ended:
                await ClearNotificationAsync(ended.Call.Id);
                Ui.Forget(ended.Call.Id);
                break;

            case CallTransferred transferred:
                ShowTransferred(transferred.Destination);
                break;

            // The browser names its devices only after it has allowed the microphone, and that
            // happens while registering.
            case RegistrationChanged { Registration.State: RegistrationState.Registered }:
                await LoadDevicesAsync();
                break;

            case AudioDevicesChanged changed:
                _devices = changed.Devices;
                await ApplySavedDevicesAsync();
                StateHasChanged();
                break;

            default:
                break;
        }
    }

    private async Task ClearNotificationAsync(CallId call)
    {
        if (NotifyCalls && _script is not null)
        {
            await _script.InvokeVoidAsync("clearNotification", call.Value.ToString());
        }
    }

    private void ShowTransferred(string destination) =>
        Ui.Show($"Transferred to {PhoneNumber.ToDisplay(destination)}.", PhoneNoticeSeverity.Information);

    /// <inheritdoc />
    protected override async Task OnParametersSetAsync()
    {
        if ((NotifyCalls, Shortcuts) != _applied && _script is not null)
        {
            await ApplyOptionsAsync();
        }
    }

    private async Task ApplyOptionsAsync()
    {
        _applied = (NotifyCalls, Shortcuts);
        if (NotifyCalls)
        {
            await _script!.InvokeVoidAsync("allowNotifications");
        }

        await _script!.InvokeVoidAsync("shortcuts", Shortcuts is { } keys
            ? new Dictionary<string, string?> { ["answer"] = keys.Answer, ["hangUp"] = keys.HangUp, ["mute"] = keys.Mute, ["hold"] = keys.Hold }
            : null);
    }

    private async Task AnnounceAsync(PhoneCallSnapshot call)
    {
        if (call is not { State: CallState.IncomingRinging, LineNumber: not null } || !Ui.TryAnnounce(call.Id))
        {
            return;
        }

        Ui.Open();
        if (NotifyCalls && _script is not null)
        {
            var number = PhoneNumber.ToDisplay(call.RemoteParty.Number);
            await _script.InvokeVoidAsync(
                "notifyCall", call.Id.Value.ToString(), "Incoming call", call.RemoteParty.DisplayName is { Length: > 0 } name ? $"{name}, {number}" : number);
        }

        await InvokeAppAsync(OnIncomingCall, call);
    }

    private async Task InvokeAppAsync(EventCallback<PhoneCallSnapshot> callback, PhoneCallSnapshot call)
    {
        try
        {
            await callback.InvokeAsync(call);
        }
#pragma warning disable CA1031 // The app's own code failed. The app must hear of it, and the phone must go on.
        catch (Exception exception)
#pragma warning restore CA1031
        {
            await DispatchExceptionAsync(exception);
        }
    }

    // ---------------------------------------------------------------------
    // Sounds
    // ---------------------------------------------------------------------

    /// <summary>Which sound belongs to the state of the phone now, and where it must be heard.</summary>
    internal static (string Name, string? Device)? SoundFor(PhoneSnapshot? snapshot)
    {
        if (snapshot is null)
        {
            return null;
        }

        var devices = snapshot.AudioDevices;

        if (snapshot.Calls.Any(c => c is
            { State: CallState.IncomingRinging, LineNumber: not null, PendingOperation: CallOperation.None }))
        {
            // During a conversation a full ring on the room speakers would go into the microphone.
            return snapshot.Calls.Any(c => c.OwnsLocalAudio)
                ? ("waiting", devices.OutputDevice?.Id)
                : ("ring", devices.RingDevice?.Id);
        }

        // The far end is ringing and has sent no sound of its own, so the caller would hear nothing.
        return snapshot.Calls.Any(c => c.State == CallState.OutgoingRinging) &&
               !snapshot.Calls.Any(c => c.OwnsLocalAudio)
            ? ("ringback", devices.OutputDevice?.Id)
            : null;
    }

    private async Task UpdateSoundAsync()
    {
        if (_script is null || _closing.IsCancellationRequested)
        {
            return;
        }

        var sound = SoundFor(Snapshot);
        var live = LiveCalls.Any();

        if (!live)
        {
            _addCall = false;
        }

        if (live != _guarded)
        {
            _guarded = live;
            await _script.InvokeVoidAsync("guard", live);
        }

        if (sound == _sound)
        {
            return;
        }

        // Set before the call: another change may arrive while the browser is working on this one.
        _sound = sound;

        if (sound is not { } next)
        {
            await _script.InvokeVoidAsync("stopSound");
        }
        else if (!await _script.InvokeAsync<bool>("play", next.Name, next.Device))
        {
            _soundBlocked = true;
            StateHasChanged();
        }
    }

    private async Task TestRingtoneAsync()
    {
        if (_script is not null && _sound is null)
        {
            await _script.InvokeAsync<bool>("play", "test", InEffect.RingDevice?.Id);
        }
    }

    // ---------------------------------------------------------------------
    // Devices
    // ---------------------------------------------------------------------

    private async Task ToggleDevices()
    {
        _showDevices = !_showDevices;

        if (_showDevices)
        {
            await LoadDevicesAsync();
        }
    }

    private async Task LoadDevicesAsync()
    {
        if (Phone.ConnectionState != PhoneConnectionState.Connected)
        {
            return;
        }

        try
        {
            _devices = await Phone.GetAudioDevicesAsync(_closing.Token);
            await ApplySavedDevicesAsync();
            StateHasChanged();
        }
        catch (Exception exception) when (exception is OperationCanceledException or InvalidOperationException)
        {
            // The phone stopped meanwhile. The list is read again when it is back.
        }
    }

    private async Task SelectDeviceAsync(AudioDeviceSelection selection)
    {
        if (!await Ui.RunAsync(() => Phone.SelectAudioDevicesAsync(selection)))
        {
            return;
        }

        _saved = new AudioDeviceSelection(
            selection.InputDeviceId ?? _saved.InputDeviceId,
            selection.OutputDeviceId ?? _saved.OutputDeviceId,
            selection.RingDeviceId ?? _saved.RingDeviceId);

        if (_script is not null)
        {
            await _script.InvokeVoidAsync(
                "saveDevices", _saved.InputDeviceId, _saved.OutputDeviceId, _saved.RingDeviceId);
        }
    }

    /// <summary>
    /// Chooses the user's devices again. The phone forgets them when the page reloads, and falls
    /// back to another device when one is unplugged.
    /// </summary>
    private async Task ApplySavedDevicesAsync()
    {
        var wanted = new AudioDeviceSelection(
            Missing(_saved.InputDeviceId, InEffect.InputDevice, Inputs),
            Missing(_saved.OutputDeviceId, InEffect.OutputDevice, Outputs),
            Missing(_saved.RingDeviceId, InEffect.RingDevice, Outputs));

        if (wanted != new AudioDeviceSelection())
        {
            await Phone.SelectAudioDevicesAsync(wanted, _closing.Token);
        }

        static string? Missing(string? saved, AudioDevice? inEffect, IReadOnlyList<AudioDevice> present) =>
            saved is not null && saved != inEffect?.Id && present.Any(device => device.Id == saved) ? saved : null;
    }

    private async Task DialAsync()
    {
        // Enter submits the form even while the button is disabled.
        if (IsReady && await Ui.CallAsync(_number))
        {
            (_number, _addCall) = (string.Empty, false);
        }
    }
}
