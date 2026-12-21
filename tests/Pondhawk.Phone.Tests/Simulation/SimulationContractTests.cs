// Copyright (c) Pond Hawk Technologies Inc. All rights reserved.

using Pondhawk.Phone.ProviderContractTests;
using Pondhawk.Phone.Providers;
using Pondhawk.Phone.Simulation;

namespace Pondhawk.Phone.Simulation.Tests;

/// <summary>
/// The simulation provider against the contract every provider must satisfy.
/// </summary>
/// <remarks>
/// This is the contract suite's reference implementation. That is only
/// meaningful if it actually runs against it — a reference nobody checks is a claim, and the point
/// of the suite is that reSIProcate has something to be measured against when it arrives.
/// </remarks>
public sealed class SimulationContractTests : PhoneProviderContractTests
{
    /// <inheritdoc />
    protected override Task<ProviderHarness> CreateHarnessAsync() =>
        Task.FromResult<ProviderHarness>(new SimulationHarness());

    private sealed class SimulationHarness : ProviderHarness
    {
        private readonly SimulationPhoneProvider _provider = new();

        internal override IPhoneProvider Provider => _provider;

        internal override Task<ProviderCallId> DeliverInboundCallAsync(string from) =>
            Task.FromResult(_provider.InjectIncomingCall(from));

        internal override Task AnswerRemotelyAsync(ProviderCallId callId)
        {
            _provider.RemoteAnswer(callId);
            return Task.CompletedTask;
        }

        internal override Task HangUpRemotelyAsync(ProviderCallId callId)
        {
            _provider.RemoteHangUp(callId);
            return Task.CompletedTask;
        }
    }
}
