// Copyright (c) Pond Hawk Technologies Inc. All rights reserved.

namespace Pondhawk.Phone;

/// <summary>
/// The normalized reason an operation or call failed.
/// </summary>
/// <remarks>
/// Application logic branches on this and nothing else. Provider-specific codes — a PortSIP
/// negative return, a SIP status line, a native result code — belong in
/// <see cref="PhoneFailure.Diagnostics"/> where they can be read by a human but cannot influence
/// a decision.
/// </remarks>
public enum PhoneFailureReason
{
    /// <summary>No failure.</summary>
    None = 0,

    /// <summary>The operation is not legal for the current state.</summary>
    InvalidState = 1,

    /// <summary>The destination could not be parsed or routed.</summary>
    InvalidDestination = 2,

    /// <summary>Credentials were rejected.</summary>
    Unauthorized = 3,

    /// <summary>The operation was understood but refused.</summary>
    Forbidden = 4,

    /// <summary>The destination does not exist.</summary>
    NotFound = 5,

    /// <summary>The destination is busy.</summary>
    Busy = 6,

    /// <summary>The destination is temporarily unavailable.</summary>
    TemporarilyUnavailable = 7,

    /// <summary>A request timed out at the protocol level.</summary>
    RequestTimeout = 8,

    /// <summary>The network is unreachable.</summary>
    NetworkUnavailable = 9,

    /// <summary>Registration was lost and the operation requires it.</summary>
    RegistrationLost = 10,

    /// <summary>The far end declined.</summary>
    RemoteRejected = 11,

    /// <summary>Media could not be established or was lost.</summary>
    MediaFailure = 12,

    /// <summary>A selected audio device is missing or unusable.</summary>
    AudioDeviceUnavailable = 13,

    /// <summary>A TLS certificate could not be validated.</summary>
    CertificateFailure = 14,

    /// <summary>The configured provider does not support the operation.</summary>
    Unsupported = 15,

    /// <summary>The provider reported an internal fault.</summary>
    ProviderFault = 16,

    /// <summary>A native component faulted.</summary>
    NativeFault = 17,

    /// <summary>The operation was cancelled.</summary>
    Cancelled = 18,

    /// <summary>The runtime's own deadline for the operation elapsed.</summary>
    OperationTimedOut = 19,

    /// <summary>
    /// An attended transfer was cancelled but the original caller could not be recovered. Distinct
    /// from a generic failure because the customer is still on the line and the agent must be told.
    /// </summary>
    OriginalCallRecoveryFailed = 20,

    /// <summary>The failure could not be normalized.</summary>
    Unknown = 21,

    /// <summary>The same user signed in on another computer, which now takes the calls.</summary>
    InUseElsewhere = 22
}

/// <summary>
/// A normalized failure, safe to show a user and safe to branch on.
/// </summary>
/// <param name="Reason">The normalized reason.</param>
/// <param name="Message">A human-readable description. Never contains credentials.</param>
/// <param name="Diagnostics">
/// Provider-specific detail retained for support purposes. Never used for control flow.
/// </param>
public sealed record PhoneFailure(
    PhoneFailureReason Reason,
    string Message,
    IReadOnlyDictionary<string, string> Diagnostics)
{
    /// <summary>Creates a failure with no provider diagnostics.</summary>
    /// <param name="reason">The normalized reason.</param>
    /// <param name="message">A human-readable description.</param>
    /// <returns>A new <see cref="PhoneFailure"/>.</returns>
    public static PhoneFailure Create(PhoneFailureReason reason, string message) =>
        new(reason, message, EmptyDiagnostics);

    /// <summary>Compares by content, including the diagnostics.</summary>
    /// <param name="other">The failure to compare with.</param>
    /// <returns><see langword="true"/> when both describe the same failure.</returns>
    public bool Equals(PhoneFailure? other) =>
        other is not null
        && Reason == other.Reason
        && string.Equals(Message, other.Message, StringComparison.Ordinal)
        && StructuralEquality.DictionaryEquals(Diagnostics, other.Diagnostics);

    /// <inheritdoc />
    public override int GetHashCode() =>
        HashCode.Combine(Reason, Message, StructuralEquality.DictionaryHashCode(Diagnostics));

    private static readonly IReadOnlyDictionary<string, string> EmptyDiagnostics =
        new Dictionary<string, string>(StringComparer.Ordinal);
}
