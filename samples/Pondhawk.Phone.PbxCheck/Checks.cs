// Copyright (c) Pond Hawk Technologies Inc. All rights reserved.

using System.Diagnostics;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.JSInterop;
using Pondhawk.Phone.Core;

namespace Pondhawk.Phone.PbxCheck;

/// <summary>
/// The whole phone against the real PBX, through the same API an app uses.
/// </summary>
/// <remarks>
/// Every call stays inside the PBX. Transfers need a call between two parties, so the extension
/// calls itself: both ends are in this phone, and the PBX joins them.
/// </remarks>
internal sealed class Checks(IJSRuntime javaScript, Action<string> log)
{
    private const string EchoTest = "*43";

    private JsonElement _login;

    public async Task<bool> RunAsync(Uri config, string suite)
    {
        using var http = new HttpClient();
        _login = JsonDocument.Parse(await http.GetStringAsync(config)).RootElement;

        (string Name, Func<Task> Body)[] checks = suite switch
        {
            "denied" => [("a refused microphone stops registration, with a reason", DeniedAsync)],
            "lines" => [("two lines, devices, and a phone open twice", LinesAsync)],
            "recording" => [("recording, paused and resumed, then a blind transfer", RecordingAsync)],
            "blind" => [("blind transfer", BlindAsync)],
            "attended" => [("attended transfer", AttendedAsync)],
            _ => [("a call survives a closed and a dead connection", ConnectionAsync)],
        };

        foreach (var (name, body) in checks)
        {
            var started = Stopwatch.GetTimestamp();

            try
            {
                await body();
                log($"PASS  {name} ({Stopwatch.GetElapsedTime(started).TotalSeconds:F0} s)");
            }
            catch (Exception exception)
            {
                log($"FAIL  {name}: {exception.Message}");
                return false;
            }
        }

        return true;
    }

    private async Task DeniedAsync()
    {
        await using var phone = NewPhone();
        await phone.ConnectAsync();
        await phone.RegisterAsync(Login());
        var registration = await Registration(phone, RegistrationState.Failed);
        Need(registration.Failure?.Reason == PhoneFailureReason.AudioDeviceUnavailable, $"{registration.Failure}");
        log($"      \"{registration.Failure!.Message}\"");
    }

    private async Task LinesAsync()
    {
        await using var phone = await RegisteredAsync();

        await using (var other = NewPhone())
        {
            await other.ConnectAsync();
            await other.RegisterAsync(Login());
            var refused = await Registration(other, RegistrationState.Failed);
            log($"      second phone: \"{refused.Failure!.Message}\"");
            Need(refused.Failure.Reason == PhoneFailureReason.InvalidState, "the second phone should be refused");
        }

        var devices = await phone.GetAudioDevicesAsync();
        log($"      {devices.Count} devices: {string.Join(", ", devices.Select(d => $"{d.Kind} {d.DisplayName}"))}");

        var first = await DialAsync(phone, EchoTest);
        await HasAudioAsync(0, "first call");

        var second = await DialAsync(phone, EchoTest);
        await HasAudioAsync(1, "second call");
        Need(Call(phone, first).HoldState == HoldState.LocalHeld, "the second call should hold the first");

        await phone.SwitchToAsync(first);
        await UntilAsync(phone, s => Audible(s, first) && !Audible(s, second), "switched to the first call");
        await HasAudioAsync(0, "first call again");

        await using var feed = new PhoneActivityFeed(phone, [new NoticeLog(log)]);
        feed.Start();

        var microphone = devices.Last(d => d.Kind == AudioDeviceKind.Input);
        var speaker = devices.Last(d => d.Kind == AudioDeviceKind.Output);
        await phone.SelectAudioDevicesAsync(new AudioDeviceSelection(microphone.Id, speaker.Id));
        await UntilAsync(
            phone,
            s => s.AudioDevices.InputDevice?.Id == microphone.Id && s.AudioDevices.OutputDevice?.Id == speaker.Id,
            "devices changed");
        await HasAudioAsync(0, $"after changing to {microphone.DisplayName}");

        await phone.HangUpAsync(first);
        await EndedAsync(phone, first, CallDisposition.LocalHangUp);
        await phone.ResumeAsync(second);
        await UntilAsync(phone, s => Audible(s, second), "resumed the second call");
        await EndEchoTestAsync(phone, second);
        await phone.UnregisterAsync(AccountId.Primary);
        await Registration(phone, RegistrationState.Unregistered);
    }

    private async Task BlindAsync()
    {
        await using var phone = await RegisteredAsync();
        var (near, far) = await CallMyselfAsync(phone);

        await phone.BlindTransferAsync(near, EchoTest);
        await EndedAsync(phone, near, CallDisposition.BlindTransferred);
        log($"      workflow: {phone.CurrentSnapshot!.BlindTransfers.Single().State}");

        await ResumeAsync(phone, far);
        await HasAudioAsync(1, "the other party, now at the echo test");
        await phone.HangUpAsync(far);
        await EndedAsync(phone, far, CallDisposition.LocalHangUp);
    }

    /// <summary>
    /// Records this phone calling itself. The PBX stops after the transfer, because the echo test is not a
    /// person. Look in the bucket for the file.
    /// </summary>
    private async Task RecordingAsync()
    {
        await using var phone = await RegisteredAsync();
        var (near, far) = await CallMyselfAsync(phone);
        await UntilAsync(phone, s => Recording(s, near).State == RecordingState.Ready && Recording(s, far).State == RecordingState.Ready, "the PBX is ready to record");
        var id = Call(phone, near).Recording.Id;
        Need(id is not null && id == Call(phone, far).Recording.Id, $"both ends should share one id: {id}, {Call(phone, far).Recording.Id}");

        await SetAsync(true, RecordingState.Recording);
        await Task.Delay(3000);
        await SetAsync(false, RecordingState.Paused);
        await Task.Delay(4000);
        await SetAsync(true, RecordingState.Recording);
        await Task.Delay(3000);

        await phone.BlindTransferAsync(far, EchoTest);
        await EndedAsync(phone, far, CallDisposition.BlindTransferred);
        await Task.Delay(3000);
        log($"      after the transfer: {Call(phone, near).Recording}");
        await phone.HangUpAsync(near);
        await EndedAsync(phone, near, CallDisposition.LocalHangUp);
        Need(Call(phone, near).Recording is { Exists: true } last && last.Id == id, "the ended call should name its recording");
        log($"      recording id {id}: 6 to 8 s, without the pause of 4 s");

        async Task SetAsync(bool on, RecordingState expected)
        {
            var started = Stopwatch.GetTimestamp();
            var accepted = await phone.SetRecordingAsync(far, on);
            Need(accepted.IsAccepted, $"{accepted.Failure}");
            await UntilAsync(phone, s => Recording(s, far) is { IsPending: false } r && r.State == expected, $"recording {expected}", 5);
            log($"      {expected} after {Stopwatch.GetElapsedTime(started).TotalMilliseconds:F0} ms");
        }

        static CallRecordingSnapshot Recording(PhoneSnapshot snapshot, CallId call) => snapshot.Calls.Single(c => c.Id == call).Recording;
    }

    private async Task AttendedAsync()
    {
        await using var phone = await RegisteredAsync();
        var states = new List<AttendedTransferState>();
        phone.SnapshotChanged += (_, s) =>
        {
            if (s.AttendedTransfers.SingleOrDefault() is { } t && states.LastOrDefault() != t.State)
            {
                states.Add(t.State);
            }
        };

        var (near, far) = await CallMyselfAsync(phone);
        var transfer = await phone.BeginAttendedTransferAsync(near, EchoTest);
        Need(transfer.IsAccepted, $"{transfer.Failure}");
        await UntilAsync(
            phone,
            s => s.AttendedTransfers.Single().State == AttendedTransferState.ConsultationConnected,
            "consultation answered");

        var consultation = phone.CurrentSnapshot!.AttendedTransfers.Single().ConsultationCallId!.Value;
        await phone.CompleteAttendedTransferAsync(transfer.Value);
        await EndedAsync(phone, near, CallDisposition.AttendedTransferred);
        await EndedAsync(phone, consultation, CallDisposition.AttendedTransferred);
        log($"      workflow: {string.Join(", ", states)}");
        Need(states.LastOrDefault() == AttendedTransferState.Completed, "the workflow should complete");

        await ResumeAsync(phone, far);
        await HasAudioAsync(1, "the other party, now at the echo test");
        await phone.HangUpAsync(far);
        await EndedAsync(phone, far, CallDisposition.LocalHangUp);
    }

    private async Task ConnectionAsync()
    {
        await using var phone = await RegisteredAsync(TimeSpan.FromSeconds(5));
        var call = await DialAsync(phone, EchoTest);

        await javaScript.InvokeVoidAsync("check.closeSocket");
        await Registration(phone, RegistrationState.Retrying);
        await Registration(phone, RegistrationState.Registered);
        await HasAudioAsync(0, "after a closed connection");

        await javaScript.InvokeVoidAsync("check.killSocket");
        var started = Stopwatch.GetTimestamp();
        await Registration(phone, RegistrationState.Retrying, seconds: 50);
        log($"      dead connection noticed after {Stopwatch.GetElapsedTime(started).TotalSeconds:F0} s");
        await Registration(phone, RegistrationState.Registered);
        await HasAudioAsync(0, "after a dead connection");

        await EndEchoTestAsync(phone, call);
    }

    // Each phone has its own services, as each would in its own browser tab.
    private IPhoneClient NewPhone(TimeSpan? checkEvery = null) => new ServiceCollection()
        .AddSingleton(javaScript)
        .AddPhone(phone =>
        {
            // The checks register by themselves, with RegistrationRequest, so no login source is asked.
            phone.LoginSource = _ => throw new NotSupportedException("The checks register by themselves.");
            phone.ConnectionCheckInterval = checkEvery ?? TimeSpan.FromMinutes(1);

            // One more line than a person gets, because one line is the phone calling itself.
            phone.Calls = new CoordinatorOptions
            {
                Lines = new TwoLinePolicy { MaximumCalls = 3 },
                Recording = new RecordingPolicy { Enabled = true },
            };
        })
        .BuildServiceProvider()
        .GetRequiredService<IPhoneClient>();

    private RegistrationRequest Login() => new(
        AccountId.Primary,
        _login.GetProperty("extension").GetString()!,
        _login.GetProperty("domain").GetString()!,
        _login.GetProperty("password").GetString()!)
    {
        Server = new Uri(_login.GetProperty("server").GetString()!),
    };

    private async Task<IPhoneClient> RegisteredAsync(TimeSpan? checkEvery = null)
    {
        var phone = NewPhone(checkEvery);
        await phone.ConnectAsync();
        await phone.RegisterAsync(Login());
        await UntilAsync(
            phone,
            s => s.Registrations.SingleOrDefault()?.State is RegistrationState.Registered or RegistrationState.Failed,
            "registered");
        var registration = phone.CurrentSnapshot!.Registrations.Single();
        Need(registration.State == RegistrationState.Registered, $"{registration.Failure?.Message}");
        return phone;
    }

    private static async Task<RegistrationSnapshot> Registration(
        IPhoneClient phone, RegistrationState state, int seconds = 15)
    {
        await UntilAsync(phone, s => s.Registrations.SingleOrDefault()?.State == state, $"registration {state}", seconds);
        return phone.CurrentSnapshot!.Registrations.Single();
    }

    private static async Task<CallId> DialAsync(IPhoneClient phone, string number)
    {
        var dialled = await phone.MakeCallAsync(new DialRequest(number, AccountId.Primary));
        Need(dialled.IsAccepted, $"{dialled.Failure}");
        await UntilAsync(
            phone, s => s.Calls.Single(c => c.Id == dialled.Value) is { } c && (c.State == CallState.Connected || c.IsTerminal), "answer");
        Need(Call(phone, dialled.Value).State == CallState.Connected, $"{Call(phone, dialled.Value).Failure}");
        return dialled.Value;
    }

    private async Task<(CallId Near, CallId Far)> CallMyselfAsync(IPhoneClient phone)
    {
        var near = (await phone.MakeCallAsync(
            new DialRequest(_login.GetProperty("extension").GetString()!, AccountId.Primary))).Value;
        await UntilAsync(phone, s => s.Calls.Any(c => c.State == CallState.IncomingRinging), "my own call ringing");
        var far = phone.CurrentSnapshot!.Calls.Single(c => c.Direction == CallDirection.Incoming).Id;
        await phone.AnswerAsync(far);
        await UntilAsync(phone, s => s.Calls.Count(c => c.State == CallState.Connected) == 2, "both ends connected");

        // Answering held the near end. It has to be off hold to be a conversation again.
        await ResumeAsync(phone, near);
        return (near, far);
    }

    private static async Task ResumeAsync(IPhoneClient phone, CallId call)
    {
        if (Call(phone, call).HoldState.HasFlag(HoldState.LocalHeld))
        {
            await phone.SwitchToAsync(call);
            await UntilAsync(phone, s => Audible(s, call), "resumed");
        }
    }

    private static Task EndedAsync(IPhoneClient phone, CallId call, CallDisposition expected) => UntilAsync(
        phone, s => s.Calls.Any(c => c.Id == call && c.Disposition == expected), $"call ended as {expected}");

    /// <summary># ends the echo test, but only after its spoken introduction of 22 s.</summary>
    private static async Task EndEchoTestAsync(IPhoneClient phone, CallId call)
    {
        for (var i = 0; i < 10 && !Call(phone, call).IsTerminal; i++)
        {
            await phone.SendDtmfAsync(call, DtmfDigit.Hash);
            await Task.Delay(3000);
        }

        await EndedAsync(phone, call, CallDisposition.RemoteHangUp);
    }

    private async Task HasAudioAsync(int peer, string what)
    {
        await Task.Delay(1000);
        var before = await javaScript.InvokeAsync<double[]>("check.audio", peer);
        await Task.Delay(2000);
        var after = await javaScript.InvokeAsync<double[]>("check.audio", peer);
        log($"      {what}: {after[0] - before[0]} packets received, {after[1] - before[1]} sent in 2 s");
        Need(after[0] - before[0] > 70 && after[1] - before[1] > 70, $"no audio: {what}");
    }

    private static PhoneCallSnapshot Call(IPhoneClient phone, CallId id) =>
        phone.CurrentSnapshot!.Calls.Single(c => c.Id == id);

    private static bool Audible(PhoneSnapshot snapshot, CallId id) =>
        snapshot.Calls.Any(c => c.Id == id && c.IsAudible && c.HoldState == HoldState.None);

    private static async Task UntilAsync(
        IPhoneClient phone, Func<PhoneSnapshot, bool> condition, string what, int seconds = 15)
    {
        var started = Stopwatch.GetTimestamp();

        while (!condition(phone.CurrentSnapshot!))
        {
            var s = phone.CurrentSnapshot!;
            Need(
                Stopwatch.GetElapsedTime(started).TotalSeconds < seconds,
                $"timed out: {what}. Calls: {string.Join("; ", s.Calls.Select(c => $"{c.Direction} {c.State} hold={c.HoldState} {c.Disposition} {c.Failure?.Message}"))}"
                + $" Transfers: {string.Join("; ", s.AttendedTransfers.Select(t => $"{t.State} {t.Failure?.Message}").Concat(s.BlindTransfers.Select(t => $"{t.State} {t.Failure?.Message}")))}");
            await Task.Delay(20);
        }
    }

    private static void Need(bool condition, string otherwise)
    {
        if (!condition)
        {
            throw new InvalidOperationException(otherwise);
        }
    }
}

/// <summary>Writes what the phone tells the agent, such as a lost speaker, to the check's log.</summary>
internal sealed class NoticeLog(Action<string> log) : IPhoneListener
{
    public Task OnEventAsync(PhoneActivity activity, CancellationToken cancellationToken)
    {
        if (activity is PhoneNotice notice)
        {
            log($"      notice: {notice.Message}");
        }

        return Task.CompletedTask;
    }
}
