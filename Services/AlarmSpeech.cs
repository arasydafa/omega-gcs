using System.IO;
using System.Media;
using Windows.Media.SpeechSynthesis;

namespace Omega_Ground_Control_Station.Services;

/// <summary>Says an alarm aloud with the voice installed in Windows.</summary>
public static class AlarmSpeech
{
    private static SoundPlayer? _player;
    private static int _playingRank;
    private static DateTime _playingUntil;

    /// <summary>False when nothing could be said, so the caller can fall back to a tone.</summary>
    /// <param name="rank">Higher is more urgent; speech of a higher rank is never cut off.</param>
    /// <param name="muted">Asked again once the words are ready.</param>
    public static async Task<bool> TrySpeakAsync(string text, int rank, Func<bool> muted)
    {
        try
        {
            using var synthesizer = new SpeechSynthesizer();
            using SpeechSynthesisStream speech = await synthesizer.SynthesizeTextToStreamAsync(text);
            var audio = new MemoryStream();
            await speech.AsStreamForRead().CopyToAsync(audio);
            audio.Position = 0;

            // Muted while the words were being made, or something worse is being said.
            if (muted() || (DateTime.UtcNow < _playingUntil && rank < _playingRank))
                return true;

            _playingRank = rank;
            // Byte rate sits at offset 28 of the WAV header.
            int bytesPerSecond = Math.Max(1, BitConverter.ToInt32(audio.GetBuffer(), 28));
            _playingUntil = DateTime.UtcNow.AddSeconds((double)audio.Length / bytesPerSecond);

            _player?.Stop();
            _player = new SoundPlayer(audio);
            _player.Play();
            return true;
        }
        catch (Exception)
        {
            // No voice or no audio device; the alarm stays visible on screen.
            return false;
        }
    }

    public static void Stop()
    {
        _player?.Stop();
        _playingUntil = default;
    }
}
