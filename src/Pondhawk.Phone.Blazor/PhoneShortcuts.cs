// Copyright (c) Pond Hawk Technologies Inc. All rights reserved.

namespace Pondhawk.Phone.Blazor;

/// <summary>
/// Keys that work the phone from anywhere in the app, without the mouse. Each is written as the browser names keys,
/// such as <c>Alt+Shift+A</c> or <c>Control+F9</c>; null leaves that action without a key.
/// </summary>
/// <param name="Answer">Answers the call that rings.</param>
/// <param name="HangUp">Ends the call the agent is talking on, or the call being dialed.</param>
/// <param name="Mute">Mutes or unmutes the agent's microphone during a call.</param>
/// <param name="Hold">Holds the call the agent is talking on, or resumes the one call on hold.</param>
public sealed record PhoneShortcuts(string? Answer, string? HangUp, string? Mute, string? Hold)
{
    /// <summary>
    /// <c>Alt+Shift+A</c>, <c>Alt+Shift+X</c>, <c>Alt+Shift+M</c> and <c>Alt+Shift+H</c>: with both Alt and Shift they
    /// do not clash with typing, nor with the browser's own keys.
    /// </summary>
    public static PhoneShortcuts Default { get; } = new("Alt+Shift+A", "Alt+Shift+X", "Alt+Shift+M", "Alt+Shift+H");
}
