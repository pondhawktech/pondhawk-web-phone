// Copyright (c) Pond Hawk Technologies Inc. All rights reserved.

namespace Pondhawk.Phone.WebRtc;

/// <summary>How the browser reaches the PBX.</summary>
internal sealed record WebRtcPhoneOptions
{
    /// <summary>
    /// The PBX's secure WebSocket, such as <c>wss://pbx.example.com:8089/ws</c>, when every login uses the same
    /// one. <see cref="RegistrationRequest.Server"/>, when given, comes first.
    /// </summary>
    public Uri? Server { get; init; }

    /// <summary>How long to wait for the app to say whether this is still the newest sign-in.</summary>
    public TimeSpan CurrentCheckTimeout { get; init; } = TimeSpan.FromSeconds(5);

    /// <summary>
    /// How often to check that the PBX still replies. A VPN that drops does not close the
    /// connection, so without this the phone would look registered and receive no calls.
    /// </summary>
    public TimeSpan ConnectionCheckInterval { get; init; } = TimeSpan.FromMinutes(1);

    /// <summary>
    /// Where the app serves this package's JavaScript. Change it only when the app serves static
    /// assets from somewhere else.
    /// </summary>
    public string ModulePath { get; init; } = "./_content/Pondhawk.Phone/dist/phone.js";
}
