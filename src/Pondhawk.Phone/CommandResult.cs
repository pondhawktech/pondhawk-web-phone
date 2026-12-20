// Copyright (c) Pond Hawk Technologies Inc. All rights reserved.

namespace Pondhawk.Phone;

/// <summary>What the phone did with a submitted command.</summary>
/// <remarks>
/// Acceptance is not completion. A command that is <see cref="Accepted"/> has passed validation
/// and been submitted; whether the telephony operation succeeds is established later by events.
/// </remarks>
public enum CommandOutcome
{
    /// <summary>Validated and submitted.</summary>
    Accepted = 0,

    /// <summary>Rejected. The phone's state is unchanged.</summary>
    Rejected = 1,

    /// <summary>
    /// Recognised as a repeat of a command already processed. The original outcome is returned;
    /// the operation was not performed twice.
    /// </summary>
    Duplicate = 2,

    /// <summary>Malformed, or referring to something that does not exist.</summary>
    Invalid = 3
}

/// <summary>The reply to a submitted command.</summary>
/// <param name="Outcome">What the phone did with the command.</param>
/// <param name="CommandId">The command this replies to.</param>
/// <param name="Failure">Why the command was refused, when it was.</param>
public record CommandResult(
    CommandOutcome Outcome,
    CommandId CommandId,
    PhoneFailure? Failure)
{
    /// <summary>Whether the command was accepted or recognised as an already-accepted duplicate.</summary>
    public bool IsAccepted => Outcome is CommandOutcome.Accepted or CommandOutcome.Duplicate;

    /// <summary>Creates an accepted result.</summary>
    /// <param name="commandId">The command that was accepted.</param>
    /// <returns>A new <see cref="CommandResult"/>.</returns>
    public static CommandResult Accepted(CommandId commandId) =>
        new(CommandOutcome.Accepted, commandId, Failure: null);

    /// <summary>Creates a rejected result.</summary>
    /// <param name="commandId">The command that was rejected.</param>
    /// <param name="failure">Why it was rejected.</param>
    /// <returns>A new <see cref="CommandResult"/>.</returns>
    public static CommandResult Rejected(CommandId commandId, PhoneFailure failure) =>
        new(CommandOutcome.Rejected, commandId, failure);

    /// <summary>Creates an accepted result carrying a value.</summary>
    /// <typeparam name="T">The value produced.</typeparam>
    /// <param name="commandId">The command that was accepted.</param>
    /// <param name="value">The value produced.</param>
    /// <returns>A new <see cref="CommandResult{T}"/>.</returns>
    public static CommandResult<T> Accepted<T>(CommandId commandId, T value) =>
        new(CommandOutcome.Accepted, commandId, Failure: null, value);

    /// <summary>Creates a rejected result for a command that would have produced a value.</summary>
    /// <typeparam name="T">The value the command would have produced.</typeparam>
    /// <param name="commandId">The command that was rejected.</param>
    /// <param name="failure">Why it was rejected.</param>
    /// <returns>A new <see cref="CommandResult{T}"/>.</returns>
    public static CommandResult<T> Rejected<T>(CommandId commandId, PhoneFailure failure) =>
        new(CommandOutcome.Rejected, commandId, failure, default);
}

/// <summary>The reply to a command that produces a value, such as the identifier of a new call.</summary>
/// <typeparam name="T">The value produced.</typeparam>
/// <param name="Outcome">What the phone did with the command.</param>
/// <param name="CommandId">The command this replies to.</param>
/// <param name="Failure">Why the command was refused, when it was.</param>
/// <param name="Value">The value produced, when the command was accepted.</param>
public sealed record CommandResult<T>(
    CommandOutcome Outcome,
    CommandId CommandId,
    PhoneFailure? Failure,
    T? Value) : CommandResult(Outcome, CommandId, Failure);
