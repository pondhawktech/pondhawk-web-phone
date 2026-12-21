// Copyright (c) Pond Hawk Technologies Inc. All rights reserved.

using System.Text.Json.Serialization;

namespace Pondhawk.Phone.WebRtc;

/// <summary>Something <c>phone.js</c> reports. Which members are set depends on <see cref="Type"/>.</summary>
internal sealed record EngineEvent
{
    public required string Type { get; init; }

    public string? CallId { get; init; }

    public string? Number { get; init; }

    public string? Name { get; init; }

    public CallState? State { get; init; }

    public bool Held { get; init; }

    /// <summary>The id the PBX gave a recording of this call.</summary>
    public string? RecordingId { get; init; }

    /// <summary>What the PBX says about recording: <c>ready</c>, <c>on</c>, <c>paused</c> or <c>unavailable</c>.</summary>
    public string? Recording { get; init; }

    public Providers.TransferProgress? Progress { get; init; }

    /// <summary>Who ended a call: <c>local</c>, <c>remote</c> or <c>system</c>.</summary>
    public string? Originator { get; init; }

    /// <summary>JsSIP's name for why something failed.</summary>
    public string? Cause { get; init; }

    /// <summary>The far end's status code, when it sent one.</summary>
    public int? Status { get; init; }

    /// <summary>Set when <c>phone.js</c> itself knows what went wrong.</summary>
    public PhoneFailureReason? Reason { get; init; }

    public string? Message { get; init; }

    public string? Input { get; init; }

    public string? Output { get; init; }

    public IReadOnlyList<EngineDevice>? Devices { get; init; }

    /// <summary>How well an ended call's audio travelled, when it was connected.</summary>
    public CallQuality? Quality { get; init; }
}

/// <summary>One microphone or speaker.</summary>
internal sealed record EngineDevice(string Id, string Name, bool Input);

/// <summary>Every device, and the chosen ones.</summary>
internal sealed record EngineDevices(IReadOnlyList<EngineDevice> Devices, string Input, string Output);

/// <summary>Why <c>phone.js</c> did not accept an operation.</summary>
internal sealed record EngineRefusal(PhoneFailureReason Reason, string Message);

/// <summary>What <c>phone.js</c> needs to register.</summary>
internal sealed record EngineRegistration(
    string Server,
    string Domain,
    string User,
    string Password,
    string? AuthorizationUser,
    string? DisplayName,
    string? UserAgent,
    int Expires,
    int Retry)
{
    /// <summary>Without the secret, which must never reach a log.</summary>
    public override string ToString() => $"EngineRegistration {{ Server = {Server}, User = {User}, Domain = {Domain}, Password = *** }}";
}

/// <summary>Generated, because reflection does not survive trimming in a published browser app.</summary>
[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    UseStringEnumConverter = true)]
[JsonSerializable(typeof(EngineEvent))]
[JsonSerializable(typeof(EngineDevices))]
[JsonSerializable(typeof(EngineRefusal))]
[JsonSerializable(typeof(EngineRegistration))]
internal sealed partial class EngineJson : JsonSerializerContext;
