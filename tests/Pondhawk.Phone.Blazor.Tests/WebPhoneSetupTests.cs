// Copyright (c) Pond Hawk Technologies Inc. All rights reserved.

using Bunit;
using Microsoft.Extensions.DependencyInjection;

namespace Pondhawk.Phone.Blazor.Tests;

/// <summary>One line sets up the whole phone, and the app's listeners hear it.</summary>
public sealed class WebPhoneSetupTests : IAsyncDisposable
{
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(10);

    private readonly BunitContext _page = new();

    public async ValueTask DisposeAsync() => await _page.DisposeAsync();

    [Fact]
    public async Task A_simulated_phone_starts_with_its_user_interface_and_tells_the_app_what_happens()
    {
        var heard = new Heard();
        _page.Services.AddWebPhone("phone/", phone => phone.Simulate = true);
        _page.Services.AddSingleton<IPhoneListener>(heard);
        var script = _page.JSInterop.SetupModule("./_content/Pondhawk.Phone.Blazor/phone.js");
        script.Mode = JSRuntimeMode.Loose;
        script.Setup<bool>("start", _ => true).SetResult(true);

        var phone = _page.Render<SoftPhone>();
        phone.WaitForAssertion(
            () => _page.Services.GetRequiredService<IPhoneClient>().CurrentSnapshot!.Registrations
                .ShouldContain(r => r.State == RegistrationState.Registered),
            Patience);

        _page.Services.GetRequiredService<PhoneSimulator>().CallIn("2001");

        phone.WaitForAssertion(() => heard.Activities.OfType<CallStarted>().ShouldHaveSingleItem(), Patience);
        heard.Activities.OfType<RegistrationChanged>().ShouldContain(r => r.Registration.State == RegistrationState.Registered);
        await _page.Services.GetRequiredService<PhoneStartup>().StartAsync(); // A second start does nothing.
        heard.Activities.OfType<CallStarted>().ShouldHaveSingleItem();
    }

    [Fact]
    public void A_real_phone_gets_its_login_from_the_app_s_server()
    {
        _page.Services.AddWebPhone("/phone/");

        var signIn = _page.Services.GetRequiredService<PhoneSignIn>();

        signIn.ShouldNotBeNull();
        _page.Services.GetService<PhoneSimulator>().ShouldBeNull();
    }

    [Fact]
    public void A_phone_without_a_login_source_is_refused_at_once()
    {
        var services = new ServiceCollection();

        Should.Throw<ArgumentException>(() => services.AddPhone(_ => { }));
    }

    private sealed class Heard : IPhoneListener
    {
        private readonly List<PhoneActivity> _activities = [];

        public IReadOnlyList<PhoneActivity> Activities
        {
            get
            {
                lock (_activities)
                {
                    return [.. _activities];
                }
            }
        }

        public Task OnEventAsync(PhoneActivity activity, CancellationToken cancellationToken)
        {
            lock (_activities)
            {
                _activities.Add(activity);
            }

            return Task.CompletedTask;
        }
    }
}
