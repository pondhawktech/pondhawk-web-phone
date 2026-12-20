// Copyright (c) Pond Hawk Technologies Inc. All rights reserved.

namespace Pondhawk.Phone.WebRtc;

/// <summary>The browser half of the provider. A seam, so the rest can be tested without a browser.</summary>
internal interface IWebRtcEngine : IAsyncDisposable
{
    /// <summary>Loads the engine. Events go to <paramref name="onEvent"/>, in order.</summary>
    Task StartAsync(Action<EngineEvent> onEvent, CancellationToken cancellationToken);

    Task<EngineRefusal?> RegisterAsync(EngineRegistration registration, CancellationToken cancellationToken);

    /// <summary>Runs one of the operations in <c>phone.js</c>.</summary>
    /// <returns><see langword="null"/> when accepted, or why not.</returns>
    Task<EngineRefusal?> InvokeAsync(string operation, CancellationToken cancellationToken, params object?[] arguments);

    Task<EngineDevices> GetDevicesAsync(CancellationToken cancellationToken);

    /// <summary>Ends every call and unregisters.</summary>
    Task StopAsync(CancellationToken cancellationToken);
}
