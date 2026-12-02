using System.Speech.AudioFormat;
using System.Speech.Synthesis;
using CursorAssistant.Voice;
using Xunit.Abstractions;

namespace CursorAssistant.Tests.Voice;

/// <summary>
/// End-to-end speech recognition on this machine: a Windows voice speaks a sentence into memory and
/// the installed Whisper model transcribes it. Runs only when the model has been downloaded.
/// </summary>
public sealed class WhisperIntegrationTests(ITestOutputHelper output)
{
    private static readonly string ModelPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CursorAssistant", "models", SpeechModels.Small.FileName);

    [Fact]
    public async Task Transcribes_synthesized_speech_with_the_installed_model()
    {
        if (!File.Exists(ModelPath))
        {
            output.WriteLine("Speech model not installed; nothing to test.");
            return;
        }

        float[] samples = Synthesize("Open the documentation for the requests library, please.");
        using var whisper = new WhisperTranscriber(ModelPath, "en");

        var warm = System.Diagnostics.Stopwatch.StartNew();
        await whisper.WarmUpAsync(CancellationToken.None);
        output.WriteLine($"Model load: {warm.ElapsedMilliseconds} ms on {whisper.Runtime}");

        Transcript first = await whisper.TranscribeAsync(samples, CancellationToken.None);
        Transcript second = await whisper.TranscribeAsync(samples, CancellationToken.None);
        output.WriteLine($"Audio: {samples.Length / 16000.0:0.0} s. First: {first.Elapsed.TotalMilliseconds:0} ms, second: {second.Elapsed.TotalMilliseconds:0} ms, runtime {second.Runtime}");
        output.WriteLine($"Transcript: {second.Text}");

        Assert.Contains("documentation", second.Text, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("request", second.Text, StringComparison.OrdinalIgnoreCase);
        Assert.True(first.Elapsed < TimeSpan.FromSeconds(3), "Warm-up should remove the slow first inference.");
    }

    private static float[] Synthesize(string text)
    {
        using var stream = new MemoryStream();
        using (var synthesizer = new SpeechSynthesizer())
        {
            synthesizer.SetOutputToAudioStream(stream, new SpeechAudioFormatInfo(16000, AudioBitsPerSample.Sixteen, AudioChannel.Mono));
            synthesizer.Speak(text);
        }

        byte[] pcm = stream.ToArray();
        float[] samples = new float[pcm.Length / 2];
        for (int i = 0; i < samples.Length; i++)
        {
            samples[i] = BitConverter.ToInt16(pcm, i * 2) / 32768f;
        }

        return samples;
    }
}
