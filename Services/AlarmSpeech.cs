using System.IO;
using System.Media;
using Windows.Media.SpeechSynthesis;

namespace Omega_Ground_Control_Station.Services;

/// <summary>Says an alarm aloud with the voice installed in Windows.</summary>
public static class AlarmSpeech
{
    private static SoundPlayer? _player;

    /// <summary>False when nothing could be said, so the caller can fall back to a tone.</summary>
    public static async Task<bool> TrySpeakAsync(string text)
    {
        try
        {
            using var synthesizer = new SpeechSynthesizer();
            using SpeechSynthesisStream speech = await synthesizer.SynthesizeTextToStreamAsync(text);
            var audio = new MemoryStream();
            await speech.AsStreamForRead().CopyToAsync(audio);
            audio.Position = 0;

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

    public static void Stop() => _player?.Stop();
}
