// Copyright (c) Pond Hawk Technologies Inc. All rights reserved.

using Pondhawk.Phone.ProviderContractTests;
using Pondhawk.Phone.Providers;
using Pondhawk.Phone.WebRtc;

namespace Pondhawk.Phone.WebRtc.Tests;

/// <summary>
/// The WebRTC provider against the contract every provider must satisfy, with the browser replaced.
/// </summary>
/// <remarks>The browser half is checked against a real PBX by <c>samples/Pondhawk.Phone.PbxCheck</c>.</remarks>
public sealed class WebRtcContractTests : PhoneProviderContractTests
{
    /// <inheritdoc />
    protected override Task<ProviderHarness> CreateHarnessAsync() =>
        Task.FromResult<ProviderHarness>(new WebRtcHarness());

    private sealed class WebRtcHarness : ProviderHarness
    {
        private readonly FakeEngine _engine = new();

        public WebRtcHarness() => Provider = new WebRtcPhoneProvider(
            _engine, new WebRtcPhoneOptions { Server = new Uri("wss://pbx.example.test/ws") });

        internal override IPhoneProvider Provider { get; }

        internal override Task<ProviderCallId> DeliverInboundCallAsync(string from) =>
            Task.FromResult(new ProviderCallId(_engine.Incoming(from)));

        internal override Task AnswerRemotelyAsync(ProviderCallId callId)
        {
            _engine.State(callId.Value, CallState.Connecting);
            _engine.State(callId.Value, CallState.Connected);
            return Task.CompletedTask;
        }

        internal override Task HangUpRemotelyAsync(ProviderCallId callId)
        {
            _engine.Ended(callId.Value, "remote", "Terminated");
            return Task.CompletedTask;
        }
    }
}
