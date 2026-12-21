// Copyright (c) Pond Hawk Technologies Inc. All rights reserved.

namespace Pondhawk.Phone.Providers;

/// <summary>
/// The outcome of submitting an operation to a provider.
/// </summary>
/// <remarks>
/// This says only whether the provider accepted or synchronously refused the request. It never
/// says the telephony operation finished — that is established by a provider event, and a provider
/// that blocks until completion has broken the contract.
/// </remarks>
/// <param name="Accepted">Whether the provider took the request.</param>
/// <param name="Failure">Why the provider refused, when it did.</param>
internal record ProviderOperationResult(bool Accepted, PhoneFailure? Failure)
{
    /// <summary>A successful submission.</summary>
    /// <returns>An accepted result.</returns>
    public static ProviderOperationResult Success() => new(Accepted: true, Failure: null);

    /// <summary>A refused submission.</summary>
    /// <param name="failure">Why the provider refused.</param>
    /// <returns>A refused result.</returns>
    public static ProviderOperationResult Refused(PhoneFailure failure) => new(Accepted: false, failure);

    /// <summary>A refused submission described by a reason and message.</summary>
    /// <param name="reason">The normalized reason.</param>
    /// <param name="message">A human-readable description.</param>
    /// <returns>A refused result.</returns>
    public static ProviderOperationResult Refused(PhoneFailureReason reason, string message) =>
        new(Accepted: false, PhoneFailure.Create(reason, message));

    /// <summary>A successful submission that produced a value.</summary>
    /// <typeparam name="T">The value produced.</typeparam>
    /// <param name="value">The value produced.</param>
    /// <returns>An accepted result.</returns>
    public static ProviderOperationResult<T> Success<T>(T value) =>
        new(Accepted: true, Failure: null, value);

    /// <summary>A refused submission for an operation that would have produced a value.</summary>
    /// <typeparam name="T">The value the operation would have produced.</typeparam>
    /// <param name="failure">Why the provider refused.</param>
    /// <returns>A refused result.</returns>
    public static ProviderOperationResult<T> Refused<T>(PhoneFailure failure) =>
        new(Accepted: false, failure, default);
}

/// <summary>The outcome of submitting an operation that produces a value.</summary>
/// <typeparam name="T">The value produced.</typeparam>
/// <param name="Accepted">Whether the provider took the request.</param>
/// <param name="Failure">Why the provider refused, when it did.</param>
/// <param name="Value">The value produced, when the request was accepted.</param>
internal sealed record ProviderOperationResult<T>(bool Accepted, PhoneFailure? Failure, T? Value)
    : ProviderOperationResult(Accepted, Failure);
