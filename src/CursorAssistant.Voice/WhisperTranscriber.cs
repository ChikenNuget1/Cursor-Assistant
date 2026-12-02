using System.Diagnostics;
using System.Text;
using Whisper.net;
using Whisper.net.LibraryLoader;

namespace CursorAssistant.Voice;

public sealed record Transcript(string Text, TimeSpan Elapsed, string Runtime);

/// <summary>
/// Local speech-to-text with whisper.cpp. Vulkan (GPU, including AMD) is tried first, then CPU.
/// Audio never leaves the machine.
/// </summary>
public sealed class WhisperTranscriber : IDisposable
{
    private static readonly object RuntimeGate = new();
    private static bool s_runtimeConfigured;

    private readonly string _modelPath;
    private readonly SemaphoreSlim _lock = new(1, 1);
    private WhisperFactory? _factory;
    private WhisperProcessor? _processor;
    private string _language;

    public WhisperTranscriber(string modelPath, string language = "auto")
    {
        _modelPath = modelPath;
        _language = language;
    }

    public bool IsModelInstalled => File.Exists(_modelPath);

    /// <summary>Which native runtime loaded (Vulkan or Cpu), once the model has been loaded.</summary>
    public string Runtime { get; private set; } = "not loaded";

    /// <summary>
    /// Loads the model and runs one silent inference so the GPU compiles its kernels now, not on the
    /// user's first request (that first run takes several seconds).
    /// </summary>
    public async Task WarmUpAsync(CancellationToken cancellationToken)
    {
        await _lock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            WhisperProcessor processor = EnsureLoaded();
            float[] silence = new float[Recording.SampleRate];
            await foreach (SegmentData _ in processor.ProcessAsync(silence, cancellationToken).ConfigureAwait(false))
            {
            }
        }
        finally
        {
            _lock.Release();
        }
    }

    public void SetLanguage(string language)
    {
        _lock.Wait();
        try
        {
            if (_language != language)
            {
                _language = language;
                _processor?.Dispose();
                _processor = null;
            }
        }
        finally
        {
            _lock.Release();
        }
    }

    public async Task<Transcript> TranscribeAsync(float[] samples, CancellationToken cancellationToken)
    {
        await _lock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var clock = Stopwatch.StartNew();
            WhisperProcessor processor = EnsureLoaded();
            var text = new StringBuilder();
            await foreach (SegmentData segment in processor.ProcessAsync(samples, cancellationToken).ConfigureAwait(false))
            {
                text.Append(segment.Text);
            }

            return new Transcript(Clean(text.ToString()), clock.Elapsed, Runtime);
        }
        finally
        {
            _lock.Release();
        }
    }

    public void Dispose()
    {
        _processor?.Dispose();
        _factory?.Dispose();
        _lock.Dispose();
    }

    /// <summary>Removes whisper's non-speech markers such as [BLANK_AUDIO] or (music).</summary>
    public static string Clean(string text)
    {
        var result = new StringBuilder(text.Length);
        int depth = 0;
        foreach (char c in text)
        {
            if (c is '[' or '(')
            {
                depth++;
            }
            else if (c is ']' or ')' && depth > 0)
            {
                depth--;
            }
            else if (depth == 0)
            {
                result.Append(c);
            }
        }

        return string.Join(' ', result.ToString().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
    }

    private WhisperProcessor EnsureLoaded()
    {
        if (_processor is not null)
        {
            return _processor;
        }

        if (!File.Exists(_modelPath))
        {
            throw new FileNotFoundException("The speech model is not installed.", _modelPath);
        }

        lock (RuntimeGate)
        {
            if (!s_runtimeConfigured)
            {
                RuntimeOptions.RuntimeLibraryOrder = [RuntimeLibrary.Vulkan, RuntimeLibrary.Cpu];
                s_runtimeConfigured = true;
            }
        }

        _factory ??= WhisperFactory.FromPath(_modelPath);
        Runtime = RuntimeOptions.LoadedLibrary?.ToString() ?? "unknown";

        WhisperProcessorBuilder builder = _factory.CreateBuilder()
            .WithThreads(Math.Clamp(Environment.ProcessorCount / 2, 2, 8))
            .WithNoContext()
            .WithSingleSegment();
        builder = _language == "auto" ? builder.WithLanguageDetection() : builder.WithLanguage(_language);
        _processor = builder.Build();
        return _processor;
    }
}
