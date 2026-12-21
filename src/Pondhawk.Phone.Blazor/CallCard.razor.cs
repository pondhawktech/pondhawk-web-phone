// Copyright (c) Pond Hawk Technologies Inc. All rights reserved.

using Microsoft.AspNetCore.Components;

namespace Pondhawk.Phone.Blazor;

/// <summary>One call, with everything that can be done to it now.</summary>
public partial class CallCard
{
    private Task _sending = Task.CompletedTask;
    private string? _open;
    private string _sent = string.Empty;
    private string _destination = string.Empty;

    /// <summary>The call.</summary>
    [Parameter, EditorRequired]
    public required PhoneCallSnapshot Call { get; set; }

    /// <summary>Whether the microphone is muted.</summary>
    [Parameter]
    public bool IsMuted { get; set; }

    /// <summary>Whether this call is one of the two in an attended transfer.</summary>
    [Parameter]
    public bool InAttendedTransfer { get; set; }

    /// <summary>Whether another call is live, so answering this one holds it.</summary>
    [Parameter]
    public bool OtherCallIsActive { get; set; }

    /// <summary>Whether there is a line free to consult somebody on.</summary>
    [Parameter]
    public bool HasFreeLine { get; set; }

    /// <summary>The keys that work the phone, which its buttons name.</summary>
    [Parameter]
    public PhoneShortcuts? Shortcuts { get; set; }

    private bool IsRinging => Call.State == CallState.IncomingRinging;

    private bool IsHeld => Call.HoldState.HasFlag(HoldState.LocalHeld);

    private bool IsBusy => Call.PendingOperation != CallOperation.None;

    private string Destination => PhoneNumber.ToDial(_destination);

    private Task<bool> Run(Func<IPhoneClient, Task<CommandResult>> command) => Ui.RunAsync(() => command(Phone));

    private void Toggle(string section) => _open = _open == section ? null : section;

    /// <summary>Sends a key after the ones before it, so fast typing arrives as typed.</summary>
    private Task SendKey(char key)
    {
        return _sending = SendAfterAsync(_sending);

        async Task SendAfterAsync(Task earlier)
        {
            await earlier;

            if (Keypad.ToDigit(key) is { } digit && await Run(phone => phone.SendDtmfAsync(Call.Id, digit)))
            {
                _sent += key;
            }
        }
    }

    private async Task TransferNow()
    {
        if (Destination.Length > 0 && await Run(phone => phone.BlindTransferAsync(Call.Id, Destination)))
        {
            CloseTransfer();
        }
    }

    private bool IsConnected => Call.State == CallState.Connected;

    private Task EnterAsync() => Destination.Length > 0 && HasFreeLine ? AskFirst() : Task.CompletedTask;

    private async Task AskFirst()
    {
        if (await Run(async phone => await phone.BeginAttendedTransferAsync(Call.Id, Destination)))
        {
            CloseTransfer();
        }
    }

    private void CloseTransfer() => (_open, _destination) = (null, string.Empty);

    private static string? Keys(string? keys) => keys is null ? null : $"Key: {keys}";
}
