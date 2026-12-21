// Copyright (c) Pond Hawk Technologies Inc. All rights reserved.

using Microsoft.Extensions.Logging;

namespace Pondhawk.Phone.WebRtc;

/// <summary>Compile-time generated log messages.</summary>
internal static partial class WebRtcLog
{
    [LoggerMessage(EventId = 5000, Level = LogLevel.Warning, Message = "The browser refused '{Operation}': {Reason} {Detail}")]
    public static partial void Refused(ILogger logger, string operation, PhoneFailureReason reason, string detail);

    [LoggerMessage(EventId = 5001, Level = LogLevel.Error, Message = "The browser failed to run '{Operation}'.")]
    public static partial void Failed(ILogger logger, string operation, Exception exception);

    [LoggerMessage(EventId = 5002, Level = LogLevel.Error, Message = "Dropped a {EventType}: the runtime is not reading events.")]
    public static partial void Dropped(ILogger logger, string eventType);

    [LoggerMessage(EventId = 5003, Level = LogLevel.Warning, Message = "The app could not say whether this is still the newest sign-in. Registering anyway.")]
    public static partial void CurrentCheckFailed(ILogger logger, Exception exception);
}
