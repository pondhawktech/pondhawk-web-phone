// Copyright (c) Pond Hawk Technologies Inc. All rights reserved.

using Pondhawk.Logging;

namespace Pondhawk.Phone.Provisioning;

/// <summary>An agent's extension, as the app keeps it with the user.</summary>
/// <param name="UserId">The app's id of the user.</param>
/// <param name="Extension">The extension's number on the PBX.</param>
/// <param name="ProtectedPassword">The extension's password, encrypted under a master key that is not in the database.</param>
/// <param name="NewestSignIn">The id of the user's newest sign-in, which takes the calls.</param>
public sealed record AgentPhone(
    string UserId,
    string Extension,
    [property: Sensitive] string ProtectedPassword,
    string? NewestSignIn = null)
{
    /// <summary>Without the secret, which must never reach a log.</summary>
    public override string ToString() => $"AgentPhone {{ UserId = {UserId}, Extension = {Extension}, ProtectedPassword = ***, NewestSignIn = {NewestSignIn} }}";
}

/// <summary>Where the app keeps each agent's extension: usually a table, or columns of its users table.</summary>
/// <remarks>
/// Every server of the app must see the same store, because a sign-in may reach any of them. Each write is
/// conditional, so that the store decides races between servers: in SQL, a unique key on the user, and
/// <c>UPDATE … WHERE</c>. Never write the whole record back.
/// </remarks>
public interface IAgentPhoneStore
{
    /// <summary>The user's extension, or <see langword="null"/> when they have none.</summary>
    Task<AgentPhone?> FindAsync(string userId, CancellationToken cancellationToken);

    /// <summary>Adds the user's extension, unless they have one.</summary>
    /// <returns>False when the user already has one: nothing is changed.</returns>
    Task<bool> AddAsync(AgentPhone phone, CancellationToken cancellationToken);

    /// <summary>Sets the user's newest sign-in.</summary>
    /// <returns>False when the user has no extension: nothing is changed.</returns>
    Task<bool> SetNewestSignInAsync(string userId, string signInId, CancellationToken cancellationToken);

    /// <summary>Replaces the user's encrypted password, only if it is still <paramref name="expected"/>.</summary>
    /// <returns>False when it is not, or the user has no extension: nothing is changed.</returns>
    Task<bool> ReplacePasswordAsync(string userId, string expected, string protectedPassword, CancellationToken cancellationToken);

    /// <summary>Forgets the user's extension. Does nothing when there is none.</summary>
    Task DeleteAsync(string userId, CancellationToken cancellationToken);
}

/// <summary>A new extension for one agent.</summary>
/// <param name="DisplayName">The name other phones show.</param>
/// <param name="Password">The password the app made up for it.</param>
public sealed record NewExtension(string DisplayName, [property: Sensitive] string Password)
{
    /// <summary>Without the secret, which must never reach a log.</summary>
    public override string ToString() => $"NewExtension {{ DisplayName = {DisplayName}, Password = *** }}";
}

/// <summary>The PBX's provisioning service, which creates and deletes web phone extensions in the app's range.</summary>
public interface IPbxExtensions
{
    /// <summary>Creates an extension with the next free number in the app's range.</summary>
    /// <returns>The new extension's number.</returns>
    /// <exception cref="PbxProvisioningException">The PBX refused, for example because the range is full.</exception>
    Task<string> CreateAsync(NewExtension extension, CancellationToken cancellationToken);

    /// <summary>Deletes an extension in the app's range.</summary>
    /// <exception cref="PbxProvisioningException">With <see cref="PbxRefusal.NotFound"/> when there is no such extension.</exception>
    Task DeleteAsync(string extension, CancellationToken cancellationToken);

    /// <summary>Gives an extension in the app's range a new password.</summary>
    /// <exception cref="PbxProvisioningException">With <see cref="PbxRefusal.NotFound"/> when there is no such extension.</exception>
    Task ChangePasswordAsync(string extension, string password, CancellationToken cancellationToken);

    /// <summary>The extensions in the app's range.</summary>
    Task<IReadOnlyList<string>> ListAsync(CancellationToken cancellationToken);
}

/// <summary>Why the PBX's provisioning service refused.</summary>
public enum PbxRefusal
{
    /// <summary>Not known.</summary>
    Unknown = 0,

    /// <summary>The app's range has no free number.</summary>
    RangeFull = 1,

    /// <summary>No such extension in the app's range.</summary>
    NotFound = 2,

    /// <summary>The app's server may not do this.</summary>
    Forbidden = 3,

    /// <summary>The service cannot be reached, or could not apply the change. Try again later.</summary>
    Unavailable = 4,

    /// <summary>The request was not valid, or the service is not set up for it.</summary>
    Invalid = 5,
}

/// <summary>The PBX's provisioning service refused.</summary>
public sealed class PbxProvisioningException : Exception
{
    /// <summary>Creates the exception.</summary>
    public PbxProvisioningException(PbxRefusal reason, string message, Exception? innerException = null)
        : base(message, innerException) => Reason = reason;

    /// <summary>Creates the exception, for serializers and analyzers.</summary>
    public PbxProvisioningException()
    {
    }

    /// <summary>Creates the exception, for serializers and analyzers.</summary>
    public PbxProvisioningException(string message)
        : base(message)
    {
    }

    /// <summary>Creates the exception, for serializers and analyzers.</summary>
    public PbxProvisioningException(string message, Exception innerException)
        : base(message, innerException)
    {
    }

    /// <summary>Why.</summary>
    public PbxRefusal Reason { get; }
}

/// <summary>What the browser gets: the signed-in user's phone login.</summary>
/// <param name="Server">The PBX's secure WebSocket.</param>
/// <param name="UserName">The extension.</param>
/// <param name="Domain">The SIP domain.</param>
/// <param name="Password">The extension's password.</param>
/// <param name="DisplayName">The name other phones show.</param>
/// <param name="SignInId">This sign-in, which is now the user's newest.</param>
public sealed record PhoneLoginResponse(
    Uri Server,
    string UserName,
    string Domain,
    [property: Sensitive] string Password,
    string? DisplayName,
    string SignInId)
{
    /// <summary>Without the secret, which must never reach a log.</summary>
    public override string ToString() => $"PhoneLoginResponse {{ Server = {Server}, UserName = {UserName}, Domain = {Domain}, Password = ***, SignInId = {SignInId} }}";
}

/// <summary>Whether a sign-in is still the user's newest.</summary>
/// <param name="Current">True when it is.</param>
public sealed record SignInState(bool Current);
