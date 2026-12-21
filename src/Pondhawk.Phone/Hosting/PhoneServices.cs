// Copyright (c) Pond Hawk Technologies Inc. All rights reserved.

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.JSInterop;
using Pondhawk.Phone.Core;
using Pondhawk.Phone.InProcess;
using Pondhawk.Phone.Simulation;
using Pondhawk.Phone.WebRtc;

namespace Pondhawk.Phone;

/// <summary>How an app's phone is set up.</summary>
public sealed class PhoneOptions
{
    /// <summary>
    /// Where the phone gets its login: the app's server. Required, except with <see cref="Simulate"/>. The phone's
    /// user interface package sets it from the address given to <c>AddWebPhone</c>.
    /// </summary>
    public Func<IServiceProvider, IPhoneLoginSource>? LoginSource { get; set; }

    /// <summary>The call rules: lines, wrap-up, do not disturb, recording and time limits.</summary>
    public CoordinatorOptions Calls { get; set; } = new();

    /// <summary>
    /// No PBX: a simulated other party, driven by the <see cref="PhoneSimulator"/> service. For building and
    /// testing an app without a phone system.
    /// </summary>
    public bool Simulate { get; set; }

    /// <summary>How often the phone checks that its connection to the PBX still works, when no call shows it.</summary>
    public TimeSpan ConnectionCheckInterval { get; set; } = TimeSpan.FromMinutes(1);
}

/// <summary>Starts the phone once: its listeners, its connection and its sign-in.</summary>
/// <remarks>The phone's <c>SoftPhone</c> component starts it. An app with its own user interface calls it.</remarks>
public sealed class PhoneStartup(IPhoneClient phone, PhoneActivityFeed feed, PhoneSignIn? signIn = null)
{
    private readonly Lazy<Task> _started = new(() => Run(phone, feed, signIn));

    /// <summary>Starts the phone. Later calls return the first one's task.</summary>
    public Task StartAsync() => _started.Value;

    private static async Task Run(IPhoneClient phone, PhoneActivityFeed feed, PhoneSignIn? signIn)
    {
        feed.Start();
        await phone.ConnectAsync().ConfigureAwait(false);
        if (signIn is not null)
        {
            await signIn.StartAsync().ConfigureAwait(false);
        }
    }
}

/// <summary>The other party of a simulated phone: what a person at the far end would do.</summary>
public sealed class PhoneSimulator
{
    private readonly SimulationPhoneProvider _far;

    internal PhoneSimulator(SimulationPhoneProvider far) => _far = far;

    /// <summary>A call comes in.</summary>
    /// <param name="from">The caller's number.</param>
    public void CallIn(string from) => _far.InjectIncomingCall(from);

    /// <summary>The other party answers a call the agent made.</summary>
    /// <param name="number">Whose call; the newest when null.</param>
    public void Answer(string? number = null) => Act(number, _far.RemoteAnswer);

    /// <summary>The other party hangs up.</summary>
    /// <param name="number">Whose call; the newest when null.</param>
    public void HangUp(string? number = null) => Act(number, _far.RemoteHangUp);

    private void Act(string? number, Action<Providers.ProviderCallId> action)
    {
        var known = _far.KnownCalls;
        var call = number is null ? (known.Count > 0 ? known[^1] : null) : _far.FindByRemoteNumber(number);
        if (call is { } found)
        {
            action(found);
        }
    }
}

/// <summary>Adds the phone to an app.</summary>
public static class PhoneServiceCollectionExtensions
{
    /// <summary>
    /// Adds the phone: <see cref="IPhoneClient"/>, its <see cref="PhoneSignIn"/>, its <see cref="PhoneActivityFeed"/>
    /// and <see cref="PhoneStartup"/>. The phone's user interface package's <c>AddWebPhone</c> calls this.
    /// </summary>
    /// <param name="services">The app's services.</param>
    /// <param name="configure">Sets the options.</param>
    /// <returns>The same services.</returns>
    public static IServiceCollection AddPhone(this IServiceCollection services, Action<PhoneOptions> configure)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configure);

        var options = new PhoneOptions();
        configure(options);

        var loginSource = options.LoginSource
            ?? (options.Simulate ? _ => new SimulatedLogin() : throw new ArgumentException(
                "The phone needs a login source: the app's server. Set LoginSource, or Simulate.", nameof(configure)));
        var client = new InProcessPhoneClientOptions { Coordinator = options.Calls };

        if (options.Simulate)
        {
            services.TryAddSingleton(_ => new SimulationPhoneProvider(
                new SimulationOptions { RecordsCalls = true, Quality = new CallQuality(0.2, 4, 30) }));
            services.TryAddSingleton(provider => new PhoneSimulator(provider.GetRequiredService<SimulationPhoneProvider>()));
            services.TryAddSingleton<IPhoneClient>(provider => new InProcessPhoneClient(
                provider.GetRequiredService<SimulationPhoneProvider>(),
                client,
                logger: provider.GetService<ILogger<PhoneCoordinator>>()));
        }
        else
        {
            services.TryAddSingleton<IPhoneClient>(provider => new InProcessPhoneClient(
                new WebRtcPhoneProvider(
                    provider.GetRequiredService<IJSRuntime>(),
                    new WebRtcPhoneOptions { ConnectionCheckInterval = options.ConnectionCheckInterval },
                    logger: provider.GetService<ILogger<WebRtcPhoneProvider>>()),
                client,
                logger: provider.GetService<ILogger<PhoneCoordinator>>()));
        }

        services.TryAddSingleton(provider => new PhoneSignIn(provider.GetRequiredService<IPhoneClient>(), loginSource(provider)));
        services.TryAddSingleton<PhoneActivityFeed>();
        services.TryAddSingleton<PhoneStartup>();
        return services;
    }

    /// <summary>The login of a simulated phone, which has no PBX to check it.</summary>
    private sealed class SimulatedLogin : IPhoneLoginSource
    {
        public Task<PhoneLogin?> GetLoginAsync(CancellationToken cancellationToken) =>
            Task.FromResult<PhoneLogin?>(new PhoneLogin(new Uri("wss://simulated.invalid/ws"), "110", "simulated", "none"));

        public Task<bool> IsCurrentAsync(PhoneLogin current, CancellationToken cancellationToken) => Task.FromResult(true);
    }
}
