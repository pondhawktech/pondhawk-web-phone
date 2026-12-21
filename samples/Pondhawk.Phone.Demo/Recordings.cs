// Copyright (c) Pond Hawk Technologies Inc. All rights reserved.

using System.Net;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.JSInterop;

namespace Pondhawk.Phone.Demo;

/// <summary>
/// What an app does with recordings: it keeps the id of each one with its own record, here a customer,
/// and finds the file by that id later. An app keeps the ids in its database. The demo uses the browser's storage.
/// </summary>
internal sealed class Recordings(IPhoneClient phone, IJSRuntime javaScript, HttpClient http, bool simulated)
{
    private const string Key = "phone-demo-recordings";

    private List<SavedRecording> _all = [];

    public event Action? Changed;

    /// <summary>Starts to keep recordings. Not in a page, because a call goes on while the pages change.</summary>
    public async Task StartAsync()
    {
        if (await javaScript.InvokeAsync<string?>("localStorage.getItem", Key) is { } saved)
        {
            _all = JsonSerializer.Deserialize(saved, RecordingsJson.Default.ListSavedRecording) ?? [];
        }

        phone.SnapshotChanged += (_, snapshot) => Keep(snapshot);
    }

    public IReadOnlyList<SavedRecording> Of(string number) =>
        [.. _all.Where(r => r.Customer == Contacts.Key(number)).OrderByDescending(r => r.EndedAt)];

    /// <summary>The address of the sound, or null while the PBX has not uploaded it yet.</summary>
    public async Task<string?> FindAsync(SavedRecording recording)
    {
        if (simulated)
        {
            return DateTimeOffset.UtcNow - recording.EndedAt > TimeSpan.FromSeconds(2) ? Tone() : null;
        }

        // The file is under the UTC day on which recording started, which only differs if the call went past midnight.
        foreach (var day in new[] { recording.ConnectedAt, recording.EndedAt }.Select(t => t.UtcDateTime.Date).Distinct())
        {
            var file = $"recordings/{day:yyyy'/'MM'/'dd}/{recording.Id}";
            // S3 shows a file only once it is complete, and the PBX uploads it after recording ends.
            using var found = await http.SendAsync(new HttpRequestMessage(HttpMethod.Head, new Uri($"{file}.wav", UriKind.Relative)));

            if (found.StatusCode == HttpStatusCode.OK)
            {
                return $"{file}.wav";
            }

            if (found.StatusCode != HttpStatusCode.NoContent)
            {
                throw new HttpRequestException(await found.Content.ReadAsStringAsync());
            }
        }

        return null;
    }

    /// <summary>When the call ends, because a transfer can give it another id before that.</summary>
    private void Keep(PhoneSnapshot snapshot)
    {
        var added = false;

        foreach (var call in snapshot.Calls)
        {
            if (call is { IsTerminal: true, ConnectedAt: { } connected, EndedAt: { } ended, Recording: { Exists: true, Id: { } id } }
                && _all.TrueForAll(r => r.Id != id))
            {
                _all.Add(new SavedRecording(Contacts.Key(call.RemoteParty.Number), id, connected, ended));
                added = true;
            }
        }

        if (added)
        {
            _ = javaScript.InvokeVoidAsync(
                "localStorage.setItem", Key, JsonSerializer.Serialize(_all, RecordingsJson.Default.ListSavedRecording)).AsTask();
            Changed?.Invoke();
        }
    }

    /// <summary>One second of sound, in the PBX's format.</summary>
    private static string Tone()
    {
        const int rate = 8000;
        using var memory = new MemoryStream();
        using var wave = new BinaryWriter(memory);
        wave.Write("RIFF"u8);
        wave.Write(36 + (rate * 2));
        wave.Write("WAVEfmt "u8);
        wave.Write(16);
        wave.Write((short)1);
        wave.Write((short)1);
        wave.Write(rate);
        wave.Write(rate * 2);
        wave.Write((short)2);
        wave.Write((short)16);
        wave.Write("data"u8);
        wave.Write(rate * 2);

        for (var i = 0; i < rate; i++)
        {
            wave.Write((short)(6000 * Math.Sin(2 * Math.PI * 440 * i / rate)));
        }

        return $"data:audio/wav;base64,{Convert.ToBase64String(memory.ToArray())}";
    }
}

internal sealed record SavedRecording(string Customer, string Id, DateTimeOffset ConnectedAt, DateTimeOffset EndedAt);

[JsonSerializable(typeof(List<SavedRecording>))]
internal sealed partial class RecordingsJson : JsonSerializerContext;
