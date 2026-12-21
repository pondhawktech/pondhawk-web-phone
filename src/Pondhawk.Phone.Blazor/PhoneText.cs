// Copyright (c) Pond Hawk Technologies Inc. All rights reserved.

namespace Pondhawk.Phone.Blazor;

/// <summary>The words the phone uses.</summary>
internal static class PhoneText
{
    public static string Name(RemoteParty party) =>
        string.IsNullOrWhiteSpace(party.DisplayName) || party.DisplayName == party.Number
            ? PhoneNumber.ToDisplay(party.Number)
            : party.DisplayName;

    /// <summary>The number, when the name is something else.</summary>
    public static string? Number(RemoteParty party) =>
        PhoneNumber.ToDisplay(party.Number) is var number && number != Name(party) ? number : null;

    public static string Of(PhoneCallSnapshot call) => call switch
    {
        { IsTerminal: true } => Ended(call),
        { PendingOperation: CallOperation.Answering } => "Answering…",
        { PendingOperation: CallOperation.Holding } => "Holding…",
        { PendingOperation: CallOperation.Resuming } => "Resuming…",
        { PendingOperation: CallOperation.Transferring } => "Transferring…",
        { PendingOperation: CallOperation.Disconnecting } or { State: CallState.Disconnecting } => "Ending…",
        { State: CallState.IncomingRinging } => "Incoming call",
        { State: CallState.Created or CallState.OutgoingDialing } => "Calling…",
        { State: CallState.OutgoingRinging or CallState.EarlyMedia } => "Ringing…",
        { State: CallState.Connecting } => "Connecting…",
        _ when call.HoldState.HasFlag(HoldState.LocalHeld) => "On hold",
        _ when call.HoldState.HasFlag(HoldState.RemoteHeld) => "They put you on hold",
        _ => "Connected",
    };

    public static string Of(AttendedTransferState state) => state switch
    {
        AttendedTransferState.ConsultationRinging => "Ringing. The first caller is on hold.",
        AttendedTransferState.ConsultationConnected => "Connected. The first caller is on hold.",
        AttendedTransferState.Completing => "Transferring…",
        AttendedTransferState.Cancelling or AttendedTransferState.RecoveringOriginal => "Bringing the first caller back…",
        _ => "Calling. The first caller is on hold.",
    };

    public static string Of(PhoneConnectionState connection, RegistrationSnapshot? registration) => connection switch
    {
        PhoneConnectionState.Incompatible => "The phone needs an update. Reload the page.",
        PhoneConnectionState.Disconnected => "Phone off",
        PhoneConnectionState.Connecting or PhoneConnectionState.Reconnecting => "Starting…",
        _ => registration?.State switch
        {
            RegistrationState.Registered or RegistrationState.Refreshing => "Ready",
            RegistrationState.Starting or RegistrationState.Registering => "Connecting…",
            RegistrationState.Retrying => "No connection. Trying again…",
            RegistrationState.Failed when registration.Failure?.Reason == PhoneFailureReason.InUseElsewhere =>
                "In use on another computer",
            RegistrationState.Failed => registration.Failure?.Message ?? "Could not connect",
            _ => "Not connected",
        },
    };

    /// <summary>What the sign-in has to say, when the phone is not registered.</summary>
    public static string? Of(PhoneSignInState? signIn) => signIn switch
    {
        PhoneSignInState.NoPhone => "You have no phone extension",
        PhoneSignInState.AppUnreachable => "Cannot reach the app. Trying again…",
        PhoneSignInState.Starting => "Starting…",
        _ => null,
    };

    /// <summary>For a phone that stopped and will not start by itself: what the agent can do.</summary>
    public static (string Help, string Action)? Remedy(RegistrationSnapshot? registration, bool canSignIn) =>
        registration is { State: RegistrationState.Failed, Failure.Reason: var reason }
            ? reason switch
            {
                PhoneFailureReason.InUseElsewhere when canSignIn => ("Calls go to your other computer.", "Use the phone here"),
                PhoneFailureReason.Unauthorized or PhoneFailureReason.Forbidden or PhoneFailureReason.NotFound =>
                    ("Ask your supervisor to check your phone extension.", canSignIn ? "Try again" : "Reload"),
                _ => ("", canSignIn ? "Try again" : "Reload"),
            }
            : null;

    public static string Of(CallRecordingSnapshot recording) => recording switch
    {
        { IsPending: true } => "Asking the PBX…",
        { State: RecordingState.Recording } => "Recording",
        { State: RecordingState.Paused } => "Recording paused",
        { State: RecordingState.Unknown } => "May be recording",
        _ => "Not recorded. Tell the other person first.",
    };

    /// <summary>The state of a phone that can make calls.</summary>
    public static string Of(PhoneSnapshot snapshot) => snapshot switch
    {
        { Availability: PhoneAvailability.DoNotDisturb, MissedWhileDoNotDisturb: 0 } => "Do not disturb",
        { Availability: PhoneAvailability.DoNotDisturb, MissedWhileDoNotDisturb: 1 } => "Do not disturb, 1 call refused",
        { Availability: PhoneAvailability.DoNotDisturb } => $"Do not disturb, {snapshot.MissedWhileDoNotDisturb} calls refused",
        { Availability: PhoneAvailability.WrapUp, WrapUp.Refused: 1 } => "Wrap-up, 1 call refused",
        { Availability: PhoneAvailability.WrapUp, WrapUp.Refused: > 1 } => $"Wrap-up, {snapshot.WrapUp!.Refused} calls refused",
        { Availability: PhoneAvailability.WrapUp } => "Wrap-up",
        _ => "Ready",
    };

    private static string Ended(PhoneCallSnapshot call) => call.Disposition switch
    {
        CallDisposition.Missed => "Missed call",
        CallDisposition.Rejected => "Declined",
        CallDisposition.BlindTransferred or CallDisposition.AttendedTransferred => "Transferred",
        CallDisposition.Failed => call.Failure?.Reason switch
        {
            PhoneFailureReason.Busy => "Busy",
            PhoneFailureReason.NotFound or PhoneFailureReason.InvalidDestination => "That number does not exist",
            PhoneFailureReason.RemoteRejected => "They declined the call",
            PhoneFailureReason.TemporarilyUnavailable or PhoneFailureReason.RequestTimeout => "No answer",
            PhoneFailureReason.Forbidden => "This call is not allowed",
            _ => call.Failure?.Message ?? "The call failed",
        },
        _ => "Call ended",
    };
}
