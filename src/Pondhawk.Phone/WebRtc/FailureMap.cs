// Copyright (c) Pond Hawk Technologies Inc. All rights reserved.

using System.Globalization;

namespace Pondhawk.Phone.WebRtc;

/// <summary>Turns JsSIP's causes and the PBX's status codes into normalized failures.</summary>
internal static class FailureMap
{
    /// <summary>Whether the PBX refused the login, as opposed to not being reachable.</summary>
    /// <remarks>
    /// A refused login must not be tried again: the PBX blocks an address that repeats it, and
    /// that would take every other phone at the same address down as well.
    /// </remarks>
    public static bool IsRefusedLogin(EngineEvent e) =>
        e.Cause is "Authentication Error" or "Rejected" or "Not Found" || e.Status is >= 400 and < 500 and not 408;

    public static PhoneFailure Create(EngineEvent e) =>
        new(Reason(e), e.Message ?? Describe(Reason(e)), Diagnostics(e));

    public static Dictionary<string, string> Diagnostics(EngineEvent e)
    {
        var diagnostics = new Dictionary<string, string>(StringComparer.Ordinal);

        if (e.Cause is not null)
        {
            diagnostics["cause"] = e.Cause;
        }

        if (e.Status is { } status)
        {
            diagnostics["status"] = status.ToString(CultureInfo.InvariantCulture);
        }

        return diagnostics;
    }

    private static PhoneFailureReason Reason(EngineEvent e) => e.Reason ?? e.Status switch
    {
        401 or 407 => PhoneFailureReason.Unauthorized,
        403 => PhoneFailureReason.Forbidden,
        404 or 410 or 604 => PhoneFailureReason.NotFound,
        484 => PhoneFailureReason.InvalidDestination,
        486 or 600 => PhoneFailureReason.Busy,
        408 => PhoneFailureReason.RequestTimeout,
        487 => PhoneFailureReason.Cancelled,
        488 or 606 => PhoneFailureReason.MediaFailure,
        480 or (>= 500 and < 600) => PhoneFailureReason.TemporarilyUnavailable,
        >= 400 => PhoneFailureReason.RemoteRejected,
        _ => e.Cause switch
        {
            "Authentication Error" => PhoneFailureReason.Unauthorized,
            "Connection Error" => PhoneFailureReason.NetworkUnavailable,
            "Request Timeout" => PhoneFailureReason.RequestTimeout,
            "RTP Timeout" or "WebRTC Error" or "Bad Media Description" or "Incompatible SDP" or "Missing SDP" =>
                PhoneFailureReason.MediaFailure,
            "User Denied Media Access" => PhoneFailureReason.AudioDeviceUnavailable,
            "Canceled" => PhoneFailureReason.Cancelled,
            _ => PhoneFailureReason.Unknown,
        },
    };

    private static string Describe(PhoneFailureReason reason) => reason switch
    {
        PhoneFailureReason.Unauthorized => "The PBX refused the user name or password.",
        PhoneFailureReason.Forbidden => "The PBX does not allow this.",
        PhoneFailureReason.NotFound => "The number does not exist.",
        PhoneFailureReason.InvalidDestination => "The number is not complete.",
        PhoneFailureReason.Busy => "The line is busy.",
        PhoneFailureReason.RequestTimeout => "There was no reply.",
        PhoneFailureReason.MediaFailure => "The audio connection failed.",
        PhoneFailureReason.NetworkUnavailable => "The PBX cannot be reached.",
        PhoneFailureReason.TemporarilyUnavailable => "The other end is not available now.",
        PhoneFailureReason.RemoteRejected => "The call was refused.",
        PhoneFailureReason.Cancelled => "The call was cancelled.",
        _ => "The call failed.",
    };
}
