// Copyright (c) Pond Hawk Technologies Inc. All rights reserved.

namespace Pondhawk.Phone.WebRtc;

/// <summary>
/// Reads what the PBX's recording service says. Its messages are described in
/// <c>infra/recording/README.md</c> of pondhawk-pbx.
/// </summary>
internal static class RecordingMap
{
    /// <summary>The state, or <see langword="null"/> when this version does not know it.</summary>
    public static RecordingState? State(EngineEvent e) => e.Recording switch
    {
        "ready" => RecordingState.Ready,
        "on" => RecordingState.Recording,
        "paused" => RecordingState.Paused,
        "unavailable" => RecordingState.Unavailable,
        _ => null,
    };

    /// <summary>The id, if it is one. An app builds the name of a file from it.</summary>
    public static string? Id(EngineEvent e) =>
        e.RecordingId is { Length: >= 1 and <= 64 } id && id.All(static c => char.IsAsciiLetterOrDigit(c) || c == '-')
            ? id
            : null;

    public static PhoneFailure? Failure(EngineEvent e) => e.Cause switch
    {
        null => null,
        "no-other-party" => PhoneFailure.Create(PhoneFailureReason.InvalidState, "Nobody else is connected."),
        "id-used" or "invalid-id" => PhoneFailure.Create(PhoneFailureReason.InvalidState, "The PBX refused this call's id."),
        "disk-full" => PhoneFailure.Create(PhoneFailureReason.ProviderFault, "The PBX has no room left for recordings."),
        _ => PhoneFailure.Create(PhoneFailureReason.ProviderFault, "The PBX could not do it."),
    };
}
