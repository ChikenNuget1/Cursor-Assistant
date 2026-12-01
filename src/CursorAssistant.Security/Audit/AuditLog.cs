using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace CursorAssistant.Security.Audit;

public sealed record AuditVerification(bool IsIntact, int EntryCount, int? FirstBadLine, string Message);

/// <summary>
/// Append-only JSON-lines log of security-relevant events. Each line carries the SHA-256 of the
/// previous line's hash plus its own payload, so editing, deleting, or reordering entries breaks
/// the chain. This detects tampering; it cannot prevent someone with write access from rewriting the
/// whole file (see docs/SECURITY.md).
/// </summary>
public sealed partial class AuditLog
{
    private const string GenesisHash = "0000000000000000000000000000000000000000000000000000000000000000";

    private static readonly JsonSerializerOptions PayloadOptions = new() { WriteIndented = false };

    private readonly object _gate = new();
    private readonly string _path;
    private readonly TimeProvider _time;
    private string _previousHash = GenesisHash;
    private long _sequence;

    public AuditLog(string path, TimeProvider? time = null)
    {
        _path = path;
        _time = time ?? TimeProvider.System;
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        ResumeChain();
    }

    public string FilePath => _path;

    public void Record(string eventType, IReadOnlyDictionary<string, string?> fields)
    {
        lock (_gate)
        {
            long sequence = _sequence + 1;
            var payload = new SortedDictionary<string, object?>(StringComparer.Ordinal)
            {
                ["seq"] = sequence,
                ["ts"] = _time.GetUtcNow().ToString("O", CultureInfo.InvariantCulture),
                ["type"] = eventType,
                ["fields"] = new SortedDictionary<string, string?>(fields.ToDictionary(), StringComparer.Ordinal),
            };

            string payloadJson = JsonSerializer.Serialize(payload, PayloadOptions);
            string hash = ComputeHash(_previousHash, payloadJson);
            string line = string.Concat(payloadJson.AsSpan(0, payloadJson.Length - 1), $",\"prev\":\"{_previousHash}\",\"hash\":\"{hash}\"}}");

            using (var stream = new FileStream(_path, FileMode.Append, FileAccess.Write, FileShare.Read))
            using (var writer = new StreamWriter(stream, new UTF8Encoding(false)))
            {
                writer.Write(line);
                writer.Write('\n');
            }

            _sequence = sequence;
            _previousHash = hash;
        }
    }

    public static AuditVerification Verify(string path)
    {
        if (!File.Exists(path))
        {
            return new AuditVerification(true, 0, null, "No audit log exists yet.");
        }

        string previous = GenesisHash;
        int count = 0;
        int lineNumber = 0;
        foreach (string line in File.ReadLines(path))
        {
            lineNumber++;
            if (line.Length == 0)
            {
                continue;
            }

            if (!TrySplit(line, out string? payload, out string? prev, out string? hash))
            {
                return new AuditVerification(false, count, lineNumber, $"Line {lineNumber} is not a valid audit entry.");
            }

            if (!string.Equals(prev, previous, StringComparison.Ordinal))
            {
                return new AuditVerification(false, count, lineNumber, $"Line {lineNumber} does not follow the previous entry.");
            }

            if (!string.Equals(ComputeHash(prev, payload), hash, StringComparison.Ordinal))
            {
                return new AuditVerification(false, count, lineNumber, $"Line {lineNumber} has been altered.");
            }

            previous = hash;
            count++;
        }

        return new AuditVerification(true, count, null, $"{count} entries verified.");
    }

    private static string ComputeHash(string previousHash, string payloadJson)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(previousHash + "\n" + payloadJson);
        return Convert.ToHexStringLower(SHA256.HashData(bytes));
    }

    private static bool TrySplit(string line, out string payload, out string prev, out string hash)
    {
        Match match = ChainSuffix().Match(line);
        if (!match.Success || match.Index < 2)
        {
            payload = prev = hash = string.Empty;
            return false;
        }

        payload = line[..match.Index] + "}";
        prev = match.Groups["prev"].Value;
        hash = match.Groups["hash"].Value;
        return true;
    }

    private void ResumeChain()
    {
        if (!File.Exists(_path))
        {
            return;
        }

        string? last = File.ReadLines(_path).LastOrDefault(l => l.Length > 0);
        if (last is null || !TrySplit(last, out string? payload, out _, out string? hash))
        {
            return;
        }

        try
        {
            using JsonDocument doc = JsonDocument.Parse(payload);
            _sequence = doc.RootElement.GetProperty("seq").GetInt64();
            _previousHash = hash;
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException or FormatException)
        {
            // Leave the chain at genesis; verification will report the break at this point.
        }
    }

    [GeneratedRegex("""
        ,"prev":"(?<prev>[0-9a-f]{64})","hash":"(?<hash>[0-9a-f]{64})"\}$
        """, RegexOptions.CultureInvariant)]
    private static partial Regex ChainSuffix();
}
