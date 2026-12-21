// Copyright (c) Pond Hawk Technologies Inc. All rights reserved.

using System.Runtime.CompilerServices;
using Pondhawk.Phone.Providers;

namespace Pondhawk.Phone.Simulation;

/// <summary>
/// The simulated meter.
/// </summary>
/// <remarks>
/// Deterministic like everything else here: the levels are a function of how many samples have been
/// taken, not of a clock or a random source, so the same scenario produces the same meter twice.
/// </remarks>
internal sealed partial class SimulationPhoneProvider : IAudioLevelProvider
{
    private long _levelSample;
    private AudioLevels? _forcedLevels;

    /// <summary>Pins the reported levels, for a test that needs a known value.</summary>
    /// <param name="levels">What to report, or <see langword="null"/> to resume the generated pattern.</param>
    public void ForceAudioLevels(AudioLevels? levels)
    {
        lock (_gate)
        {
            _forcedLevels = levels;
        }
    }

    /// <inheritdoc />
    public async IAsyncEnumerable<AudioLevels> ReadAudioLevelsAsync(
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            yield return NextLevels();

            try
            {
                await Task.Delay(_options.AudioLevelInterval, _time, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                yield break;
            }
        }
    }

    private AudioLevels NextLevels()
    {
        lock (_gate)
        {
            if (_forcedLevels is { } forced)
            {
                return forced;
            }

            var step = _levelSample++;

            // A slow triangle rather than anything clever. It has to move so a meter visibly does,
            // and it has to repeat so a test can predict it.
            var wave = Math.Abs((step % 20) - 10) / 10.0;

            // Deliberately not gated on mute. A meter that reads zero because the agent is muted
            // cannot answer "is my microphone working", and reading through the mute is what lets a
            // app say "you are muted, and we can hear you talking" (D-5).
            var input = 0.15 + (wave * 0.7);

            // The far end is only audible when there is a connected call to carry it.
            var connected = _calls.Values.Any(call => call.State == CallState.Connected);
            var output = connected ? 0.1 + (wave * 0.5) : 0;

            return AudioLevels.Clamped(input, output);
        }
    }
}
