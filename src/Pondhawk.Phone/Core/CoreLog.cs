// Copyright (c) Pond Hawk Technologies Inc. All rights reserved.

using Microsoft.Extensions.Logging;
using Pondhawk.Phone.Providers;

namespace Pondhawk.Phone.Core;

/// <summary>
/// Compile-time generated log messages. The runtime logs on the path of every call and every
/// provider event, so allocating a parameter array per message is not acceptable.
/// </summary>
internal static partial class CoreLog
{
    [LoggerMessage(EventId = 2000, Level = LogLevel.Information,
        Message = "Coordinator started with provider {ProviderName} {ProviderVersion}, {LineCount} lines.")]
    public static partial void Started(ILogger logger, string providerName, Version providerVersion, int lineCount);

    [LoggerMessage(EventId = 2001, Level = LogLevel.Information, Message = "Coordinator stopped.")]
    public static partial void Stopped(ILogger logger);

    [LoggerMessage(EventId = 2002, Level = LogLevel.Debug,
        Message = "Command {CommandType} accepted as {CommandId}.")]
    public static partial void CommandAccepted(ILogger logger, string commandType, CommandId commandId);

    [LoggerMessage(EventId = 2003, Level = LogLevel.Debug,
        Message = "Command {CommandType} rejected as {CommandId}: {Reason} {Message}")]
    public static partial void CommandRejected(
        ILogger logger, string commandType, CommandId commandId, PhoneFailureReason reason, string message);

    [LoggerMessage(EventId = 2004, Level = LogLevel.Warning,
        Message = "Discarded illegal transition for call {CallId}: {From} to {To}. Provider events are untrusted.")]
    public static partial void IllegalTransition(ILogger logger, CallId callId, CallState from, CallState to);

    [LoggerMessage(EventId = 2005, Level = LogLevel.Warning,
        Message = "Discarded provider event {EventType} for unknown call {ProviderCallId}.")]
    public static partial void UnknownCall(ILogger logger, string eventType, string providerCallId);

    [LoggerMessage(EventId = 2006, Level = LogLevel.Warning,
        Message = "Provider event sequence gap: expected {Expected}, received {Received}. State may be incomplete.")]
    public static partial void ProviderSequenceGap(ILogger logger, long expected, long received);

    [LoggerMessage(EventId = 2007, Level = LogLevel.Warning,
        Message = "Operation {Operation} on call {CallId} exceeded its deadline.")]
    public static partial void OperationTimedOut(ILogger logger, CallOperation operation, CallId callId);

    [LoggerMessage(EventId = 2008, Level = LogLevel.Error,
        Message = "Coordinator mailbox is full. A provider is flooding events or the loop has stalled.")]
    public static partial void MailboxFull(ILogger logger);

    [LoggerMessage(EventId = 2009, Level = LogLevel.Error,
        Message = "Provider call {Operation} threw instead of returning a result.")]
    public static partial void ProviderCallThrew(ILogger logger, CallOperation operation, Exception exception);

    [LoggerMessage(EventId = 2010, Level = LogLevel.Information,
        Message = "Incoming call refused: every line is occupied. Policy is {Policy}.")]
    public static partial void RefusedNoLine(ILogger logger, ThirdCallPolicy policy);

    [LoggerMessage(EventId = 2015, Level = LogLevel.Information,
        Message = "Incoming call from {RemoteNumber} refused: do not disturb is on.")]
    public static partial void RefusedDoNotDisturb(ILogger logger, string remoteNumber);

    [LoggerMessage(EventId = 2016, Level = LogLevel.Information,
        Message = "Incoming call from {RemoteNumber} refused: the agent is in wrap-up.")]
    public static partial void RefusedWrapUp(ILogger logger, string remoteNumber);

    [LoggerMessage(EventId = 2017, Level = LogLevel.Warning,
        Message = "The PBX did not say whether it records call {CallId}.")]
    public static partial void RecordingUnanswered(ILogger logger, CallId callId);

    [LoggerMessage(EventId = 2018, Level = LogLevel.Error,
        Message = "The app's rule for which calls are recorded by themselves failed, so call {CallId} is not.")]
    public static partial void RecordingRuleThrew(ILogger logger, CallId callId, Exception exception);

    [LoggerMessage(EventId = 2011, Level = LogLevel.Warning,
        Message = "Hold failed while answering call {CallId}; the active call was retained and the answer was abandoned.")]
    public static partial void AutoHoldFailed(ILogger logger, CallId callId);

    [LoggerMessage(EventId = 2012, Level = LogLevel.Error,
        Message = "Provider event pump faulted.")]
    public static partial void EventPumpFaulted(ILogger logger, Exception exception);

    [LoggerMessage(EventId = 2013, Level = LogLevel.Warning,
        Message = "Provider health changed to {Health}.")]
    public static partial void ProviderHealthChanged(ILogger logger, ProviderHealth health);

    [LoggerMessage(EventId = 2014, Level = LogLevel.Debug,
        Message = "Provider diagnostic [{Category}]: {Message}")]
    public static partial void ProviderDiagnostic(ILogger logger, string category, string message);

    [LoggerMessage(EventId = 2015, Level = LogLevel.Error,
        Message = "The phone could not handle {Message}. It goes on with the next one.")]
    public static partial void DispatchFailed(ILogger logger, string message, Exception exception);

    [LoggerMessage(EventId = 2016, Level = LogLevel.Error,
        Message = "A handler of the phone's events threw. The phone goes on.")]
    public static partial void HandlerFailed(ILogger logger, Exception exception);
}
