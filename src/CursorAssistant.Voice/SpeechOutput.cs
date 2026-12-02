using System.Speech.Synthesis;

namespace CursorAssistant.Voice;

/// <summary>
/// Windows text-to-speech. Sentences are queued as they arrive so speech starts before the reply is
/// finished, and <see cref="Stop"/> silences everything immediately (barge-in).
/// </summary>
public sealed class SpeechOutput : IDisposable
{
    private readonly SpeechSynthesizer _synthesizer = new();
    private int _queued;

    public SpeechOutput()
    {
        _synthesizer.SetOutputToDefaultAudioDevice();
        _synthesizer.SpeakStarted += (_, _) => SpeakingChanged?.Invoke(this, true);
        _synthesizer.SpeakCompleted += (_, _) =>
        {
            if (Interlocked.Decrement(ref _queued) <= 0)
            {
                Interlocked.Exchange(ref _queued, 0);
                SpeakingChanged?.Invoke(this, false);
            }
        };
    }

    public event EventHandler<bool>? SpeakingChanged;

    public bool IsSpeaking => Volatile.Read(ref _queued) > 0;

    public static IReadOnlyList<string> InstalledVoices()
    {
        using var probe = new SpeechSynthesizer();
        return [.. probe.GetInstalledVoices().Where(v => v.Enabled).Select(v => v.VoiceInfo.Name ?? string.Empty).Where(n => n.Length > 0)];
    }

    public void Configure(string voiceName, int rate)
    {
        if (!string.IsNullOrWhiteSpace(voiceName))
        {
            try
            {
                _synthesizer.SelectVoice(voiceName);
            }
            catch (ArgumentException)
            {
                // The voice was uninstalled; keep the current one.
            }
        }

        _synthesizer.Rate = Math.Clamp(rate, -10, 10);
    }

    public void Enqueue(string sentence)
    {
        string text = SpeechText.ForSpeech(sentence);
        if (text.Length == 0)
        {
            return;
        }

        Interlocked.Increment(ref _queued);
        _synthesizer.SpeakAsync(text);
    }

    public void Stop()
    {
        if (Volatile.Read(ref _queued) > 0)
        {
            _synthesizer.SpeakAsyncCancelAll();
        }
    }

    public void Dispose()
    {
        _synthesizer.SpeakAsyncCancelAll();
        _synthesizer.Dispose();
    }
}
