// Copyright (c) Pond Hawk Technologies Inc. All rights reserved.

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Pondhawk.Phone.Blazor;

/// <summary>
/// What the phone's user interface shares across the app: whether the panel is open, what it has
/// to say, and the way any page places a call.
/// </summary>
/// <remarks>
/// Inject it to call from code: <c>await PhoneUi.CallAsync(customer.Phone)</c>. The calls themselves
/// belong to <see cref="IPhoneClient"/>, so they go on whatever happens to the user interface.
/// </remarks>
public sealed class PhoneUi
{
    private readonly IPhoneClient _phone;
    private readonly HashSet<CallId> _announced = [];

    /// <summary>Creates the shared state for one phone.</summary>
    /// <param name="phone">The phone.</param>
    public PhoneUi(IPhoneClient phone) => _phone = phone;

    /// <summary>Raised when anything here changes.</summary>
    public event Action? Changed;

    /// <summary>Whether the phone panel is open.</summary>
    public bool IsOpen { get; private set; }

    /// <summary>What the phone last had to tell the user, if it has not been dismissed.</summary>
    public string? Message { get; private set; }

    /// <summary>How serious <see cref="Message"/> is.</summary>
    public PhoneNoticeSeverity MessageSeverity { get; private set; }

    /// <summary>Opens the phone panel.</summary>
    public void Open() => SetOpen(true);

    /// <summary>Closes the phone panel. Calls go on.</summary>
    public void Close() => SetOpen(false);

    /// <summary>Opens the panel and calls a number. Any active call is held first.</summary>
    /// <param name="number">The number, with or without punctuation.</param>
    /// <returns>Whether the call was accepted. When it was not, the panel says why.</returns>
    public async Task<bool> CallAsync(string? number)
    {
        Open();
        var destination = PhoneNumber.ToDial(number);

        if (destination.Length == 0)
        {
            Show("Enter a number to call.", PhoneNoticeSeverity.Warning);
            return false;
        }

        return await RunAsync(async () =>
            await _phone.MakeCallAsync(new DialRequest(destination, AccountId.Primary)));
    }

    /// <summary>Submits a command, and shows why if the phone refuses it.</summary>
    internal async Task<bool> RunAsync(Func<Task<CommandResult>> command)
    {
        Dismiss();

        try
        {
            var result = await command();

            if (!result.IsAccepted)
            {
                Show(result.Failure?.Message ?? "The phone refused.", PhoneNoticeSeverity.Warning);
            }

            return result.IsAccepted;
        }
#pragma warning disable CA1031 // A client may fail in its own way. The user gets an answer, not a dead page.
        catch (Exception exception) when (exception is not OperationCanceledException)
#pragma warning restore CA1031
        {
            Show($"The phone did not respond. {exception.Message}", PhoneNoticeSeverity.Error);
            return false;
        }
    }

    internal void Show(string message, PhoneNoticeSeverity severity)
    {
        (Message, MessageSeverity) = (message, severity);
        Changed?.Invoke();
    }

    internal void Dismiss()
    {
        if (Message is not null)
        {
            Message = null;
            Changed?.Invoke();
        }
    }

    /// <summary>Whether this call still has to be announced. True once for each call.</summary>
    /// <remarks>
    /// Kept here and not in the component, so a layout that is replaced while the phone rings does
    /// not announce the same call twice.
    /// </remarks>
    internal bool TryAnnounce(CallId call) => _announced.Add(call);

    internal void Forget(CallId call) => _announced.Remove(call);

    private void SetOpen(bool open)
    {
        if (IsOpen != open)
        {
            IsOpen = open;
            Changed?.Invoke();
        }
    }
}

/// <summary>Adds the phone's user interface to an app.</summary>
public static class PhoneUiServiceCollectionExtensions
{
    /// <summary>Adds <see cref="PhoneUi"/>. The app also registers its <see cref="IPhoneClient"/>.</summary>
    /// <param name="services">The app's services.</param>
    /// <returns>The same services.</returns>
    public static IServiceCollection AddPhoneUi(this IServiceCollection services)
    {
        services.TryAddScoped<PhoneUi>();
        return services;
    }
}
