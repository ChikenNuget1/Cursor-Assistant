using System.Security.Cryptography;

namespace CursorAssistant.Voice;

/// <summary>A downloadable Whisper model with a pinned size and SHA-256.</summary>
public sealed record SpeechModelInfo(string Id, string FileName, Uri Source, long SizeBytes, string Sha256)
{
    public string SizeDescription => $"{SizeBytes / 1_000_000.0:0} MB";
}

public static class SpeechModels
{
    /// <summary>whisper.cpp "small" (multilingual). Hash and size from Hugging Face's X-Linked-ETag/Size headers.</summary>
    public static readonly SpeechModelInfo Small = new(
        "small",
        "ggml-small.bin",
        new Uri("https://huggingface.co/ggerganov/whisper.cpp/resolve/main/ggml-small.bin"),
        487_601_967,
        "1be3a9b2063867b937e64e2ec7483364a79917e157fa98c5d94b5c1fffea987b");
}

/// <summary>
/// Downloads a speech model to a temporary file, checks the size and SHA-256 against pinned values,
/// and only then moves it into place. A mismatched download is deleted.
/// </summary>
public sealed class SpeechModelDownloader
{
    private readonly HttpClient _http;

    public SpeechModelDownloader(HttpClient http)
    {
        _http = http;
    }

    public async Task DownloadAsync(SpeechModelInfo model, string destination, IProgress<double>? progress, CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        string partial = destination + ".partial";

        try
        {
            using (HttpResponseMessage response = await _http.GetAsync(model.Source, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false))
            {
                response.EnsureSuccessStatusCode();
                await using Stream source = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
                await using var target = new FileStream(partial, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16, useAsync: true);
                using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);

                byte[] buffer = new byte[1 << 16];
                long total = 0;
                int read;
                while ((read = await source.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
                {
                    hash.AppendData(buffer, 0, read);
                    await target.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
                    total += read;
                    if (total > model.SizeBytes)
                    {
                        throw new InvalidDataException("The download is larger than expected.");
                    }

                    progress?.Report(total / (double)model.SizeBytes);
                }

                string actual = Convert.ToHexStringLower(hash.GetHashAndReset());
                if (total != model.SizeBytes || actual != model.Sha256)
                {
                    throw new InvalidDataException("The downloaded speech model failed its integrity check and was discarded.");
                }
            }

            File.Move(partial, destination, overwrite: true);
        }
        finally
        {
            if (File.Exists(partial))
            {
                File.Delete(partial);
            }
        }
    }
}
