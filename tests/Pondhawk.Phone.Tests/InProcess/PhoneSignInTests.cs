// Copyright (c) Pond Hawk Technologies Inc. All rights reserved.

using Pondhawk.Phone.InProcess;
using Pondhawk.Phone.Simulation;

namespace Pondhawk.Phone.InProcess.Tests;

/// <summary>The phone gets its login from the app, and asks again only when that can help.</summary>
public sealed class PhoneSignInTests : IAsyncDisposable
{
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(10);

    private readonly SimulationPhoneProvider _provider = new();
    private readonly InProcessPhoneClient _phone;
    private readonly Source _source = new();

    public PhoneSignInTests() => _phone = new InProcessPhoneClient(_provider);

    public async ValueTask DisposeAsync()
    {
        await _phone.DisposeAsync();
        await _provider.DisposeAsync();
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private int Registers => _provider.History.Count(entry => entry.What == "Register");

    [Fact]
    public async Task It_registers_with_the_login_the_app_gives()
    {
        using var signIn = await SignInAsync();

        await UntilAsync(RegistrationState.Registered);
        _phone.CurrentSnapshot!.Registrations.Single().Identity.ShouldBe("110@pbx.example.test");
    }

    [Fact]
    public async Task The_login_is_claimed_only_once_the_phone_has_registered()
    {
        using var signIn = await SignInAsync();

        await UntilAsync(RegistrationState.Registered);
        await WaitAsync(() => _source.Claims.Count == 1);
        _source.Claims.ShouldBe(["first"]);
        signIn.State.ShouldBe(PhoneSignInState.SignedIn);

        // Each change of the phone is a new snapshot. None of them is a reason to ask for the login again.
        await _phone.SetDoNotDisturbAsync(true, Token);
        await _phone.SetDoNotDisturbAsync(false, Token);
        await Task.Delay(200, Token);
        _source.Gets.ShouldBe(1);
        _source.Claims.Count.ShouldBe(1);
    }

    [Fact]
    public async Task An_app_that_cannot_be_reached_is_asked_again_until_it_answers()
    {
        var time = new Microsoft.Extensions.Time.Testing.FakeTimeProvider();
        _source.Unreachable = 2;
        await _phone.ConnectAsync(Token);
        using var signIn = new PhoneSignIn(_phone, _source, time: time);

        var started = signIn.StartAsync(Token);
        await WaitAsync(() => signIn.State == PhoneSignInState.AppUnreachable);
        Registers.ShouldBe(0);

        for (var i = 0; i < 10 && !started.IsCompleted; i++)
        {
            time.Advance(TimeSpan.FromSeconds(10));
            await Task.Delay(20, Token);
        }

        (await started).IsAccepted.ShouldBeTrue();
        _source.Gets.ShouldBe(3);
        signIn.State.ShouldBe(PhoneSignInState.SignedIn);
    }

    [Fact]
    public async Task A_user_without_a_phone_is_not_registered()
    {
        _source.Logins.Clear();
        _source.Logins.Enqueue(null);
        await _phone.ConnectAsync(Token);
        using var signIn = new PhoneSignIn(_phone, _source);

        var result = await signIn.StartAsync(Token);

        result.IsAccepted.ShouldBeFalse();
        result.Failure!.Reason.ShouldBe(PhoneFailureReason.NotFound);
        signIn.State.ShouldBe(PhoneSignInState.NoPhone);
        Registers.ShouldBe(0);
    }

    [Fact]
    public async Task A_newer_sign_in_elsewhere_stops_this_phone_and_the_app_is_asked_about_this_login()
    {
        using var signIn = await SignInAsync();
        await UntilAsync(RegistrationState.Registered);

        _source.Current = false;
        await _provider.RenewRegistrationAsync(AccountId.Primary);

        var registration = await UntilAsync(RegistrationState.Failed);
        registration.Failure!.Reason.ShouldBe(PhoneFailureReason.InUseElsewhere);
        _source.AskedAbout.ShouldBe(["first"]);
        Registers.ShouldBe(1, "losing to a newer sign-in is not a refused login");
    }

    [Fact]
    public async Task A_refused_login_is_asked_for_again_and_a_new_one_is_used()
    {
        _source.Logins.Enqueue(Login("new password"));
        _provider.ArmFault(new SimulatedFault(SimulatedOperation.Register, SimulatedFaultKind.Refuse, PhoneFailureReason.Unauthorized));

        using var signIn = await SignInAsync();

        await UntilAsync(RegistrationState.Registered);
        Registers.ShouldBe(2);
    }

    [Fact]
    public async Task The_same_login_is_not_tried_again()
    {
        // The PBX blocks an address that repeats a refused login. Each request gives a new sign-in id.
        _source.Logins.Enqueue(Login("first") with { SignInId = "another sign-in" });
        _provider.ArmFault(new SimulatedFault(SimulatedOperation.Register, SimulatedFaultKind.Refuse, PhoneFailureReason.Unauthorized));

        using var signIn = await SignInAsync();

        await UntilAsync(RegistrationState.Failed);
        await AskedTwiceAsync();
        Registers.ShouldBe(1);
    }

    [Fact]
    public async Task A_new_login_that_is_refused_too_ends_it()
    {
        _source.Logins.Enqueue(Login("second"));
        _source.Logins.Enqueue(Login("third"));
        _provider.ArmFault(new SimulatedFault(
            SimulatedOperation.Register, SimulatedFaultKind.Refuse, PhoneFailureReason.Unauthorized, Occurrences: 3));

        using var signIn = await SignInAsync();

        await AskedTwiceAsync();
        await Task.Delay(200, Token);
        Registers.ShouldBe(2);
        _source.Gets.ShouldBe(2);
        _phone.CurrentSnapshot!.Registrations.Single().State.ShouldBe(RegistrationState.Failed);
    }

    private async Task<PhoneSignIn> SignInAsync()
    {
        await _phone.ConnectAsync(Token);
        var signIn = new PhoneSignIn(_phone, _source);
        (await signIn.StartAsync(Token)).IsAccepted.ShouldBeTrue();
        return signIn;
    }

    private async Task AskedTwiceAsync()
    {
        using var patience = CancellationTokenSource.CreateLinkedTokenSource(Token);
        patience.CancelAfter(Patience);

        while (_source.Gets < 2)
        {
            await Task.Delay(10, patience.Token);
        }

        await Task.Delay(100, Token); // Anything it would do with the answer.
    }

    private async Task<RegistrationSnapshot> UntilAsync(RegistrationState state)
    {
        using var patience = CancellationTokenSource.CreateLinkedTokenSource(Token);
        patience.CancelAfter(Patience);

        while (_phone.CurrentSnapshot?.Registrations is not [var registration, ..] || registration.State != state)
        {
            await Task.Delay(10, patience.Token);
        }

        return _phone.CurrentSnapshot!.Registrations.Single();
    }

    private static PhoneLogin Login(string password) => new(
        new Uri("wss://pbx.example.test:8089/ws"), "110", "pbx.example.test", password, SignInId: password);

    private static async Task WaitAsync(Func<bool> condition)
    {
        for (var i = 0; i < 500 && !condition(); i++)
        {
            await Task.Delay(10, TestContext.Current.CancellationToken);
        }

        condition().ShouldBeTrue();
    }

    private sealed class Source : IPhoneLoginSource
    {
        public Queue<PhoneLogin?> Logins { get; } = new([Login("first")]);

        public bool Current { get; set; } = true;

        public int Gets { get; private set; }

        public List<string?> AskedAbout { get; } = [];

        public List<string?> Claims { get; } = [];

        /// <summary>How many more asks for a login fail, as when the app's server is down.</summary>
        public int Unreachable { get; set; }

        public Task<PhoneLogin?> GetLoginAsync(CancellationToken cancellationToken)
        {
            Gets++;

            if (Unreachable > 0)
            {
                Unreachable--;
                throw new HttpRequestException("The app's server cannot be reached.");
            }

            return Task.FromResult(Logins.Count > 0 ? Logins.Dequeue() : null);
        }

        public Task ClaimAsync(PhoneLogin login, CancellationToken cancellationToken)
        {
            lock (Claims)
            {
                Claims.Add(login.SignInId);
            }

            return Task.CompletedTask;
        }

        public Task<bool> IsCurrentAsync(PhoneLogin login, CancellationToken cancellationToken)
        {
            AskedAbout.Add(login.SignInId);
            return Task.FromResult(Current);
        }
    }
}
