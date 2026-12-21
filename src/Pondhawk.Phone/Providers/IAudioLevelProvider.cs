// Copyright (c) Pond Hawk Technologies Inc. All rights reserved.

namespace Pondhawk.Phone.Providers;

/// <summary>
/// Reports how loud the microphone and speaker are, for a meter.
/// </summary>
/// <remarks>
/// <para>
/// Separate from <see cref="IPhoneProvider"/> and from <see cref="IAudioDeviceProvider"/>, because a
/// stack can perfectly well place calls without being able to measure them. A provider implements
/// this only if it advertises <c>PhoneFeatures.AudioLevels</c>, and an app hides its meter rather
/// than showing a dead one when it does not.
/// </para>
/// <para>
/// Levels are not state. They carry no sequence, are never journaled, and never reach the
/// coordinator's loop — twenty samples a second through the mailbox that decides calls would be a
/// poor trade for a bar graph (D-5). A sample the consumer misses is a frame a meter did not
/// draw, which is why this stream needs no gap detection and offers none.
/// </para>
/// <para>
/// The provider chooses its own rate. Something near twenty a second is what a meter wants; faster
/// is wasted on human eyes and slower looks broken.
/// </para>
/// </remarks>
internal interface IAudioLevelProvider
{
    /// <summary>Streams levels until the caller stops listening.</summary>
    /// <param name="cancellationToken">Ends the stream.</param>
    /// <returns>The levels, newest last.</returns>
    /// <remarks>
    /// <para>
    /// The microphone level is measured <em>before</em> mute is applied. A meter that reads zero
    /// because the agent is muted cannot answer "is my microphone working", which is the question
    /// it exists to answer; reading through the mute also lets an app say "you are muted, and we
    /// can hear you talking", which is the behaviour users now expect of a softphone.
    /// </para>
    /// <para>
    /// Callable before any call exists. Checking a microphone is something an agent does at the
    /// start of a shift, not during a conversation.
    /// </para>
    /// </remarks>
    IAsyncEnumerable<AudioLevels> ReadAudioLevelsAsync(CancellationToken cancellationToken);
}
