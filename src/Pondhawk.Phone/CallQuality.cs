// Copyright (c) Pond Hawk Technologies Inc. All rights reserved.

namespace Pondhawk.Phone;

/// <summary>How well a call's audio travelled, measured by the browser over the whole call.</summary>
/// <param name="PacketLossPercent">The share of the other party's audio packets that never arrived, 0 to 100.</param>
/// <param name="JitterMilliseconds">How unevenly the other party's audio arrived, when last measured.</param>
/// <param name="RoundTripMilliseconds">The average time to the PBX and back.</param>
/// <remarks>
/// Measured every two seconds while the call is connected, so the last two seconds are not in it. Loss above
/// about 3 %, jitter above about 30 ms or a round trip above about 300 ms is heard.
/// </remarks>
public sealed record CallQuality(double PacketLossPercent, double JitterMilliseconds, double RoundTripMilliseconds);
