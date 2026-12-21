// Copyright (c) Pond Hawk Technologies Inc. All rights reserved.

using Microsoft.Extensions.Time.Testing;
using Pondhawk.Phone.InProcess;
using Pondhawk.Phone.Providers;
using Pondhawk.Phone.WebRtc;

namespace Pondhawk.Phone.WebRtc.Tests;

/// <summary>What this provider decides for itself: registration retry, and how calls end.</summary>
public sealed class WebRtcPhoneProviderTests : IAsyncDisposable
{
    private static readonly TimeSpan RetryInterval = TimeSpan.FromSeconds(30);

    private readonly FakeEngine _engine = new();
    private readonly FakeTimeProvider _time = new();
    private readonly WebRtcPhoneProvider _provider;

    public WebRtcPhoneProviderTests() => _provider = new WebRtcPhoneProvider(
        _engine, new WebRtcPhoneOptions { Server = new Uri("wss://pbx.example.test:8089/ws") }, _time);

    public ValueTask DisposeAsync() => _provider.DisposeAsync();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    // ---------------------------------------------------------------------
    // Registration
    // ---------------------------------------------------------------------

    [Fact]
    public async Task A_refused_login_is_never_tried_again()
    {
        // The PBX blocks an address that repeats a refused login, which would take the desk phones
        // at that address down too.
        _engine.Silent.Add("register");
        await RegisterAsync();

        _engine.Report(new EngineEvent { Type = "registration-failed", Cause = "Authentication Error", Status = 401 });
        _engine.Report(new EngineEvent { Type = "disconnected" });
        _time.Advance(TimeSpan.FromHours(1));

        var last = LastRegistration();
        last.State.ShouldBe(RegistrationState.Failed);
        last.Failure!.Reason.ShouldBe(PhoneFailureReason.Unauthorized);
        _engine.Operations.ShouldBe(["register", "standDown"]);
    }

    [Fact]
    public async Task A_PBX_error_is_retried_after_the_configured_wait()
    {
        _engine.Silent.Add("register");
        await RegisterAsync();

        _engine.Report(new EngineEvent { Type = "registration-failed", Cause = "Unavailable", Status = 503 });

        var retrying = LastRegistration();
        retrying.State.ShouldBe(RegistrationState.Retrying);
        retrying.RetryAttempt.ShouldBe(1);
        retrying.NextRetryAt.ShouldBe(_time.GetUtcNow() + RetryInterval);

        _time.Advance(RetryInterval);
        LastRegistration().State.ShouldBe(RegistrationState.Registered);
        LastRegistration().RetryAttempt.ShouldBeNull();
    }

    [Fact]
    public async Task Retrying_stops_at_the_configured_maximum()
    {
        await RegisterAsync(maximumRetries: 2);

        for (var i = 0; i < 3; i++)
        {
            _engine.Report(new EngineEvent { Type = "disconnected", Status = 1006 });
        }

        LastRegistration().State.ShouldBe(RegistrationState.Failed);
        _engine.Operations.ShouldContain("standDown");
    }

    [Fact]
    public async Task A_connection_that_no_longer_answers_is_replaced()
    {
        // What a dropped VPN looks like: the connection is open, and nobody is there.
        await RegisterAsync();
        _engine.Silent.Add("refresh");

        _time.Advance(TimeSpan.FromMinutes(1));
        _engine.Operations.ShouldContain("refresh");
        _engine.Report(new EngineEvent { Type = "registration-failed", Cause = "Request Timeout" });

        _engine.Operations.ShouldContain("reconnect");
        LastRegistration().State.ShouldBe(RegistrationState.Retrying);

        _engine.Report(new EngineEvent { Type = "registered" });
        LastRegistration().State.ShouldBe(RegistrationState.Registered);
    }

    [Fact]
    public async Task Renewing_a_registration_is_not_reported_as_news()
    {
        await RegisterAsync();
        _time.Advance(TimeSpan.FromMinutes(10));
        Events().OfType<RegistrationStateChangedEvent>().Count().ShouldBe(1);
    }

    // ---------------------------------------------------------------------
    // Is this still the newest sign-in?
    // ---------------------------------------------------------------------

    [Fact]
    public async Task Every_registration_after_the_first_asks_the_app_first()
    {
        var asked = 0;
        await RegisterAsync(isCurrent: _ => { Interlocked.Increment(ref asked); return Task.FromResult(true); });
        asked.ShouldBe(0, "the login was just given");
        LastRegistration().State.ShouldBe(RegistrationState.Registered);

        // The minute's check, JsSIP's renewal, a new connection, and the page waking up.
        _time.Advance(TimeSpan.FromMinutes(1));
        await UntilAsync(() => Refreshes() == 2);

        foreach (var type in new[] { "expiring", "connected", "wake" })
        {
            var before = Refreshes();
            _engine.Report(new EngineEvent { Type = type });
            await UntilAsync(() => Refreshes() == before + 1);
        }

        asked.ShouldBe(4);
        LastRegistration().State.ShouldBe(RegistrationState.Registered);
    }

    [Fact]
    public async Task A_new_registration_while_the_app_is_still_asking_registers_once_the_answer_comes()
    {
        var answer = new TaskCompletionSource<bool>();
        await RegisterAsync(isCurrent: _ => answer.Task);
        _time.Advance(TimeSpan.FromMinutes(1)); // the minute check asks, and waits

        var again = await _provider.RegisterAsync(
            AccountId.Primary,
            new ProviderRegistrationOptions { UserName = "110", Domain = "pbx.example.test", Password = "new", RetryInterval = RetryInterval },
            Token);
        again.Accepted.ShouldBeTrue();
        var refreshes = _engine.Operations.Count(o => o == "refresh");

        answer.SetResult(true);
        await UntilAsync(() => _engine.Operations.Count(o => o == "refresh") > refreshes);

        LastRegistration().State.ShouldBe(RegistrationState.Registered);
    }

    [Fact]
    public async Task A_newer_sign_in_elsewhere_stops_this_phone()
    {
        var current = true;
        await RegisterAsync(isCurrent: _ => Task.FromResult(current));

        current = false;
        _time.Advance(TimeSpan.FromMinutes(1));
        await UntilAsync(() => LastRegistration().State == RegistrationState.Failed);

        LastRegistration().Failure!.Reason.ShouldBe(PhoneFailureReason.InUseElsewhere);
        _engine.Operations.ShouldContain("standDown");
        _engine.Operations.Count(o => o == "refresh").ShouldBe(1, "it never takes the extension back");

        _engine.Report(new EngineEvent { Type = "connected" });
        _time.Advance(TimeSpan.FromMinutes(10));
        _engine.Operations.Count(o => o == "refresh").ShouldBe(1);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task When_the_app_cannot_answer_the_phone_keeps_its_calls(bool slow)
    {
        // An app server that is down, or slow, must not stop the calls.
        await RegisterAsync(isCurrent: async token =>
        {
            if (!slow)
            {
                throw new HttpRequestException("The app's server cannot be reached.");
            }

            await Task.Delay(Timeout.Infinite, token);
            return false;
        });

        _time.Advance(TimeSpan.FromMinutes(1));

        if (slow)
        {
            await Task.Delay(50, Token);
            Refreshes().ShouldBe(1, "still waiting for the answer");
            _time.Advance(TimeSpan.FromSeconds(5));
        }

        await UntilAsync(() => Refreshes() == 2);
        LastRegistration().State.ShouldBe(RegistrationState.Registered);
    }

    [Fact]
    public async Task The_address_in_the_login_comes_first()
    {
        await RegisterAsync(server: "wss://other.example.test:8089/ws");
        _engine.Registered!.Server.ShouldBe("wss://other.example.test:8089/ws");
    }

    [Fact]
    public async Task A_login_without_an_address_is_refused()
    {
        await using var provider = new WebRtcPhoneProvider(_engine, new WebRtcPhoneOptions(), _time);
        await provider.StartAsync(new ProviderStartOptions(), Token);

        var result = await provider.RegisterAsync(
            AccountId.Primary,
            new ProviderRegistrationOptions { UserName = "110", Domain = "pbx.example.test", Password = "secret" },
            Token);

        result.Accepted.ShouldBeFalse();
        _engine.Operations.ShouldBeEmpty();
    }

    private int Refreshes() => _engine.Operations.Count(o => o == "refresh");

    private static async Task UntilAsync(Func<bool> condition)
    {
        for (var i = 0; i < 500 && !condition(); i++)
        {
            await Task.Delay(10, Token);
        }

        condition().ShouldBeTrue();
    }

    [Fact]
    public async Task A_phone_open_in_another_tab_or_without_a_microphone_says_so()
    {
        _engine.Silent.Add("register");
        await RegisterAsync();

        _engine.Report(new EngineEvent
        {
            Type = "registration-refused",
            Reason = PhoneFailureReason.AudioDeviceUnavailable,
            Message = "No microphone was found.",
        });

        LastRegistration().State.ShouldBe(RegistrationState.Failed);
        LastRegistration().Failure!.Message.ShouldBe("No microphone was found.");
    }

    // ---------------------------------------------------------------------
    // How calls end
    // ---------------------------------------------------------------------

    [Theory]
    [InlineData(486, PhoneFailureReason.Busy)]
    [InlineData(404, PhoneFailureReason.NotFound)]
    [InlineData(484, PhoneFailureReason.InvalidDestination)]
    [InlineData(603, PhoneFailureReason.RemoteRejected)]
    [InlineData(503, PhoneFailureReason.TemporarilyUnavailable)]
    public async Task A_call_the_PBX_refuses_says_why(int status, PhoneFailureReason expected)
    {
        var call = await DialAsync(connected: false);
        _engine.Ended(call.Value, "remote", "Rejected", status);

        var ended = Ended(call);
        ended.Disposition.ShouldBe(CallDisposition.Failed);
        ended.Failure!.Reason.ShouldBe(expected);
    }

    [Theory]
    [InlineData("remote", "Terminated", CallDisposition.RemoteHangUp)]
    [InlineData("local", "Terminated", CallDisposition.LocalHangUp)]
    [InlineData("local", "RTP Timeout", CallDisposition.Failed)]
    public async Task A_connected_call_ends_with_what_ended_it(string originator, string cause, CallDisposition expected)
    {
        var call = await DialAsync();
        _engine.Ended(call.Value, originator, cause);
        Ended(call).Disposition.ShouldBe(expected);
    }

    [Fact]
    public async Task A_caller_who_gives_up_is_a_missed_call()
    {
        await StartAsync();
        var call = new ProviderCallId(_engine.Incoming("5551234"));
        _engine.Ended(call.Value, "remote", "Canceled");
        Ended(call).Disposition.ShouldBe(CallDisposition.Missed);
    }

    [Fact]
    public async Task A_call_that_would_be_silent_fails_and_explains_itself()
    {
        var call = await DialAsync(connected: false);
        _engine.Report(new EngineEvent
        {
            Type = "ended",
            CallId = call.Value,
            Originator = "local",
            Cause = "Canceled",
            Reason = PhoneFailureReason.MediaFailure,
            Message = "The browser hides this computer's network address.",
        });

        Ended(call).Disposition.ShouldBe(CallDisposition.Failed);
        Ended(call).Failure!.Reason.ShouldBe(PhoneFailureReason.MediaFailure);
    }

    // ---------------------------------------------------------------------
    // Transfer
    // ---------------------------------------------------------------------

    [Fact]
    public async Task A_consultation_the_PBX_ends_before_it_answers_was_transferred()
    {
        _engine.Silent.Add("attendedTransfer");
        var (original, consultation) = await BeginAttendedAsync();

        // Asterisk ends the consultation as soon as it has joined the others, which can be before
        // its answer to the request arrives.
        _engine.Ended(consultation.Value, "remote", "Terminated");
        Events().OfType<CallTerminatedEvent>().ShouldBeEmpty("nobody knows yet whether it was transferred");

        _engine.Transfer(original.Value, TransferProgress.Accepted);
        _engine.Ended(original.Value, "remote", "Terminated");

        Ended(consultation).Disposition.ShouldBe(CallDisposition.AttendedTransferred);
        Ended(original).Disposition.ShouldBe(CallDisposition.AttendedTransferred);
    }

    [Fact]
    public async Task A_refused_transfer_leaves_the_customer_connected_and_reports_who_hung_up()
    {
        _engine.Silent.Add("attendedTransfer");
        var (original, consultation) = await BeginAttendedAsync();

        _engine.Ended(consultation.Value, "remote", "Terminated");
        _engine.Transfer(original.Value, TransferProgress.Failed, status: 603);

        Ended(consultation).Disposition.ShouldBe(CallDisposition.RemoteHangUp);
        Events().OfType<CallTerminatedEvent>().ShouldHaveSingleItem();

        (await _provider.HoldAsync(original, Token)).Accepted.ShouldBeTrue();
    }

    [Fact]
    public async Task Hanging_up_during_a_transfer_does_not_leave_the_other_call_behind()
    {
        _engine.Silent.Add("attendedTransfer");
        var (original, consultation) = await BeginAttendedAsync();

        _engine.Ended(consultation.Value, "remote", "Terminated");
        await _provider.HangUpAsync(original, Token);

        Ended(original).Disposition.ShouldBe(CallDisposition.LocalHangUp);
        Ended(consultation).Disposition.ShouldBe(CallDisposition.RemoteHangUp);
    }

    [Fact]
    public async Task The_phone_leaves_a_completed_transfer_even_if_the_PBX_does_not_hang_up()
    {
        var (original, consultation) = await BeginAttendedAsync();

        Ended(original).Disposition.ShouldBe(CallDisposition.AttendedTransferred);
        Ended(consultation).Disposition.ShouldBe(CallDisposition.AttendedTransferred);
    }

    // ---------------------------------------------------------------------
    // Keypad, and the whole phone
    // ---------------------------------------------------------------------

    [Fact]
    public async Task Every_key_sends_its_own_tone()
    {
        var call = await DialAsync();

        foreach (var digit in Enum.GetValues<DtmfDigit>())
        {
            var sent = await _provider.SendDtmfAsync(call, new DtmfRequest(digit), Token);
            sent.Accepted.ShouldBe(digit != DtmfDigit.Flash, "browsers have no hook-flash");
        }

        string.Concat(_engine.Operations.Where(o => o.StartsWith("dtmf", StringComparison.Ordinal)).Select(o => o.Split(' ')[2]))
            .ShouldBe("0123456789*#ABCD");
    }

    [Fact]
    public async Task The_whole_phone_completes_an_attended_transfer()
    {
        await using var phone = new InProcessPhoneClient(_provider);
        await phone.ConnectAsync(Token);
        await phone.RegisterAsync(new RegistrationRequest(AccountId.Primary, "110", "pbx.example.test", "secret"), Token);

        var customer = _engine.Incoming("5551234");
        await UntilAsync(phone, s => s.Calls.Count == 1);
        var callId = phone.CurrentSnapshot!.Calls.Single().Id;
        await phone.AnswerAsync(callId, Token);
        await UntilAsync(phone, s => s.Calls.Single().State == CallState.Connected);

        var begun = await phone.BeginAttendedTransferAsync(callId, "101", Token);
        begun.IsAccepted.ShouldBeTrue();
        await UntilAsync(phone, s => s.AttendedTransfers.Single().State == AttendedTransferState.ConsultationRinging);

        var consultation = _engine.Operations.Single(o => o.StartsWith("call ", StringComparison.Ordinal)).Split(' ')[1];
        _engine.State(consultation, CallState.Connecting);
        _engine.State(consultation, CallState.Connected);
        await UntilAsync(phone, s => s.AttendedTransfers.Single().State == AttendedTransferState.ConsultationConnected);

        (await phone.CompleteAttendedTransferAsync(begun.Value, Token)).IsAccepted.ShouldBeTrue();
        await UntilAsync(phone, s =>
            s.AttendedTransfers.Single().State == AttendedTransferState.Completed
            && s.Calls.Count == 2 && s.Calls.All(c => c.Disposition == CallDisposition.AttendedTransferred));

        _engine.Operations.ShouldContain($"attendedTransfer {customer} {consultation} 101");
    }

    private static async Task UntilAsync(InProcessPhoneClient phone, Func<PhoneSnapshot, bool> condition)
    {
        using var giveUp = CancellationTokenSource.CreateLinkedTokenSource(Token);
        giveUp.CancelAfter(TimeSpan.FromSeconds(10));

        await foreach (var _ in phone.ReadEventsAsync(giveUp.Token))
        {
            if (condition(phone.CurrentSnapshot!))
            {
                return;
            }
        }
    }

    // ---------------------------------------------------------------------
    // Recording
    // ---------------------------------------------------------------------

    [Theory]
    [InlineData("ready", RecordingState.Ready)]
    [InlineData("on", RecordingState.Recording)]
    [InlineData("paused", RecordingState.Paused)]
    [InlineData("unavailable", RecordingState.Unavailable)]
    public async Task The_PBX_says_whether_it_records(string said, RecordingState expected)
    {
        var call = await DialAsync();

        _engine.Report(new EngineEvent { Type = "recording", CallId = call.Value, Recording = said, RecordingId = "app-1" });

        var changed = Events().OfType<CallRecordingChangedEvent>().Single();
        (changed.CallId, changed.State, changed.RecordingId, changed.Failure).ShouldBe((call, expected, "app-1", null));
    }

    [Fact]
    public async Task A_state_this_version_does_not_know_is_ignored_and_a_refusal_keeps_its_reason()
    {
        var call = await DialAsync();

        _engine.Report(new EngineEvent { Type = "recording", CallId = call.Value, Recording = "melting" });
        _engine.Report(new EngineEvent { Type = "recording", CallId = call.Value, Recording = "ready", Cause = "disk-full" });

        Events().OfType<CallRecordingChangedEvent>().Single().Failure!.Message.ShouldContain("no room");
    }

    [Theory]
    [InlineData("pbx-1797780251-26", true)]
    [InlineData("../../other", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public async Task Only_a_safe_id_is_passed_on_because_an_app_builds_a_file_name_from_it(string? id, bool safe)
    {
        await StartAsync();

        _engine.Report(new EngineEvent { Type = "incoming", CallId = "c", Number = "101", RecordingId = id });

        Events().OfType<IncomingCallEvent>().Single().RecordingId.ShouldBe(safe ? id : null);
    }

    [Fact]
    public async Task A_request_to_record_goes_to_the_call()
    {
        var call = await DialAsync();

        (await _provider.SetRecordingAsync(call, true, Token)).Accepted.ShouldBeTrue();

        _engine.Operations[^1].ShouldBe($"record {call.Value} True");
    }

    private Task StartAsync() => _provider.StartAsync(new ProviderStartOptions(), Token);

    private async Task RegisterAsync(
        int maximumRetries = 0,
        Func<CancellationToken, Task<bool>>? isCurrent = null,
        string? server = null)
    {
        await StartAsync();

        var result = await _provider.RegisterAsync(
            AccountId.Primary,
            new ProviderRegistrationOptions
            {
                UserName = "110",
                Domain = "pbx.example.test",
                Password = "secret",
                RetryInterval = RetryInterval,
                MaximumRetries = maximumRetries,
                IsCurrent = isCurrent,
                ServerAddress = server,
            },
            Token);

        result.Accepted.ShouldBeTrue();
    }

    private async Task<ProviderCallId> DialAsync(bool connected = true)
    {
        await StartAsync();
        return await PlaceAsync(connected);
    }

    private async Task<ProviderCallId> PlaceAsync(bool connected = true)
    {
        var call = (await _provider.MakeCallAsync(AccountId.Primary, "101", CallToken.New(), Token)).Value;

        if (connected)
        {
            _engine.State(call.Value, CallState.Connecting);
            _engine.State(call.Value, CallState.Connected);
        }

        return call;
    }

    private async Task<(ProviderCallId Original, ProviderCallId Consultation)> BeginAttendedAsync()
    {
        var original = await DialAsync();
        var consultation = await PlaceAsync();
        (await _provider.AttendedTransferAsync(original, consultation, "101", Token)).Accepted.ShouldBeTrue();
        return (original, consultation);
    }

    private readonly List<ProviderEvent> _seen = [];

    private List<ProviderEvent> Events()
    {
        // Every event is written before the call that caused it returns, so none is still on its way.
        using var none = new CancellationTokenSource();
        var reader = _provider.ReadEventsAsync(none.Token).GetAsyncEnumerator(none.Token);

        while (reader.MoveNextAsync().AsTask() is { IsCompletedSuccessfully: true, Result: true })
        {
            _seen.Add(reader.Current);
        }

        none.Cancel();
        return _seen;
    }

    private RegistrationStateChangedEvent LastRegistration() => Events().OfType<RegistrationStateChangedEvent>().Last();

    private CallTerminatedEvent Ended(ProviderCallId call) =>
        Events().OfType<CallTerminatedEvent>().Single(e => e.CallId == call);
}
