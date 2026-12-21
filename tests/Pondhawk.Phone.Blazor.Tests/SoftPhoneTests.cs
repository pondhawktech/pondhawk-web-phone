// Copyright (c) Pond Hawk Technologies Inc. All rights reserved.

using AngleSharp.Dom;
using Bunit;
using Microsoft.Extensions.DependencyInjection;
using Pondhawk.Phone.Core;
using Pondhawk.Phone.InProcess;
using Pondhawk.Phone.Providers;
using Pondhawk.Phone.Simulation;

namespace Pondhawk.Phone.Blazor.Tests;

/// <summary>The phone as its user sees it, on the real runtime with a simulated far end.</summary>
public sealed class SoftPhoneTests : IAsyncLifetime
{
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(10);

    private readonly BunitContext _page = new();
    private readonly SimulationPhoneProvider _far = new(new SimulationOptions
    {
        RecordsCalls = true,
        InitialDevices =
        [
            new AudioDevice("mic", "Desk microphone", AudioDeviceKind.Input, true, true, new Dictionary<string, string>()),
            new AudioDevice("headset", "Headset", AudioDeviceKind.Output, true, true, new Dictionary<string, string>()),
            new AudioDevice("room", "Room speakers", AudioDeviceKind.Output, false, true, new Dictionary<string, string>()),
        ],
    });

    private readonly InProcessPhoneClient _phone;
    private readonly BunitJSModuleInterop _script;

    public SoftPhoneTests()
    {
        _phone = new InProcessPhoneClient(_far, new InProcessPhoneClientOptions
        {
            Coordinator = new CoordinatorOptions { Recording = new RecordingPolicy { Enabled = true } },
        });
        _page.Services.AddSingleton<IPhoneClient>(_phone);
        _page.Services.AddPhoneUi();
        _script = _page.JSInterop.SetupModule("./_content/Pondhawk.Phone.Blazor/phone.js");
        _script.Mode = JSRuntimeMode.Loose;
        _script.Setup<bool>("start", _ => true).SetResult(true);
        _script.Setup<bool>("play", _ => true).SetResult(true);
    }

    private static CancellationToken Ct => Xunit.TestContext.Current.CancellationToken;

    private PhoneUi Ui => _page.Services.GetRequiredService<PhoneUi>();

    public async ValueTask InitializeAsync()
    {
        await _phone.ConnectAsync(Ct);
        await _phone.RegisterAsync(new RegistrationRequest(AccountId.Primary, "110", "example.test", "secret"), Ct);
    }

    public async ValueTask DisposeAsync()
    {
        await _page.DisposeAsync();
        await _phone.DisposeAsync();
    }

    [Fact]
    public void Until_the_phone_is_registered_it_says_so_and_does_not_dial()
    {
        var phone = Open();
        phone.WaitForAssertion(() => phone.Find(".phone-status").TextContent.ShouldBe("Ready"), Patience);

        _far.SetRegistrationState(
            AccountId.Primary,
            RegistrationState.Failed,
            PhoneFailure.Create(PhoneFailureReason.Unauthorized, "The login was refused."));

        phone.WaitForAssertion(() => phone.Find(".phone-status").TextContent.ShouldBe("The login was refused."), Patience);
        phone.Find(".phone-dialler input").Input("2002");
        phone.Find(".phone-dialler button[type=submit]").HasAttribute("disabled").ShouldBeTrue();
        phone.Find(".phone-dialler").Submit();
        _far.KnownCalls.ShouldBeEmpty();
    }

    [Fact]
    public void A_number_is_dialled_from_the_pad_and_the_call_is_muted_held_and_ended()
    {
        var phone = Open();
        WaitForReady(phone);

        foreach (var key in "2002")
        {
            phone.InvokeAsync(() => phone.Find($".phone-keypad button[aria-label='{key}']").Click());
        }

        phone.Find(".phone-dialler").Submit();
        WaitForText(phone, "Ringing…");
        WaitForSound("ringback", null);

        _far.RemoteAnswer(_far.FindByRemoteNumber("2002")!.Value);
        WaitForText(phone, "Connected");
        _script.Invocations.ShouldContain(i => i.Identifier == "guard" && Equals(i.Arguments[0], true));

        Press(phone, "Mute");
        WaitForButton(phone, "Unmute");
        Press(phone, "Hold");
        WaitForText(phone, "On hold");
        Press(phone, "Resume");
        WaitForText(phone, "Connected");
        Press(phone, "Hang up");
        WaitForText(phone, "Call ended");
        phone.WaitForAssertion(() => _script.Invocations.Last(i => i.Identifier == "guard").Arguments[0].ShouldBe(false), Patience);
    }

    [Fact]
    public void An_incoming_call_rings_on_the_chosen_speaker_opens_the_phone_and_tells_the_app_once()
    {
        var announced = new List<string>();
        var phone = _page.Render<SoftPhone>(p => p.Add(x => x.OnIncomingCall, call => announced.Add(call.RemoteParty.Number)));
        phone.WaitForAssertion(() => _script.Invocations.ShouldContain(i => i.Identifier == "start"), Patience);
        phone.FindAll(".phone-panel").ShouldBeEmpty();

        Ui.Open();
        phone.WaitForElement("button[aria-label='Sound settings']", Patience).Click();
        phone.WaitForAssertion(() => phone.FindAll("select").Count.ShouldBe(3), Patience);
        phone.WaitForAssertion(() => phone.FindAll("select")[2].Change("room"), Patience);
        phone.WaitForAssertion(
            () => _script.Invocations.Last(i => i.Identifier == "saveDevices").Arguments.ShouldBe([null, null, "room"]), Patience);
        Ui.Close();

        _far.InjectIncomingCall("+18135550100");

        WaitForText(phone, "Incoming call");
        phone.WaitForElement(".phone-party strong", Patience).TextContent.ShouldBe("(813) 555-0100");
        WaitForSound("ring", "room");
        phone.WaitForAssertion(() => announced.ShouldBe(["+18135550100"]), Patience);

        // A layout that is replaced while the phone rings must not announce the call again.
        var second = _page.Render<SoftPhone>(p => p.Add(x => x.OnIncomingCall, call => announced.Add("again")));
        WaitForText(second, "Incoming call");

        Press(phone, "Answer");
        WaitForText(phone, "Connected");
        phone.WaitForAssertion(() => _script.Invocations.ShouldContain(i => i.Identifier == "stopSound"), Patience);
        announced.Count.ShouldBe(1);
    }

    [Fact]
    public void A_second_caller_is_heard_as_a_quiet_tone_and_answering_holds_the_first()
    {
        var phone = Open();
        WaitForReady(phone);
        Receive(phone, "2001");

        _far.InjectIncomingCall("2002");
        WaitForButton(phone, "Hold and answer");
        WaitForSound("waiting", null);
        Press(phone, "Hold and answer");

        phone.WaitForAssertion(() =>
        {
            Card(phone, "2001").TextContent.ShouldContain("On hold");
            Card(phone, "2002").TextContent.ShouldContain("Connected");
            phone.FindAll(".phone-dialler, .phone-add").ShouldBeEmpty("both lines are in use");
        }, Patience);
    }

    [Fact]
    public void Keys_pressed_during_a_call_are_sent_on_it()
    {
        var phone = Open();
        WaitForReady(phone);
        Receive(phone, "2001");

        Press(phone, "Keypad");
        phone.InvokeAsync(() => phone.Find(".phone-call button[aria-label='5']").Click());
        phone.InvokeAsync(() => phone.Find(".phone-call button[aria-label='Hash']").Click());

        phone.WaitForAssertion(() => phone.Find(".phone-digits").TextContent.ShouldBe("5#"), Patience);
        Eventually(() => _far.History.Count(entry => entry.What.StartsWith("Dtmf(", StringComparison.Ordinal)).ShouldBe(2));
    }

    [Fact]
    public void A_call_is_transferred_at_once()
    {
        var phone = Open();
        WaitForReady(phone);
        Receive(phone, "2001");

        Press(phone, "Transfer");
        phone.WaitForElement(".phone-transfer input", Patience).Input("813-555-0100");
        Press(phone, "Transfer now");

        phone.WaitForAssertion(
            () => phone.Find(".phone-message").TextContent.ShouldContain("Transferred to (813) 555-0100."), Patience);
        _far.History.ShouldContain(entry => entry.What == "BlindTransfer(8135550100)");
    }

    [Fact]
    public void A_call_is_transferred_after_talking_to_the_other_person()
    {
        var phone = Open();
        WaitForReady(phone);
        Receive(phone, "2001");

        Press(phone, "Transfer");
        phone.WaitForElement(".phone-transfer input", Patience).Input("2002");
        phone.Find(".phone-transfer").Submit(); // Enter: a blind transfer takes its own click

        phone.WaitForAssertion(
            () => phone.Find(".phone-transfer-bar").TextContent.ShouldContain("Ringing. The first caller is on hold."), Patience);
        Button(phone, "Complete transfer").HasAttribute("disabled").ShouldBeTrue("nobody has answered yet");

        _far.RemoteAnswer(_far.FindByRemoteNumber("2002")!.Value);
        phone.WaitForAssertion(() => Button(phone, "Complete transfer").HasAttribute("disabled").ShouldBeFalse(), Patience);

        // The two calls belong to the transfer now, so neither can be resumed or sent elsewhere. The buttons keep
        // their places.
        phone.FindAll("button").Where(b => b.TextContent.Trim() is "Resume" or "Transfer")
            .ShouldAllBe(b => b.HasAttribute("disabled"));

        Press(phone, "Complete transfer");
        phone.WaitForAssertion(() => phone.Find(".phone-message").TextContent.ShouldContain("Transferred to 2002."), Patience);
        phone.FindAll(".phone-transfer-bar").ShouldBeEmpty();
    }

    [Fact]
    public void After_an_outside_call_the_phone_shows_wrap_up_until_the_agent_is_done()
    {
        var phone = Open();
        WaitForReady(phone);
        Receive(phone, "+18135550100");
        Press(phone, "Hang up");

        phone.WaitForAssertion(() => phone.Find(".phone-status").TextContent.ShouldBe("Wrap-up"), Patience);
        phone.Find(".phone-wrap-up time").TextContent.ShouldBeOneOf("1:00", "0:59", "0:58");

        Press(phone, "More time");
        phone.WaitForAssertion(() => phone.Find(".phone-wrap-up time").TextContent.ShouldStartWith("1:5"), Patience);

        Ui.Close();
        phone.WaitForAssertion(() => phone.Find(".phone-launcher").TextContent.ShouldContain("Wrap-up"), Patience);
        Ui.Open();

        Press(phone, "Done");
        phone.WaitForAssertion(() => phone.Find(".phone-status").TextContent.ShouldBe("Ready"), Patience);
        phone.FindAll(".phone-wrap-up").ShouldBeEmpty();
    }

    [Fact]
    public void A_call_is_recorded_and_paused_and_the_closed_phone_shows_it()
    {
        var phone = Open();
        WaitForReady(phone);
        Receive(phone, "2001");
        WaitForText(phone, "Not recorded. Tell the other person first.");

        Press(phone, "Record");
        WaitForButton(phone, "Pause recording");
        phone.Find(".phone-recording.on [role=status]").TextContent.ShouldBe("Recording");

        Ui.Close();
        phone.WaitForAssertion(() => phone.Find(".phone-launcher").TextContent.ShouldContain("Recording"), Patience);
        Ui.Open();

        Press(phone, "Pause recording");
        WaitForText(phone, "Recording paused");
        WaitForButton(phone, "Resume recording");
        phone.FindAll(".phone-recording.on").ShouldBeEmpty();
    }

    [Fact]
    public void Do_not_disturb_is_one_click_and_says_how_many_calls_it_refused()
    {
        var phone = Open();
        WaitForReady(phone);
        const string Button = "button[aria-label='Do not disturb']";

        phone.InvokeAsync(() => phone.Find(Button).Click());
        phone.WaitForAssertion(() => phone.Find(Button).GetAttribute("aria-pressed").ShouldBe("true"), Patience);
        _far.InjectIncomingCall("2001");
        phone.WaitForAssertion(() => phone.Find(".phone-status").TextContent.ShouldBe("Do not disturb, 1 call refused"), Patience);
        phone.FindAll(".phone-call").ShouldBeEmpty();

        phone.InvokeAsync(() => phone.Find(Button).Click());
        phone.WaitForAssertion(() => phone.Find(".phone-status").TextContent.ShouldBe("Ready"), Patience);
    }

    [Fact]
    public void A_number_on_a_page_is_called_with_one_click()
    {
        var phone = _page.Render<SoftPhone>();
        var link = _page.Render<PhoneLink>(p => p.Add(x => x.Number, "+1 (813) 555-0100"));

        link.Find("button").Click();

        phone.WaitForAssertion(() => _far.FindByRemoteNumber("18135550100").ShouldNotBeNull(), Patience);
        Ui.IsOpen.ShouldBeTrue();
        _page.Render<PhoneLink>(p => p.Add(x => x.Number, "unknown")).FindAll("button").ShouldBeEmpty();
    }

    [Fact]
    public void A_refused_command_is_explained()
    {
        var phone = Open();
        WaitForReady(phone);
        Receive(phone, "2001");
        _far.InjectIncomingCall("2002");
        WaitForButton(phone, "Hold and answer");

        _ = phone.InvokeAsync(() => Ui.CallAsync("2003"));

        phone.WaitForAssertion(() => phone.Find("[role=alert]").TextContent.ShouldContain("Both lines are occupied."), Patience);
    }

    [Fact]
    public void The_devices_chosen_last_time_are_chosen_again()
    {
        _script.Setup<string?[]?>("loadDevices").SetResult([null, "gone", "room"]);
        Open();

        // The speaker that is not there is left alone, and comes back when it is plugged in.
        _page.Render<SoftPhone>().WaitForAssertion(
            () => _phone.CurrentSnapshot!.AudioDevices.RingDevice?.Id.ShouldBe("room"), Patience);
        _phone.CurrentSnapshot!.AudioDevices.OutputDevice?.Id.ShouldNotBe("gone");
    }

    [Fact]
    public void When_the_browser_blocks_sound_the_user_is_told_until_it_is_allowed()
    {
        _script.Setup<bool>("start", _ => true).SetResult(false);
        var phone = Open();

        phone.WaitForAssertion(() => phone.Markup.ShouldContain("turn on the ringtone"), Patience);
        _ = phone.InvokeAsync(phone.Instance.SoundAllowed);
        phone.WaitForAssertion(() => phone.Markup.ShouldNotContain("turn on the ringtone"), Patience);
    }

    [Fact]
    public void The_app_hears_of_an_answered_call_once_and_the_timer_is_not_read_aloud()
    {
        var answered = new List<string>();
        Ui.Open();
        var phone = _page.Render<SoftPhone>(p => p.Add(x => x.OnCallAnswered, call => answered.Add(call.RemoteParty.Number)));
        WaitForReady(phone);

        _far.InjectIncomingCall("2001");
        WaitForText(phone, "Incoming call");
        answered.ShouldBeEmpty("ringing is not answering");
        Press(phone, "Answer");
        WaitForText(phone, "Connected");

        phone.WaitForAssertion(() => answered.ShouldBe(["2001"]), Patience);
        phone.FindAll(".phone-call [role=status] time").ShouldBeEmpty();
        phone.FindAll(".phone-call .phone-state time").ShouldNotBeEmpty();
        phone.Find(".phone-call .phone-state [role=status]").TextContent.Trim().ShouldBe("Connected");
    }

    [Fact]
    public void The_call_buttons_keep_their_places_on_hold()
    {
        var phone = Open();
        WaitForReady(phone);
        Receive(phone, "2001");
        var before = Buttons(phone).ToList();

        Press(phone, "Hold");
        WaitForButton(phone, "Resume");

        var after = Buttons(phone).ToList();
        after.IndexOf("Hang up").ShouldBe(before.IndexOf("Hang up"));
        after.IndexOf("Keypad").ShouldBe(before.IndexOf("Keypad"));
        after.IndexOf("Resume").ShouldBe(before.IndexOf("Hold"));
        Button(phone, "Keypad").HasAttribute("disabled").ShouldBeTrue();
    }

    [Fact]
    public void The_closed_phone_says_the_agent_is_muted()
    {
        var phone = Open();
        WaitForReady(phone);
        Receive(phone, "2001");
        Press(phone, "Mute");
        phone.WaitForAssertion(() => _phone.CurrentSnapshot!.IsMuted.ShouldBeTrue(), Patience);

        phone.InvokeAsync(Ui.Close);

        phone.WaitForAssertion(() => phone.Find(".phone-launcher").TextContent.ShouldContain("Muted"), Patience);
        phone.Find(".phone-launcher").GetAttribute("aria-label")!.ShouldStartWith("Open the phone: on a call, Muted");
    }

    [Theory]
    [InlineData(PhoneFailureReason.InUseElsewhere, true, "Use the phone here")]
    [InlineData(PhoneFailureReason.Unauthorized, true, "Try again")]
    [InlineData(PhoneFailureReason.Unauthorized, false, "Reload")]
    [InlineData(PhoneFailureReason.AudioDeviceUnavailable, true, "Try again")]
    public void A_phone_that_stopped_offers_a_way_out(PhoneFailureReason reason, bool signIn, string action)
    {
        var registration = new RegistrationSnapshot(
            AccountId.Primary, RegistrationState.Failed, "110@x", DateTimeOffset.UnixEpoch, null, null, PhoneFailure.Create(reason, "x"));

        PhoneText.Remedy(registration, signIn)!.Value.Action.ShouldBe(action);
    }

    [Fact]
    public async Task The_keys_answer_mute_hold_and_hang_up()
    {
        Ui.Open();
        var phone = _page.Render<SoftPhone>(p => p.Add(x => x.Shortcuts, PhoneShortcuts.Default));
        WaitForReady(phone);
        Eventually(() => _script.Invocations.Last(i => i.Identifier == "shortcuts").Arguments[0]
            .ShouldBeOfType<Dictionary<string, string?>>()["answer"].ShouldBe("Alt+Shift+A"));

        _far.InjectIncomingCall("2001");
        WaitForText(phone, "Incoming call");
        Button(phone, "Answer").GetAttribute("aria-keyshortcuts").ShouldBe("Alt+Shift+A");
        await phone.InvokeAsync(() => phone.Instance.Shortcut("answer"));
        WaitForText(phone, "Connected");

        await phone.InvokeAsync(() => phone.Instance.Shortcut("mute"));
        phone.WaitForAssertion(() => _phone.CurrentSnapshot!.IsMuted.ShouldBeTrue(), Patience);
        await phone.InvokeAsync(() => phone.Instance.Shortcut("mute"));
        phone.WaitForAssertion(() => _phone.CurrentSnapshot!.IsMuted.ShouldBeFalse(), Patience);

        await phone.InvokeAsync(() => phone.Instance.Shortcut("hold"));
        WaitForButton(phone, "Resume");
        await phone.InvokeAsync(() => phone.Instance.Shortcut("hold"));
        WaitForButton(phone, "Hold");

        await phone.InvokeAsync(() => phone.Instance.Shortcut("hangUp"));
        phone.WaitForAssertion(() => _phone.CurrentSnapshot!.Calls.ShouldAllBe(c => c.IsTerminal), Patience);
    }

    [Fact]
    public void Without_keys_none_are_listened_for()
    {
        var phone = Open();
        WaitForReady(phone);

        Eventually(() => _script.Invocations.ShouldContain(i => i.Identifier == "shortcuts"));
        _script.Invocations.Last(i => i.Identifier == "shortcuts").Arguments[0].ShouldBeNull();
        _script.Invocations.ShouldNotContain(i => i.Identifier == "allowNotifications");
    }

    [Fact]
    public void A_call_while_the_page_is_hidden_is_notified_and_the_notice_goes_when_it_is_answered()
    {
        Ui.Open();
        var phone = _page.Render<SoftPhone>(p => p.Add(x => x.NotifyCalls, true));
        WaitForReady(phone);
        Eventually(() => _script.Invocations.ShouldContain(i => i.Identifier == "allowNotifications"));

        _far.InjectIncomingCall("+18135550100");
        Eventually(() => _script.Invocations.ShouldContain(i => i.Identifier == "notifyCall"));
        var notified = _script.Invocations.Single(i => i.Identifier == "notifyCall");
        notified.Arguments[1].ShouldBe("Incoming call");
        notified.Arguments[2].ShouldBe("(813) 555-0100");

        Press(phone, "Answer");
        Eventually(() => _script.Invocations.ShouldContain(
            i => i.Identifier == "clearNotification" && Equals(i.Arguments[0], notified.Arguments[0])));
    }

    // For what the phone does that no render shows: the far end's history, and calls to the script.
    private static void Eventually(Action assertion)
    {
        var until = DateTime.UtcNow + Patience;
        while (true)
        {
            try
            {
                assertion();
                return;
            }
            // bUnit's list of script calls grows on the renderer's thread while this one reads it.
            catch (Exception exception) when (exception is ShouldAssertException or InvalidOperationException && DateTime.UtcNow < until)
            {
                Thread.Sleep(10);
            }
        }
    }

    private IRenderedComponent<SoftPhone> Open()
    {
        Ui.Open();
        var phone = _page.Render<SoftPhone>();
        phone.WaitForAssertion(() => _script.Invocations.ShouldContain(i => i.Identifier == "start"), Patience);
        return phone;
    }

    private static void WaitForReady(IRenderedComponent<SoftPhone> phone) => WaitForText(phone, "Ready");

    private void Receive(IRenderedComponent<SoftPhone> phone, string from)
    {
        _far.InjectIncomingCall(from);
        Press(phone, "Answer");
        WaitForText(phone, "Connected");
    }

    private void WaitForSound(string name, string? device) => _page.Render<PhoneLink>(p => p.Add(x => x.Number, ""))
        .WaitForAssertion(() => _script.Invocations.ShouldContain(
            i => i.Identifier == "play" && Equals(i.Arguments[0], name) && (device == null || Equals(i.Arguments[1], device))), Patience);

    private static void WaitForText(IRenderedComponent<SoftPhone> phone, string text) =>
        phone.WaitForAssertion(() => phone.Find(".pondhawk-phone").TextContent.ShouldContain(text), Patience);

    private static void WaitForButton(IRenderedComponent<SoftPhone> phone, string text) =>
        phone.WaitForAssertion(() => Button(phone, text).HasAttribute("disabled").ShouldBeFalse(), Patience);

    private static void Press(IRenderedComponent<SoftPhone> phone, string text)
    {
        WaitForButton(phone, text);
        phone.InvokeAsync(() => Button(phone, text).Click());
    }

    private static IElement Button(IRenderedComponent<SoftPhone> phone, string text) =>
        phone.FindAll("button").FirstOrDefault(b => b.TextContent.Trim() == text)
        ?? throw new ShouldAssertException($"No button '{text}'. There are: {string.Join(", ", Buttons(phone))}");

    private static IEnumerable<string> Buttons(IRenderedComponent<SoftPhone> phone) =>
        [.. phone.FindAll("button").Select(b => b.TextContent.Trim()).Where(t => t.Length > 1)];

    private static IElement Card(IRenderedComponent<SoftPhone> phone, string number) =>
        phone.Find($".phone-call[aria-label='Call with {number}']");
}
