// Copyright (c) Pond Hawk Technologies Inc. All rights reserved.

using Pondhawk.Phone.Core;
using Pondhawk.Phone.Providers;

namespace Pondhawk.Phone.InProcess;

/// <summary>How an in-process phone behaves.</summary>
internal sealed record InProcessPhoneClientOptions
{
    /// <summary>Line, deadline and do-not-disturb policy.</summary>
    public CoordinatorOptions Coordinator { get; init; } = new();

    /// <summary>How to start the provider.</summary>
    public ProviderStartOptions Provider { get; init; } = new();

    /// <summary>
    /// How many events one reader may fall behind by before it is given a fresh snapshot instead.
    /// </summary>
    public int EventReaderQueueCapacity { get; init; } = 512;

    /// <summary>
    /// Where <see cref="IPhoneClient.SnapshotChanged"/> and
    /// <see cref="IPhoneClient.ConnectionStateChanged"/> are raised. When absent, they are raised on
    /// the phone's own loop, so a handler must return quickly.
    /// </summary>
    public SynchronizationContext? NotificationContext { get; init; }
}
