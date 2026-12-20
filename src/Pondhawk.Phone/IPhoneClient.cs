// Copyright (c) Pond Hawk Technologies Inc. All rights reserved.

namespace Pondhawk.Phone;

/// <summary>The client's relationship with the phone.</summary>
public enum PhoneConnectionState
{
    /// <summary>Not connected and not trying.</summary>
    Disconnected = 0,

    /// <summary>Attempting to reach the phone.</summary>
    Connecting = 1,

    /// <summary>Connected; contract negotiated and snapshot hydrated.</summary>
    Connected = 2,

    /// <summary>The connection was lost and is being re-established.</summary>
    Reconnecting = 3,

    /// <summary>
    /// The phone is reachable but its contract version is not one this client can speak.
    /// </summary>
    Incompatible = 4
}

/// <summary>
/// The whole telephone, as an application sees it.
/// </summary>
/// <remarks>
/// <para>
/// Every method here submits a command and returns as soon as the phone has accepted or refused it.
/// None of them waits for the telephony operation to finish. Callers observe outcomes through
/// <see cref="SnapshotChanged"/>, <see cref="CurrentSnapshot"/> and <see cref="ReadEventsAsync"/>,
/// never by assuming a submitted command succeeded.
/// </para>
/// <para>
/// <b>A consumer is never required to run a loop.</b> The implementation owns a background pump
/// that reads the phone and keeps <see cref="CurrentSnapshot"/> current whether or not anything is
/// listening. Most consumers are user interfaces, and a user interface that had to drain an
/// enumerator to stay correct would be one modal dialog away from showing stale call state.
/// </para>
/// <para>
/// <see cref="ReadEventsAsync"/> is therefore optional. Use it for consumers that care about the
/// transition rather than the state — a screen-pop needs "a call arrived", not "there is a call".
/// A reader that falls behind is resynchronized on its own; it never disturbs the connection or
/// any other reader.
/// </para>
/// <para>
/// Nothing in this interface exposes SIP, SDP, RTP, or any provider or native concept.
/// </para>
/// </remarks>
public interface IPhoneClient : IAsyncDisposable
{
    /// <summary>The client's current relationship with the phone.</summary>
    PhoneConnectionState ConnectionState { get; }

    /// <summary>
    /// The most recent authoritative state, or <see langword="null"/> before the first hydration.
    /// </summary>
    PhoneSnapshot? CurrentSnapshot { get; }

    /// <summary>
    /// Raised whenever <see cref="CurrentSnapshot"/> changes. This is the binding surface for a
    /// user interface.
    /// </summary>
    /// <remarks>
    /// Raised on a background thread. An implementation may accept a scheduler at construction so
    /// a user interface receives these on its own dispatcher; without one, the handler is
    /// responsible for marshalling.
    /// </remarks>
    event EventHandler<PhoneSnapshot>? SnapshotChanged;

    /// <summary>Raised whenever <see cref="ConnectionState"/> changes.</summary>
    /// <remarks>Raised on a background thread, under the same rule as <see cref="SnapshotChanged"/>.</remarks>
    event EventHandler<PhoneConnectionState>? ConnectionStateChanged;

    /// <summary>
    /// Begins connecting to the phone, and completes when the first snapshot has been hydrated.
    /// </summary>
    /// <remarks>
    /// Calling this is optional. An implementation connects and reconnects in the background with
    /// backoff, reporting progress through <see cref="ConnectionStateChanged"/>, so an app can
    /// start and render before the phone is reachable. Await this only when the caller genuinely
    /// needs to wait — a user interface should not.
    /// </remarks>
    /// <param name="cancellationToken">Cancels the attempt.</param>
    /// <returns>A task that completes when the client is connected.</returns>
    Task ConnectAsync(CancellationToken cancellationToken = default);

    /// <summary>Disconnects without affecting calls in progress on the phone.</summary>
    /// <param name="cancellationToken">Cancels the attempt.</param>
    /// <returns>A task that completes when the client has disconnected.</returns>
    Task DisconnectAsync(CancellationToken cancellationToken = default);

    /// <summary>Registers an agent identity.</summary>
    /// <param name="request">The identity and its credential.</param>
    /// <param name="cancellationToken">Cancels the submission.</param>
    /// <returns>Whether the phone accepted the command.</returns>
    Task<CommandResult> RegisterAsync(RegistrationRequest request, CancellationToken cancellationToken = default);

    /// <summary>Unregisters an agent identity.</summary>
    /// <param name="accountId">The identity to unregister.</param>
    /// <param name="cancellationToken">Cancels the submission.</param>
    /// <returns>Whether the phone accepted the command.</returns>
    Task<CommandResult> UnregisterAsync(AccountId accountId, CancellationToken cancellationToken = default);

    /// <summary>Places a call.</summary>
    /// <param name="request">Where to call and from which identity.</param>
    /// <param name="cancellationToken">Cancels the submission.</param>
    /// <returns>The identifier of the new call, when the command was accepted.</returns>
    Task<CommandResult<CallId>> MakeCallAsync(DialRequest request, CancellationToken cancellationToken = default);

    /// <summary>Answers a ringing call, holding the active call first where policy requires it.</summary>
    /// <param name="callId">The call to answer.</param>
    /// <param name="cancellationToken">Cancels the submission.</param>
    /// <returns>Whether the phone accepted the command.</returns>
    Task<CommandResult> AnswerAsync(CallId callId, CancellationToken cancellationToken = default);

    /// <summary>Rejects a ringing call.</summary>
    /// <param name="callId">The call to reject.</param>
    /// <param name="cancellationToken">Cancels the submission.</param>
    /// <returns>Whether the phone accepted the command.</returns>
    Task<CommandResult> RejectAsync(CallId callId, CancellationToken cancellationToken = default);

    /// <summary>Ends a call.</summary>
    /// <param name="callId">The call to end.</param>
    /// <param name="cancellationToken">Cancels the submission.</param>
    /// <returns>Whether the phone accepted the command.</returns>
    Task<CommandResult> HangUpAsync(CallId callId, CancellationToken cancellationToken = default);

    /// <summary>Places a call on hold.</summary>
    /// <param name="callId">The call to hold.</param>
    /// <param name="cancellationToken">Cancels the submission.</param>
    /// <returns>Whether the phone accepted the command.</returns>
    Task<CommandResult> HoldAsync(CallId callId, CancellationToken cancellationToken = default);

    /// <summary>Takes a call off hold.</summary>
    /// <param name="callId">The call to resume.</param>
    /// <param name="cancellationToken">Cancels the submission.</param>
    /// <returns>Whether the phone accepted the command.</returns>
    Task<CommandResult> ResumeAsync(CallId callId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Makes a call the active one, holding whichever call currently owns local audio.
    /// </summary>
    /// <param name="callId">The call to switch to.</param>
    /// <param name="cancellationToken">Cancels the submission.</param>
    /// <returns>Whether the phone accepted the command.</returns>
    Task<CommandResult> SwitchToAsync(CallId callId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Mutes or unmutes the local microphone. Mute is a property of the phone, not of a call; the
    /// phone applies it to whichever call owns local audio.
    /// </summary>
    /// <param name="muted">Whether the microphone should be muted.</param>
    /// <param name="cancellationToken">Cancels the submission.</param>
    /// <returns>Whether the phone accepted the command.</returns>
    Task<CommandResult> SetMutedAsync(bool muted, CancellationToken cancellationToken = default);

    /// <summary>
    /// Asks the PBX to record a call, or to pause the recording. The call's
    /// <see cref="PhoneCallSnapshot.Recording"/> says what the PBX really does.
    /// </summary>
    /// <param name="callId">The call.</param>
    /// <param name="enabled">Whether to record. Recording again after a pause adds to the same file.</param>
    /// <param name="cancellationToken">Cancels the submission.</param>
    /// <returns>Whether the phone accepted the command. It does not mean that the PBX records.</returns>
    Task<CommandResult> SetRecordingAsync(CallId callId, bool enabled, CancellationToken cancellationToken = default);

    /// <summary>
    /// Switches do-not-disturb on or off. Inbound calls are refused while it is on; calls already
    /// in progress are unaffected, and outbound dialling still works.
    /// </summary>
    /// <remarks>
    /// The phone enforces this, not the app, because the phone is what answers the network — it has
    /// to do the right thing even with no user interface on screen. The runtime does not remember the setting
    /// across a restart, so an app that owns the preference re-asserts it on reconnect.
    /// </remarks>
    /// <param name="enabled">Whether inbound calls should be refused.</param>
    /// <param name="cancellationToken">Cancels the submission.</param>
    /// <returns>Whether the phone accepted the command.</returns>
    Task<CommandResult> SetDoNotDisturbAsync(bool enabled, CancellationToken cancellationToken = default);

    /// <summary>
    /// Ends the wrap-up now, so the phone takes calls again. Accepted when there is none, because
    /// it may have run out a moment earlier.
    /// </summary>
    /// <param name="cancellationToken">Cancels the submission.</param>
    /// <returns>Whether the phone accepted the command.</returns>
    Task<CommandResult> EndWrapUpAsync(CancellationToken cancellationToken = default);

    /// <summary>Gives the wrap-up more time. Refused when there is none.</summary>
    /// <param name="cancellationToken">Cancels the submission.</param>
    /// <returns>Whether the phone accepted the command.</returns>
    Task<CommandResult> ExtendWrapUpAsync(CancellationToken cancellationToken = default);

    /// <summary>Sends a DTMF digit on a call, holding the tone for as long as the provider chooses.</summary>
    /// <param name="callId">The call to send on.</param>
    /// <param name="digit">The digit to send.</param>
    /// <param name="cancellationToken">Cancels the submission.</param>
    /// <returns>Whether the phone accepted the command.</returns>
    Task<CommandResult> SendDtmfAsync(CallId callId, DtmfDigit digit, CancellationToken cancellationToken = default);

    /// <summary>Sends a DTMF digit on a call, holding the tone for a given time.</summary>
    /// <remarks>
    /// For a far end that needs a longer tone than the stack would choose, which some IVRs do. Pass
    /// <see cref="DtmfTone.DefaultDuration"/> for the conventional length. The overload without a
    /// duration is not the same as passing the default: it sends no duration at all and leaves the
    /// provider's own choice intact.
    /// </remarks>
    /// <param name="callId">The call to send on.</param>
    /// <param name="digit">The digit to send.</param>
    /// <param name="duration">How long to hold the tone. See <see cref="DtmfTone"/> for the accepted range.</param>
    /// <param name="cancellationToken">Cancels the submission.</param>
    /// <returns>Whether the phone accepted the command.</returns>
    Task<CommandResult> SendDtmfAsync(
        CallId callId,
        DtmfDigit digit,
        TimeSpan duration,
        CancellationToken cancellationToken = default);

    /// <summary>Transfers a call away without consulting the destination.</summary>
    /// <param name="callId">The call to transfer.</param>
    /// <param name="destination">Where to send it.</param>
    /// <param name="cancellationToken">Cancels the submission.</param>
    /// <returns>Whether the phone accepted the command.</returns>
    Task<CommandResult> BlindTransferAsync(CallId callId, string destination, CancellationToken cancellationToken = default);

    /// <summary>
    /// Begins an attended transfer: holds the call and places a consultation call on the other line.
    /// </summary>
    /// <param name="callId">The call to transfer.</param>
    /// <param name="destination">Whom to consult, and where the call will be sent.</param>
    /// <param name="cancellationToken">Cancels the submission.</param>
    /// <returns>The identifier of the new workflow, when the command was accepted.</returns>
    Task<CommandResult<TransferId>> BeginAttendedTransferAsync(CallId callId, string destination, CancellationToken cancellationToken = default);

    /// <summary>Completes an attended transfer, connecting the original caller to the consultation party.</summary>
    /// <param name="transferId">The workflow to complete.</param>
    /// <param name="cancellationToken">Cancels the submission.</param>
    /// <returns>Whether the phone accepted the command.</returns>
    Task<CommandResult> CompleteAttendedTransferAsync(TransferId transferId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Cancels an attended transfer, ending the consultation call and restoring the original one.
    /// </summary>
    /// <param name="transferId">The workflow to cancel.</param>
    /// <param name="cancellationToken">Cancels the submission.</param>
    /// <returns>Whether the phone accepted the command.</returns>
    Task<CommandResult> CancelAttendedTransferAsync(TransferId transferId, CancellationToken cancellationToken = default);

    /// <summary>Lists the audio devices the phone can see.</summary>
    /// <param name="cancellationToken">Cancels the request.</param>
    /// <returns>The available devices.</returns>
    Task<IReadOnlyList<AudioDevice>> GetAudioDevicesAsync(CancellationToken cancellationToken = default);

    /// <summary>Selects audio devices.</summary>
    /// <param name="selection">The devices to use.</param>
    /// <param name="cancellationToken">Cancels the submission.</param>
    /// <returns>Whether the phone accepted the command.</returns>
    Task<CommandResult> SelectAudioDevicesAsync(AudioDeviceSelection selection, CancellationToken cancellationToken = default);

    /// <summary>
    /// Reads the event stream. Optional: state-oriented consumers should bind to
    /// <see cref="SnapshotChanged"/> instead.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Supports several concurrent readers, each with its own buffer. The sequence completes when
    /// the client is disposed, and survives reconnection.
    /// </para>
    /// <para>
    /// A reader is never delivered a gap. When one falls behind its buffer, or when the connection
    /// was re-established against different state, it receives a
    /// <see cref="PhoneResynchronizedEvent"/> carrying the current snapshot — meaning everything
    /// observed before it is void and any projection built from earlier events must be rebuilt.
    /// </para>
    /// </remarks>
    /// <param name="cancellationToken">Stops reading.</param>
    /// <returns>The events, in order.</returns>
    IAsyncEnumerable<PhoneEvent> ReadEventsAsync(CancellationToken cancellationToken = default);

    /// <summary>Streams microphone and speaker levels, for a meter.</summary>
    /// <param name="cancellationToken">Ends the stream.</param>
    /// <returns>The levels, newest last.</returns>
    /// <remarks>
    /// <para>
    /// Separate from <see cref="ReadEventsAsync"/> and deliberately so. These arrive about twenty
    /// times a second, carry no sequence, and are never journaled: a sample that does not arrive is
    /// a frame a meter did not draw, and there is nothing to resume (D-5). Open it only while
    /// a meter is on screen.
    /// </para>
    /// <para>
    /// The microphone level is measured before mute is applied, so an app can answer "is my
    /// microphone working" while muted, and can tell an agent that they are muted and still
    /// audible.
    /// </para>
    /// <para>
    /// Ends with a failure when the provider cannot measure, rather than yielding nothing: a meter
    /// that is never fed looks exactly like a broken microphone. Check
    /// <c>PhoneFeatures.AudioLevels</c> from the handshake and hide the meter instead.
    /// </para>
    /// </remarks>
    IAsyncEnumerable<AudioLevels> ReadAudioLevelsAsync(CancellationToken cancellationToken = default);
}
