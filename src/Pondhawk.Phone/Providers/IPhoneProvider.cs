// Copyright (c) Pond Hawk Technologies Inc. All rights reserved.

namespace Pondhawk.Phone.Providers;

/// <summary>
/// The primitives a telephony stack must offer for the runtime to build a business phone on top
/// of it.
/// </summary>
/// <remarks>
/// <para>
/// <b>Primitives, not policy.</b> Line allocation, automatic hold, busy handling, switching and
/// transfer orchestration belong to the runtime. An implementation that decides any of those has
/// duplicated product policy and will disagree with the runtime sooner or later. Where the
/// underlying stack performs such policy on its own, the adapter suppresses it, or reports it as
/// an ordinary event so the runtime's view stays true.
/// </para>
/// <para><b>The rules every implementation must obey:</b></para>
/// <list type="number">
/// <item>
/// Never block the underlying stack's thread. Translate the event, write it to a bounded channel
/// and return. If the channel is full, drop and record the gap; do not wait.
/// </item>
/// <item>
/// Never invent an operation timeout. The runtime owns every deadline, and a provider that gives
/// up on its own makes deterministic testing impossible.
/// </item>
/// <item>
/// Returning from a method means accepted or refused, never finished. State changes are reported
/// as events.
/// </item>
/// <item>
/// Raise no events after <see cref="IAsyncDisposable.DisposeAsync"/> has been awaited.
/// </item>
/// </list>
/// </remarks>
internal interface IPhoneProvider : IAsyncDisposable
{
    /// <summary>A stable name for this provider, used in diagnostics and configuration.</summary>
    string ProviderName { get; }

    /// <summary>The provider adapter's version.</summary>
    Version ProviderVersion { get; }

    /// <summary>What this provider can do.</summary>
    ProviderCapabilities Capabilities { get; }

    /// <summary>Starts the provider. Must be safe to call once; subsequent calls fail.</summary>
    /// <param name="options">How to start.</param>
    /// <param name="cancellationToken">Abandons the attempt.</param>
    /// <returns>A task that completes when the provider has started.</returns>
    Task StartAsync(ProviderStartOptions options, CancellationToken cancellationToken);

    /// <summary>Stops the provider. Must be idempotent.</summary>
    /// <param name="cancellationToken">Abandons the attempt.</param>
    /// <returns>A task that completes when the provider has stopped.</returns>
    Task StopAsync(CancellationToken cancellationToken);

    /// <summary>Registers an agent identity.</summary>
    /// <param name="accountId">The identity to register.</param>
    /// <param name="options">The account details and retry configuration.</param>
    /// <param name="cancellationToken">Abandons the submission.</param>
    /// <returns>Whether the provider accepted the request.</returns>
    Task<ProviderOperationResult> RegisterAsync(
        AccountId accountId,
        ProviderRegistrationOptions options,
        CancellationToken cancellationToken);

    /// <summary>Unregisters an agent identity.</summary>
    /// <param name="accountId">The identity to unregister.</param>
    /// <param name="cancellationToken">Abandons the submission.</param>
    /// <returns>Whether the provider accepted the request.</returns>
    Task<ProviderOperationResult> UnregisterAsync(AccountId accountId, CancellationToken cancellationToken);

    /// <summary>Places a call.</summary>
    /// <param name="accountId">The identity to call from.</param>
    /// <param name="destination">Where to call.</param>
    /// <param name="token">
    /// A runtime-generated token that must be echoed on every event for the resulting call.
    /// </param>
    /// <param name="cancellationToken">Abandons the submission.</param>
    /// <returns>The provider's identifier for the new call, when the request was accepted.</returns>
    Task<ProviderOperationResult<ProviderCallId>> MakeCallAsync(
        AccountId accountId,
        string destination,
        CallToken token,
        CancellationToken cancellationToken);

    /// <summary>Answers a ringing call.</summary>
    /// <param name="callId">The call to answer.</param>
    /// <param name="cancellationToken">Abandons the submission.</param>
    /// <returns>Whether the provider accepted the request.</returns>
    Task<ProviderOperationResult> AnswerAsync(ProviderCallId callId, CancellationToken cancellationToken);

    /// <summary>Refuses a ringing call.</summary>
    /// <param name="callId">The call to refuse.</param>
    /// <param name="reason">Why it is being refused. The adapter maps this to a protocol status.</param>
    /// <param name="cancellationToken">Abandons the submission.</param>
    /// <returns>Whether the provider accepted the request.</returns>
    Task<ProviderOperationResult> RejectAsync(
        ProviderCallId callId,
        RejectReason reason,
        CancellationToken cancellationToken);

    /// <summary>Ends a call.</summary>
    /// <param name="callId">The call to end.</param>
    /// <param name="cancellationToken">Abandons the submission.</param>
    /// <returns>Whether the provider accepted the request.</returns>
    Task<ProviderOperationResult> HangUpAsync(ProviderCallId callId, CancellationToken cancellationToken);

    /// <summary>Places a call on hold.</summary>
    /// <param name="callId">The call to hold.</param>
    /// <param name="cancellationToken">Abandons the submission.</param>
    /// <returns>Whether the provider accepted the request.</returns>
    Task<ProviderOperationResult> HoldAsync(ProviderCallId callId, CancellationToken cancellationToken);

    /// <summary>Takes a call off hold.</summary>
    /// <param name="callId">The call to resume.</param>
    /// <param name="cancellationToken">Abandons the submission.</param>
    /// <returns>Whether the provider accepted the request.</returns>
    Task<ProviderOperationResult> ResumeAsync(ProviderCallId callId, CancellationToken cancellationToken);

    /// <summary>Mutes or unmutes one call's audio.</summary>
    /// <param name="callId">The call concerned.</param>
    /// <param name="directions">Which directions should be muted.</param>
    /// <param name="cancellationToken">Abandons the submission.</param>
    /// <returns>Whether the provider accepted the request.</returns>
    Task<ProviderOperationResult> SetMuteAsync(
        ProviderCallId callId,
        MuteDirections directions,
        CancellationToken cancellationToken);

    /// <summary>Sends a DTMF digit.</summary>
    /// <param name="callId">The call to send on.</param>
    /// <param name="request">The digit and how to send it.</param>
    /// <param name="cancellationToken">Abandons the submission.</param>
    /// <returns>Whether the provider accepted the request.</returns>
    Task<ProviderOperationResult> SendDtmfAsync(
        ProviderCallId callId,
        DtmfRequest request,
        CancellationToken cancellationToken);

    /// <summary>
    /// Asks the PBX to record a call, or to pause the recording. The PBX's answer is reported as a
    /// <see cref="CallRecordingChangedEvent"/>, which may never come.
    /// </summary>
    /// <param name="callId">The call to record.</param>
    /// <param name="enabled">Whether to record.</param>
    /// <param name="cancellationToken">Abandons the submission.</param>
    /// <returns>Whether the request was sent.</returns>
    Task<ProviderOperationResult> SetRecordingAsync(
        ProviderCallId callId,
        bool enabled,
        CancellationToken cancellationToken);

    /// <summary>Transfers a call away without consulting the destination.</summary>
    /// <param name="callId">The call to transfer.</param>
    /// <param name="destination">Where to send it.</param>
    /// <param name="cancellationToken">Abandons the submission.</param>
    /// <returns>Whether the provider accepted the request.</returns>
    Task<ProviderOperationResult> BlindTransferAsync(
        ProviderCallId callId,
        string destination,
        CancellationToken cancellationToken);

    /// <summary>
    /// Connects the original caller to the consultation party and leaves the conversation.
    /// </summary>
    /// <remarks>
    /// <paramref name="destination"/> is mandatory even though some stacks derive it from the
    /// consultation call: at least one real stack requires the transfer target alongside both
    /// calls, and an interface that omitted it could not be implemented against that stack at all.
    /// Adapters that do not need it ignore it.
    /// </remarks>
    /// <param name="originalCallId">The call being transferred away.</param>
    /// <param name="consultationCallId">The call to the destination.</param>
    /// <param name="destination">Where the original call is being sent.</param>
    /// <param name="cancellationToken">Abandons the submission.</param>
    /// <returns>Whether the provider accepted the request.</returns>
    Task<ProviderOperationResult> AttendedTransferAsync(
        ProviderCallId originalCallId,
        ProviderCallId consultationCallId,
        string destination,
        CancellationToken cancellationToken);

    /// <summary>
    /// Reads this provider's events in order. Consumed by exactly one reader, which is the
    /// runtime's event pump.
    /// </summary>
    /// <param name="cancellationToken">Stops reading.</param>
    /// <returns>The provider's events.</returns>
    IAsyncEnumerable<ProviderEvent> ReadEventsAsync(CancellationToken cancellationToken);
}
