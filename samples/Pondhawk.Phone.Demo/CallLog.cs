// Copyright (c) Pond Hawk Technologies Inc. All rights reserved.

namespace Pondhawk.Phone.Demo;

/// <summary>
/// The app's call history, built from the phone's events. A real app would send them to its server, which keeps
/// them with the customer or the ticket. This one keeps them in the page.
/// </summary>
/// <remarks>
/// The phone calls <see cref="OnEventAsync"/> one event at a time, and never waits for it. It is not called on a
/// component's renderer: the page that shows the history redraws with InvokeAsync.
/// </remarks>
internal sealed class CallLog : IPhoneListener
{
    private const int Kept = 50;

    private readonly List<PhoneActivity> _events = [];
    private readonly List<CallEnded> _calls = [];

    /// <summary>Raised after each event.</summary>
    public event Action? Changed;

    /// <summary>The newest events, newest first.</summary>
    public IReadOnlyList<PhoneActivity> Events => _events;

    /// <summary>The calls that ended, newest first.</summary>
    public IReadOnlyList<CallEnded> Calls => _calls;

    public Task OnEventAsync(PhoneActivity activity, CancellationToken cancellationToken)
    {
        // Sounds and devices change often, and say nothing about calls.
        if (activity is AudioDevicesChanged)
        {
            return Task.CompletedTask;
        }

        _events.Insert(0, activity);
        if (_events.Count > Kept)
        {
            _events.RemoveAt(Kept);
        }

        if (activity is CallEnded ended)
        {
            _calls.Insert(0, ended);
        }

        Changed?.Invoke();
        return Task.CompletedTask;
    }
}
