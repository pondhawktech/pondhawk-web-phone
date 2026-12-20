// Copyright (c) Pond Hawk Technologies Inc. All rights reserved.

using System.Text.Json;
using Microsoft.JSInterop;

namespace Pondhawk.Phone.WebRtc;

/// <summary><c>phone.js</c>, in the browser that shows the app.</summary>
internal sealed class JavaScriptEngine(IJSRuntime javaScript, string modulePath) : IWebRtcEngine
{
    private DotNetObjectReference<Receiver>? _receiver;
    private IJSObjectReference? _module;
    private IJSObjectReference? _phone;

    public async Task StartAsync(Action<EngineEvent> onEvent, CancellationToken cancellationToken)
    {
        _receiver = DotNetObjectReference.Create(new Receiver(onEvent));
        _module = await javaScript
            .InvokeAsync<IJSObjectReference>("import", cancellationToken, modulePath).ConfigureAwait(false);
        _phone = await _module
            .InvokeAsync<IJSObjectReference>("createPhone", cancellationToken, _receiver).ConfigureAwait(false);
    }

    public Task<EngineRefusal?> RegisterAsync(EngineRegistration registration, CancellationToken cancellationToken) =>
        CallAsync("register", cancellationToken, JsonSerializer.Serialize(registration, EngineJson.Default.EngineRegistration));

    public Task<EngineRefusal?> InvokeAsync(
        string operation,
        CancellationToken cancellationToken,
        params object?[] arguments) =>
        CallAsync("invoke", cancellationToken, [operation, .. arguments]);

    public async Task<EngineDevices> GetDevicesAsync(CancellationToken cancellationToken)
    {
        var json = await Phone.InvokeAsync<string>("devices", cancellationToken).ConfigureAwait(false);
        return JsonSerializer.Deserialize(json, EngineJson.Default.EngineDevices)!;
    }

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        if (_phone is not null)
        {
            await _phone.InvokeVoidAsync("stop", cancellationToken).ConfigureAwait(false);
        }
    }

    public async ValueTask DisposeAsync()
    {
        try
        {
            if (_phone is not null)
            {
                await _phone.DisposeAsync().ConfigureAwait(false);
            }

            if (_module is not null)
            {
                await _module.DisposeAsync().ConfigureAwait(false);
            }
        }
        catch (JSDisconnectedException)
        {
            // The page has gone, and took these with it.
        }

        _receiver?.Dispose();
    }

    private IJSObjectReference Phone =>
        _phone ?? throw new InvalidOperationException("The phone has not been started.");

    private async Task<EngineRefusal?> CallAsync(
        string function,
        CancellationToken cancellationToken,
        params object?[] arguments)
    {
        var json = await Phone.InvokeAsync<string?>(function, cancellationToken, arguments).ConfigureAwait(false);
        return json is null ? null : JsonSerializer.Deserialize(json, EngineJson.Default.EngineRefusal);
    }

    /// <summary>What <c>phone.js</c> calls. Interop requires the method, not the class, to be public.</summary>
    internal sealed class Receiver(Action<EngineEvent> onEvent)
    {
        [JSInvokable]
        public void Receive(string json) =>
            onEvent(JsonSerializer.Deserialize(json, EngineJson.Default.EngineEvent)!);
    }
}
