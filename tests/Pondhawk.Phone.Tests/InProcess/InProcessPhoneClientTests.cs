// Copyright (c) Pond Hawk Technologies Inc. All rights reserved.

using Pondhawk.Phone.InProcess;
using Pondhawk.Phone.Providers;
using Pondhawk.Phone.Simulation;

namespace Pondhawk.Phone.InProcess.Tests;

/// <summary>The in-process client keeps the promises the phone-backed one makes to a user interface.</summary>
public sealed class InProcessPhoneClientTests : IAsyncDisposable
{
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(10);

    private readonly SimulationPhoneProvider _provider = new();

    public ValueTask DisposeAsync() => _provider.DisposeAsync();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Before_it_connects_it_has_nothing_to_show_and_refuses_commands_without_throwing()
    {
        await using var phone = new InProcessPhoneClient(_provider);

        phone.ConnectionState.ShouldBe(PhoneConnectionState.Disconnected);
        phone.CurrentSnapshot.ShouldBeNull();

        var result = await phone.MakeCallAsync(new DialRequest("2002", AccountId.Primary), Token);
        result.IsAccepted.ShouldBeFalse();
        result.Failure!.Reason.ShouldBe(PhoneFailureReason.NetworkUnavailable);
        result.Value.ShouldBe(default);
    }

    [Fact]
    public async Task Connecting_twice_starts_one_phone()
    {
        await using var phone = new InProcessPhoneClient(_provider);

        await Task.WhenAll(phone.ConnectAsync(Token), phone.ConnectAsync(Token));

        phone.ConnectionState.ShouldBe(PhoneConnectionState.Connected);
        phone.CurrentSnapshot.ShouldNotBeNull();
        _provider.History.Count(entry => entry.What == "Start").ShouldBe(1);
    }

    [Fact]
    public async Task The_snapshot_stays_current_when_nobody_reads_events()
    {
        await using var phone = new InProcessPhoneClient(_provider);
        await phone.ConnectAsync(Token);

        var rang = new TaskCompletionSource<PhoneSnapshot>(TaskCreationOptions.RunContinuationsAsynchronously);
        phone.SnapshotChanged += (_, snapshot) =>
        {
            if (snapshot.Calls.Count == 1)
            {
                rang.TrySetResult(snapshot);
            }
        };

        _provider.InjectIncomingCall("5551234");

        (await rang.Task.WaitAsync(Patience, Token)).Calls.Single().RemoteParty.Number.ShouldBe("5551234");
        phone.CurrentSnapshot!.Calls.Count.ShouldBe(1);
    }

    [Fact]
    public async Task A_reader_opened_before_connecting_gets_a_snapshot_and_then_every_event_once()
    {
        await using var phone = new InProcessPhoneClient(_provider);

        // The first read opens the reader, so it is certainly there before anything happens.
        await using var reader = phone.ReadEventsAsync(Token).GetAsyncEnumerator(Token);
        var next = reader.MoveNextAsync().AsTask();

        await phone.ConnectAsync(Token);
        _provider.InjectIncomingCall("5551234");

        var events = new List<PhoneEvent>();

        do
        {
            (await next.WaitAsync(Patience, Token)).ShouldBeTrue();
            events.Add(reader.Current);
            next = reader.MoveNextAsync().AsTask();
        }
        while (events[^1] is not CallAddedEvent);

        await phone.DisconnectAsync(Token);
        await Should.ThrowAsync<OperationCanceledException>(async () =>
        {
            while (await next.WaitAsync(Patience, Token))
            {
                next = reader.MoveNextAsync().AsTask();
            }
        });

        events[0].ShouldBeOfType<PhoneResynchronizedEvent>().Reason.ShouldBe(ResynchronizationReason.InitialConnection);
        var sequences = events.Select(e => e.Sequence.Value).ToArray();
        sequences.ShouldBe(sequences.Distinct().Order().ToArray());
    }

    [Fact]
    public async Task A_reader_that_falls_behind_is_given_a_snapshot_instead_of_a_gap()
    {
        await using var phone = new InProcessPhoneClient(
            _provider, new InProcessPhoneClientOptions { EventReaderQueueCapacity = 2 });
        await phone.ConnectAsync(Token);

        await using var reader = phone.ReadEventsAsync(Token).GetAsyncEnumerator(Token);
        (await reader.MoveNextAsync()).ShouldBeTrue();

        // Far more than fits, while the reader is not reading.
        for (var i = 0; i < 10; i++)
        {
            await phone.SetMutedAsync(i % 2 == 0, Token);
        }

        await phone.SetDoNotDisturbAsync(true, Token);

        // Nothing else happens, so catching up cannot wait for another event.
        while (reader.Current is not PhoneResynchronizedEvent { Reason: ResynchronizationReason.ReaderFellBehind })
        {
            (await reader.MoveNextAsync().AsTask().WaitAsync(Patience, Token)).ShouldBeTrue();
        }

        ((PhoneResynchronizedEvent)reader.Current).Snapshot.DoNotDisturb.ShouldBeTrue();
    }

    [Fact]
    public async Task Disconnecting_ends_readers_and_later_commands_are_refused()
    {
        var phone = new InProcessPhoneClient(_provider);
        await phone.ConnectAsync(Token);

        await using var reader = phone.ReadEventsAsync(Token).GetAsyncEnumerator(Token);
        (await reader.MoveNextAsync()).ShouldBeTrue();
        var waiting = reader.MoveNextAsync().AsTask();

        await phone.DisconnectAsync(Token);

        await Should.ThrowAsync<OperationCanceledException>(async () => await waiting.WaitAsync(Patience, Token));
        phone.ConnectionState.ShouldBe(PhoneConnectionState.Disconnected);
        (await phone.SetMutedAsync(true, Token)).IsAccepted.ShouldBeFalse();

        await phone.DisposeAsync();
        await Should.NotThrowAsync(async () => await phone.DisposeAsync());
    }

    [Fact]
    public async Task An_event_handler_that_throws_does_not_stop_the_phone()
    {
        await using var provider = new SimulationPhoneProvider();
        await using var phone = new InProcessPhoneClient(provider);
        phone.SnapshotChanged += (_, _) => throw new InvalidOperationException("The app's handler is broken.");
        await phone.ConnectAsync(TestContext.Current.CancellationToken);

        (await phone.SetDoNotDisturbAsync(true, TestContext.Current.CancellationToken)).IsAccepted.ShouldBeTrue();
        (await phone.SetDoNotDisturbAsync(false, TestContext.Current.CancellationToken)).IsAccepted.ShouldBeTrue();
        phone.CurrentSnapshot!.DoNotDisturb.ShouldBeFalse();
    }
}
