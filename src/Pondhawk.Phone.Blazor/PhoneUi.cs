// Copyright (c) Pond Hawk Technologies Inc. All rights reserved.

using Microsoft.AspNetCore.Components;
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
    private readonly HashSet<CallId> _answered = [];
    private PhoneSignIn? _signIn;

    /// <summary>Creates the shared state for one phone.</summary>
    /// <param name="phone">The phone.</param>
    /// <param name="signIn">The app's sign-in, when the app registers one as a service.</param>
    public PhoneUi(IPhoneClient phone, PhoneSignIn? signIn = null)
    {
        _phone = phone;
        SignIn = signIn;
    }

    /// <summary>Raised when anything here changes.</summary>
    public event Action? Changed;

    /// <summary>
    /// The app's sign-in, when the app's server gives the login. With it, the phone says when the user has no phone or
    /// the app cannot be reached, and offers "Use the phone here" and "Try again".
    /// </summary>
    public PhoneSignIn? SignIn
    {
        get => _signIn;
        set
        {
            if (_signIn is not null)
            {
                _signIn.StateChanged -= OnSignInChanged;
            }

            _signIn = value;

            if (value is not null)
            {
                value.StateChanged += OnSignInChanged;
            }

            Changed?.Invoke();
        }
    }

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
            Show("The phone did not respond. Try again, or reload the page.", PhoneNoticeSeverity.Error);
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

    internal void Forget(CallId call)
    {
        _announced.Remove(call);
        _answered.Remove(call);
    }

    /// <summary>Whether this call's answer still has to be announced. True once for each call.</summary>
    internal bool TryAnnounceAnswer(CallId call) => _answered.Add(call);

    /// <summary>Signs in again: on this computer, after another one took over, or after a refusal.</summary>
    internal async Task SignInAgainAsync()
    {
        if (_signIn is { } signIn)
        {
            Dismiss();
            await signIn.StartAsync();
        }
    }

    private void OnSignInChanged(object? sender, EventArgs e) => Changed?.Invoke();

    private void SetOpen(bool open)
    {
        if (IsOpen != open)
        {
            IsOpen = open;
            Changed?.Invoke();
        }
    }
}

/// <summary>Adds the phone and its user interface to an app.</summary>
public static class PhoneUiServiceCollectionExtensions
{
    /// <summary>
    /// Adds the phone and its user interface. The app then places <see cref="SoftPhone"/> in its layout, which starts
    /// the phone. Listeners for the phone's events are added as <see cref="IPhoneListener"/> services.
    /// </summary>
    /// <param name="services">The app's services.</param>
    /// <param name="loginPath">
    /// Where the app's server maps the phone's login (<c>MapPhoneLogin</c>), such as <c>phone/</c> beside the app, or
    /// <c>/phone/</c> at the root of its host.
    /// </param>
    /// <param name="configure">Sets the call rules, a simulated phone, or another login source.</param>
    /// <returns>The same services.</returns>
    public static IServiceCollection AddWebPhone(
        this IServiceCollection services, string loginPath, Action<PhoneOptions>? configure = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(loginPath);

        services.AddPhone(options =>
        {
            configure?.Invoke(options);
            if (!options.Simulate)
            {
                options.LoginSource ??= provider => new HttpPhoneLoginSource(
                    new HttpClient { BaseAddress = new Uri(provider.GetRequiredService<NavigationManager>().BaseUri) },
                    loginPath.EndsWith('/') ? loginPath : loginPath + "/");
            }
        });

        return services.AddPhoneUi();
    }

    internal static IServiceCollection AddPhoneUi(this IServiceCollection services)
    {
        services.TryAddScoped<PhoneUi>();
        services.TryAddSingleton<PhoneActivityFeed>();
        return services;
    }
}
