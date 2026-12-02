using System.Net;
using System.Security.Cryptography;
using CursorAssistant.Tests.TestSupport;
using CursorAssistant.Voice;

namespace CursorAssistant.Tests.Voice;

public sealed class SentenceChunkerTests
{
    [Fact]
    public void Emits_sentences_as_soon_as_they_complete()
    {
        var chunker = new SentenceChunker();

        Assert.Empty(chunker.Add("Hello the"));
        Assert.Equal(["Hello there."], chunker.Add("re. How are"));
        Assert.Equal(["How are you?"], chunker.Add(" you? I'm"));
        Assert.Equal("I'm", chunker.Flush());
        Assert.Null(chunker.Flush());
    }

    [Fact]
    public void Does_not_split_on_abbreviations_or_initials()
    {
        var chunker = new SentenceChunker();

        Assert.Equal(["Use e.g. the docs, i.e. the official ones."], chunker.Add("Use e.g. the docs, i.e. the official ones. "));
        Assert.Equal(["Ask Dr. Smith about J. Doe's notes."], chunker.Add("Ask Dr. Smith about J. Doe's notes. "));
    }

    [Fact]
    public void Splits_newlines_and_very_long_runs()
    {
        var chunker = new SentenceChunker();

        Assert.Equal(["First line"], chunker.Add("First line\nSecond"));
        IReadOnlyList<string> pieces = chunker.Add(" " + string.Join(", ", Enumerable.Repeat("word word word", 30)));
        Assert.NotEmpty(pieces);
        Assert.All(pieces, p => Assert.True(p.Length <= 230));
    }
}

public sealed class SpeechTextTests
{
    [Theory]
    [InlineData("**Bold** and `code`", "Bold and code")]
    [InlineData("See [the docs](https://example.com/x).", "See the docs.")]
    [InlineData("Visit https://example.com/path now", "Visit a link now")]
    [InlineData("- item one", "item one")]
    [InlineData("## Heading", "Heading")]
    public void Strips_markdown_for_speech(string input, string expected)
    {
        Assert.Equal(expected, SpeechText.ForSpeech(input));
    }

    [Theory]
    [InlineData("Stop.", true)]
    [InlineData("stop what you're doing", true)]
    [InlineData("Stop what you’re doing!", true)]
    [InlineData("Never mind", true)]
    [InlineData("CANCEL", true)]
    [InlineData("Stop the music in Spotify", false)]
    [InlineData("How do I stop a Python thread?", false)]
    [InlineData("", false)]
    public void Recognizes_local_stop_commands(string transcript, bool isStop)
    {
        Assert.Equal(isStop, VoiceCommands.IsStop(transcript));
    }

    [Theory]
    [InlineData(" [BLANK_AUDIO] ", "")]
    [InlineData("Hello (music) world", "Hello world")]
    [InlineData("  Open   the docs. ", "Open the docs.")]
    public void Removes_whisper_non_speech_markers(string raw, string expected)
    {
        Assert.Equal(expected, WhisperTranscriber.Clean(raw));
    }

    [Fact]
    public void Silence_and_very_short_clips_are_not_sent_for_transcription()
    {
        Assert.True(AudioRecorder.Analyze(new float[16000]).IsProbablySilence);
        Assert.True(AudioRecorder.Analyze([.. Enumerable.Repeat(0.3f, 2000)]).IsProbablySilence);
        float[] speechLike = [.. Enumerable.Range(0, 16000).Select(i => (float)(0.2 * Math.Sin(i / 10.0)))];
        Assert.False(AudioRecorder.Analyze(speechLike).IsProbablySilence);
    }
}

public sealed class SpeechModelDownloaderTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("ca-model-").FullName;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    [Fact]
    public async Task A_verified_download_is_installed()
    {
        byte[] payload = [.. Enumerable.Range(0, 5000).Select(i => (byte)i)];
        SpeechModelInfo model = Model(payload, Convert.ToHexStringLower(SHA256.HashData(payload)));
        string target = Path.Combine(_dir, "model.bin");

        await new SpeechModelDownloader(new HttpClient(new FakeHttpHandler().RespondBytes(payload))).DownloadAsync(model, target, null, CancellationToken.None);

        Assert.Equal(payload, await File.ReadAllBytesAsync(target));
        Assert.False(File.Exists(target + ".partial"));
    }

    [Fact]
    public async Task A_tampered_download_is_discarded()
    {
        byte[] payload = [.. Enumerable.Range(0, 5000).Select(i => (byte)i)];
        SpeechModelInfo model = Model(payload, new string('0', 64));
        string target = Path.Combine(_dir, "model.bin");

        await Assert.ThrowsAsync<InvalidDataException>(() =>
            new SpeechModelDownloader(new HttpClient(new FakeHttpHandler().RespondBytes(payload))).DownloadAsync(model, target, null, CancellationToken.None));

        Assert.False(File.Exists(target));
        Assert.False(File.Exists(target + ".partial"));
    }

    private static SpeechModelInfo Model(byte[] payload, string sha) =>
        new("test", "model.bin", new Uri("https://example.invalid/model.bin"), payload.Length, sha);
}
