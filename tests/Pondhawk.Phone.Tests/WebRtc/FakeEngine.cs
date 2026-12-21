// Copyright (c) Pond Hawk Technologies Inc. All rights reserved.

using Pondhawk.Phone.Providers;
using Pondhawk.Phone.WebRtc;

namespace Pondhawk.Phone.WebRtc.Tests;

/// <summary>
/// Reports what <c>phone.js</c> reports, in the same order, against a PBX that always agrees.
/// </summary>
internal sealed class FakeEngine : IWebRtcEngine
{
    private readonly Lock _gate = new();
    private readonly List<string> _operations = [];
    private Action<EngineEvent> _onEvent = _ => { };

    /// <summary>Operations that are accepted and then nothing happens.</summary>
    public HashSet<string> Silent { get; } = [];

    public Dictionary<string, EngineRefusal> Refusals { get; } = [];

    public EngineRegistration? Registered { get; private set; }

    public IReadOnlyList<string> Operations
    {
        get
        {
            lock (_gate)
            {
                return [.. _operations];
            }
        }
    }

    public void Report(EngineEvent e) => _onEvent(e);

    public void State(string callId, CallState state) =>
        Report(new EngineEvent { Type = "state", CallId = callId, State = state });

    public void Ended(string callId, string originator, string cause, int? status = null) =>
        Report(new EngineEvent { Type = "ended", CallId = callId, Originator = originator, Cause = cause, Status = status });

    public void Transfer(string callId, TransferProgress progress, int? status = null) =>
        Report(new EngineEvent { Type = "transfer", CallId = callId, Progress = progress, Status = status });

    public string Incoming(string number)
    {
        var id = Guid.NewGuid().ToString();
        Report(new EngineEvent { Type = "incoming", CallId = id, Number = number });
        return id;
    }

    public Task StartAsync(Action<EngineEvent> onEvent, CancellationToken cancellationToken)
    {
        _onEvent = onEvent;
        return Task.CompletedTask;
    }

    public Task<EngineRefusal?> RegisterAsync(EngineRegistration registration, CancellationToken cancellationToken)
    {
        Registered = registration;
        return InvokeAsync("register", cancellationToken);
    }

    public Task<EngineRefusal?> InvokeAsync(
        string operation,
        CancellationToken cancellationToken,
        params object?[] arguments)
    {
        cancellationToken.ThrowIfCancellationRequested();

        lock (_gate)
        {
            _operations.Add(string.Join(' ', [operation, .. arguments]));
        }

        if (Refusals.TryGetValue(operation, out var refusal))
        {
            return Task.FromResult<EngineRefusal?>(refusal);
        }

        if (!Silent.Contains(operation))
        {
            Respond(operation, arguments.FirstOrDefault() as string ?? string.Empty, arguments);
        }

        return Task.FromResult<EngineRefusal?>(null);
    }

    public Task<EngineDevices> GetDevicesAsync(CancellationToken cancellationToken) => Task.FromResult(new EngineDevices(
        [new("default", "", true), new("headset", "Headset", true), new("default", "", false)], "default", "default"));

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    private void Respond(string operation, string id, object?[] arguments)
    {
        switch (operation)
        {
            // phone.js connects, and the provider then asks for the registration.
            case "register":
                Report(new EngineEvent { Type = "connected" });
                break;

            case "refresh":
                Report(new EngineEvent { Type = "registered" });
                break;

            case "reconnect":
                Report(new EngineEvent { Type = "disconnected", Status = 1006 });
                break;

            case "call":
                State(id, CallState.OutgoingRinging);
                break;

            case "answer":
                State(id, CallState.Connecting);
                State(id, CallState.Connected);
                break;

            case "reject":
                Ended(id, "local", "Rejected");
                break;

            case "hangUp":
                Ended(id, "local", "Terminated");
                break;

            case "hold":
                Report(new EngineEvent { Type = "local-hold", CallId = id, Held = (bool)arguments[1]! });
                break;

            case "blindTransfer" or "attendedTransfer":
                Transfer(id, TransferProgress.Accepted);
                Transfer(id, TransferProgress.Succeeded);
                break;

            default:
                break;
        }
    }
}
