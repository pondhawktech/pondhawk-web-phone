// Copyright (c) Pond Hawk Technologies Inc. All rights reserved.

using Pondhawk.Phone.Core;
using Pondhawk.Phone.Providers;

namespace Pondhawk.Phone.Core.Tests;

/// <summary>
/// Audio devices.
/// </summary>
/// <remarks>
/// The runtime advertises <see cref="PhoneFeatures.InputDeviceSelection"/> and
/// <see cref="PhoneFeatures.OutputDeviceSelection"/> in its required baseline, so it has to be able
/// to deliver them. These tests exist because for a while it could not: nothing ever asked the
/// provider what devices existed, so the effective devices were permanently null and the whole
/// section was present in name only.
/// </remarks>
public sealed class AudioDeviceTests
{
    [Fact]
    public async Task The_devices_the_provider_can_see_are_known_from_startup()
    {
        await using var harness = await CoordinatorHarness.StartAsync();

        harness.Coordinator.AvailableDevices.ShouldNotBeEmpty(
            "the runtime must ask, because a provider that never pushes a change would otherwise " +
            "leave this empty forever");

        harness.Coordinator.AvailableDevices.ShouldContain(d => d.Kind == AudioDeviceKind.Input);
        harness.Coordinator.AvailableDevices.ShouldContain(d => d.Kind == AudioDeviceKind.Output);
    }

    [Fact]
    public async Task Selecting_a_device_is_reflected_in_what_is_in_effect()
    {
        await using var harness = await CoordinatorHarness.StartAsync();

        var microphone = harness.Coordinator.AvailableDevices.First(d => d.Kind == AudioDeviceKind.Input);

        await harness.SubmitAsync(new SelectAudioDevicesCommand(
            new AudioDeviceSelection(InputDeviceId: microphone.Id))
        { Id = CommandId.New() });

        await harness.WaitForAsync(
            s => s.AudioDevices.InputDevice is not null,
            "the selected microphone should be reported as in effect");

        harness.Snapshot.AudioDevices.InputDevice!.Id.ShouldBe(microphone.Id);
    }

    [Fact]
    public async Task Selecting_a_device_that_does_not_exist_is_refused_by_the_provider()
    {
        await using var harness = await CoordinatorHarness.StartAsync();

        await harness.SubmitAsync(new SelectAudioDevicesCommand(
            new AudioDeviceSelection(InputDeviceId: "no-such-microphone"))
        { Id = CommandId.New() });

        // The command is accepted for submission; the refusal arrives from the provider, and the
        // effective device must not change to something that is not there.
        await harness.AdvanceAsync(TimeSpan.FromMilliseconds(1));

        harness.Snapshot.AudioDevices.InputDevice.ShouldBeNull();
    }

    [Fact]
    public async Task Unplugging_a_device_is_noticed_when_the_runtime_next_asks()
    {
        await using var harness = await CoordinatorHarness.StartAsync();

        var microphone = harness.Coordinator.AvailableDevices.First(d => d.Kind == AudioDeviceKind.Input);
        var before = harness.Coordinator.AvailableDevices.Count;

        harness.Provider.RemoveAudioDevice(microphone.Id);
        await harness.Coordinator.RefreshAudioDevicesAsync(TestContext.Current.CancellationToken);

        await harness.WaitForAsync(
            _ => harness.Coordinator.AvailableDevices.Count < before,
            "the unplugged device should be gone");

        harness.Coordinator.AvailableDevices.ShouldNotContain(d => d.Id == microphone.Id);
    }

    [Fact]
    public async Task Asking_again_with_nothing_changed_does_not_manufacture_an_event()
    {
        // Polling that announced a change every time would be noise, and a consumer would learn to
        // ignore the one announcement that mattered.
        await using var harness = await CoordinatorHarness.StartAsync();

        var before = harness.Events.OfType<AudioDevicesChangedEvent>().Count();

        await harness.Coordinator.RefreshAudioDevicesAsync(TestContext.Current.CancellationToken);
        await harness.Coordinator.RefreshAudioDevicesAsync(TestContext.Current.CancellationToken);
        await harness.AdvanceAsync(TimeSpan.FromMilliseconds(1));

        harness.Events.OfType<AudioDevicesChangedEvent>().Count().ShouldBe(before);
    }

    [Fact]
    public async Task A_ringer_is_accepted_even_though_the_provider_has_no_ring_concept()
    {
        // The agent at home needs the phone to ring on the room speakers while the headset stays on
        // their head, and two of the three surveyed providers have no distinct ring output at all.
        // The app plays the ringtone, so this is the phone's to record, not the stack's to permit
        // (D-6).
        await using var harness = await CoordinatorHarness.StartAsync();

        var result = await harness.SubmitAsync(new SelectAudioDevicesCommand(
            new AudioDeviceSelection(RingDeviceId: "sim-speaker-0"))
        { Id = CommandId.New() });

        result.IsAccepted.ShouldBeTrue();

        await harness.WaitForAsync(
            s => s.AudioDevices.RingDevice?.Id == "sim-speaker-0",
            "the chosen ringer should be reported back");
    }

    [Fact]
    public async Task The_ringer_is_chosen_from_ordinary_output_devices()
    {
        // A speaker is a speaker. Insisting on a separate ring kind would mean no provider that
        // enumerates plain outputs could offer a ringer — which is every provider surveyed,
        // including the simulation, whose speaker is AudioDeviceKind.Output.
        await using var harness = await CoordinatorHarness.StartAsync();

        var speaker = harness.Coordinator.AvailableDevices.First(d => d.Kind == AudioDeviceKind.Output);

        await harness.SubmitAsync(new SelectAudioDevicesCommand(
            new AudioDeviceSelection(RingDeviceId: speaker.Id))
        { Id = CommandId.New() });

        await harness.WaitForAsync(
            s => s.AudioDevices.RingDevice?.Id == speaker.Id,
            "an output device should be selectable as the ringer");
    }

    [Fact]
    public async Task Choosing_a_ringer_does_not_disturb_the_microphone_or_the_headset()
    {
        // Three independent selections. Setting one must not clear the others, or an agent picking
        // a ringer would silently lose the headset they had already chosen.
        await using var harness = await CoordinatorHarness.StartAsync();

        await harness.SubmitAsync(new SelectAudioDevicesCommand(
            new AudioDeviceSelection("sim-mic-0", "sim-speaker-0"))
        { Id = CommandId.New() });

        await harness.WaitForAsync(
            s => s.AudioDevices.InputDevice?.Id == "sim-mic-0"
              && s.AudioDevices.OutputDevice?.Id == "sim-speaker-0",
            "the microphone and headset should be in effect");

        await harness.SubmitAsync(new SelectAudioDevicesCommand(
            new AudioDeviceSelection(RingDeviceId: "sim-speaker-0"))
        { Id = CommandId.New() });

        await harness.WaitForAsync(
            s => s.AudioDevices.RingDevice?.Id == "sim-speaker-0"
              && s.AudioDevices.InputDevice?.Id == "sim-mic-0"
              && s.AudioDevices.OutputDevice?.Id == "sim-speaker-0",
            "all three selections should stand together");
    }

    [Fact]
    public async Task A_ringer_the_machine_does_not_have_is_reported_as_unknown_rather_than_invented()
    {
        // Consistent with the rest of device resolution: an identifier that resolves to nothing is
        // left null. An app can see its choice did not take and offer the list again.
        await using var harness = await CoordinatorHarness.StartAsync();

        var result = await harness.SubmitAsync(new SelectAudioDevicesCommand(
            new AudioDeviceSelection(RingDeviceId: "no-such-speaker"))
        { Id = CommandId.New() });

        result.IsAccepted.ShouldBeTrue();
        await harness.AdvanceAsync(TimeSpan.FromMilliseconds(1));

        harness.Snapshot.AudioDevices.RingDevice.ShouldBeNull();
    }
}

/// <summary>Mute, and the third-call policy that is supposed to do nothing.</summary>
public sealed class MuteAndIgnorePolicyTests
{
    [Fact]
    public async Task Muting_before_a_call_still_mutes_the_call_that_arrives()
    {
        // The bug this replaces: the snapshot said muted and the microphone was live, because mute
        // was only ever sent for the call that held the devices at the moment it was pressed.
        await using var harness = await CoordinatorHarness.StartAsync();

        await harness.SubmitAsync(new SetMuteCommand(true) { Id = CommandId.New() });
        await harness.WaitForAsync(s => s.IsMuted, "the phone should report itself muted");

        var (call, providerCall) = await harness.ReceiveCallAsync("5551234");
        await harness.SubmitAsync(new AnswerCallCommand(call) { Id = CommandId.New() });

        await harness.WaitForAsync(
            s => s.Calls.Any(c => c.Id == call && c.OwnsLocalAudio),
            "the call should take the microphone");

        await harness.WaitForProviderAsync(
            () => harness.Provider.MuteOf(providerCall) == MuteDirections.Outgoing,
            "the provider must be told, or the agent is heard while the phone says they are muted");
    }

    [Fact]
    public async Task Mute_follows_the_microphone_when_the_agent_switches_calls()
    {
        await using var harness = await CoordinatorHarness.StartAsync();

        var first = await harness.AnswerAnInboundCallAsync("1111");
        await harness.SubmitAsync(new SetMuteCommand(true) { Id = CommandId.New() });
        await harness.WaitForAsync(s => s.IsMuted, "the phone should report itself muted");

        var (second, secondProvider) = await harness.ReceiveCallAsync("2222");
        await harness.SubmitAsync(new AnswerCallCommand(second) { Id = CommandId.New() });

        await harness.WaitForAsync(
            s => s.Calls.Any(c => c.Id == second && c.OwnsLocalAudio),
            "the second call should take the microphone");

        await harness.WaitForProviderAsync(
            () => harness.Provider.MuteOf(secondProvider) == MuteDirections.Outgoing,
            "mute should follow the microphone to the second call");

        first.ShouldNotBe(second);
    }

    [Fact]
    public async Task Ignoring_a_third_call_leaves_it_alone_rather_than_refusing_it_quietly()
    {
        var options = new CoordinatorOptions
        {
            Lines = new TwoLinePolicy { ThirdCallPolicy = ThirdCallPolicy.IgnoreAndLetProviderTimeout },
        };

        await using var harness = await CoordinatorHarness.StartAsync(options);

        var first = await harness.AnswerAnInboundCallAsync("1111");
        var (second, _) = await harness.ReceiveCallAsync("2222");
        await harness.SubmitAsync(new AnswerCallCommand(second) { Id = CommandId.New() });
        await harness.WaitForAsync(
            s => s.Calls.Any(c => c.Id == second && c.State == CallState.Connected),
            "the second call should connect");

        var third = harness.Provider.InjectIncomingCall("3333");

        await harness.WaitForAsync(
            s => s.Calls.Any(c => c.RemoteParty.Number == "3333"),
            "the third call should be recorded");

        await harness.AdvanceAsync(TimeSpan.FromMilliseconds(1));

        // Ignoring means the network decides. Ending it here would be a rejection under another
        // name, and the caller would never be routed anywhere else.
        harness.Provider.StateOf(third).ShouldBe(CallState.IncomingRinging);
        harness.Snapshot.Calls.First(c => c.RemoteParty.Number == "3333").IsTerminal.ShouldBeFalse();

        // And the calls in progress are untouched.
        harness.Call(first).State.ShouldBe(CallState.Connected);
        harness.Call(second).State.ShouldBe(CallState.Connected);
    }
}
