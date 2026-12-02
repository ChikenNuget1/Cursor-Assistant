using NAudio.Wave;

namespace CursorAssistant.Voice;

/// <summary>A finished push-to-talk recording: 16 kHz mono samples in [-1, 1].</summary>
public sealed record Recording(float[] Samples, TimeSpan Duration, double PeakLevel, double RmsLevel)
{
    public const int SampleRate = 16000;

    /// <summary>Too short or too quiet to be speech; transcribing it would only invite Whisper to hallucinate.</summary>
    public bool IsProbablySilence => Duration < TimeSpan.FromMilliseconds(300) || RmsLevel < 0.004;
}

/// <summary>
/// Captures the default microphone only while push-to-talk is held. Windows resamples to the
/// 16 kHz mono format Whisper expects. Nothing is written to disk.
/// </summary>
public sealed class AudioRecorder : IDisposable
{
    public static readonly TimeSpan MaxDuration = TimeSpan.FromSeconds(30);

    private readonly object _gate = new();
    private readonly List<float> _samples = new(Recording.SampleRate * 10);
    private WaveIn? _device;
    private TaskCompletionSource? _stopped;

    public event EventHandler? MaxDurationReached;

    public bool IsRecording
    {
        get
        {
            lock (_gate)
            {
                return _device is not null;
            }
        }
    }

    public static bool HasMicrophone => WaveIn.DeviceCount > 0;

    public void Start()
    {
        lock (_gate)
        {
            if (_device is not null)
            {
                return;
            }

            if (!HasMicrophone)
            {
                throw new InvalidOperationException("No microphone was found.");
            }

            _samples.Clear();
            _stopped = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _device = new WaveIn
            {
                WaveFormat = new WaveFormat(Recording.SampleRate, 16, 1),
                BufferMilliseconds = 50,
            };
            _device.DataAvailable += OnData;
            _device.RecordingStopped += (_, _) => _stopped?.TrySetResult();
            _device.StartRecording();
        }
    }

    public async Task<Recording> StopAsync()
    {
        WaveIn? device;
        Task stopped;
        lock (_gate)
        {
            device = _device;
            stopped = _stopped?.Task ?? Task.CompletedTask;
            _device = null;
        }

        if (device is not null)
        {
            device.StopRecording();
            await stopped.WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false);
            device.Dispose();
        }

        float[] samples;
        lock (_gate)
        {
            samples = [.. _samples];
            _samples.Clear();
        }

        return Analyze(samples);
    }

    public void Dispose()
    {
        WaveIn? device;
        lock (_gate)
        {
            device = _device;
            _device = null;
        }

        device?.Dispose();
    }

    public static Recording Analyze(float[] samples)
    {
        double peak = 0;
        double sumSquares = 0;
        foreach (float s in samples)
        {
            double a = Math.Abs(s);
            peak = Math.Max(peak, a);
            sumSquares += s * s;
        }

        double rms = samples.Length == 0 ? 0 : Math.Sqrt(sumSquares / samples.Length);
        return new Recording(samples, TimeSpan.FromSeconds(samples.Length / (double)Recording.SampleRate), peak, rms);
    }

    private void OnData(object? sender, WaveInEventArgs e)
    {
        bool full;
        lock (_gate)
        {
            for (int i = 0; i + 1 < e.BytesRecorded; i += 2)
            {
                _samples.Add(BitConverter.ToInt16(e.Buffer, i) / 32768f);
            }

            full = _samples.Count >= Recording.SampleRate * MaxDuration.TotalSeconds;
        }

        if (full)
        {
            MaxDurationReached?.Invoke(this, EventArgs.Empty);
        }
    }
}
