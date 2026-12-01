using CursorAssistant.Security.Audit;
using CursorAssistant.Tests.TestSupport;

namespace CursorAssistant.Tests.Security;

public sealed class AuditLogTests : IDisposable
{
    private readonly TestEnvironment _env = new();
    private readonly string _path;

    public AuditLogTests()
    {
        _path = Path.Combine(_env.Locations.AuditDirectory, "audit.jsonl");
    }

    public void Dispose() => _env.Dispose();

    [Fact]
    public void A_fresh_chain_verifies()
    {
        WriteEntries(new AuditLog(_path), 5);

        AuditVerification result = AuditLog.Verify(_path);

        Assert.True(result.IsIntact, result.Message);
        Assert.Equal(5, result.EntryCount);
    }

    [Fact]
    public void The_chain_continues_across_restarts()
    {
        WriteEntries(new AuditLog(_path), 3);
        WriteEntries(new AuditLog(_path), 2);

        Assert.True(AuditLog.Verify(_path).IsIntact);
        Assert.Contains("\"seq\":5", File.ReadAllLines(_path)[^1], StringComparison.Ordinal);
    }

    [Fact]
    public void Editing_an_entry_is_detected()
    {
        WriteEntries(new AuditLog(_path), 4);
        string[] lines = File.ReadAllLines(_path);
        lines[1] = lines[1].Replace("Denied", "Allowed", StringComparison.Ordinal);
        File.WriteAllLines(_path, lines);

        AuditVerification result = AuditLog.Verify(_path);

        Assert.False(result.IsIntact);
        Assert.Equal(2, result.FirstBadLine);
    }

    [Fact]
    public void Deleting_an_entry_is_detected()
    {
        WriteEntries(new AuditLog(_path), 4);
        List<string> lines = [.. File.ReadAllLines(_path)];
        lines.RemoveAt(2);
        File.WriteAllLines(_path, lines);

        AuditVerification result = AuditLog.Verify(_path);

        Assert.False(result.IsIntact);
        Assert.Equal(3, result.FirstBadLine);
    }

    [Fact]
    public void Field_values_cannot_forge_the_chain_suffix()
    {
        var log = new AuditLog(_path);
        log.Record("decision", new Dictionary<string, string?> { ["reason"] = "\",\"prev\":\"" + new string('0', 64) + "\",\"hash\":\"" + new string('a', 64) + "\"}" });
        log.Record("decision", new Dictionary<string, string?> { ["reason"] = "next" });

        Assert.True(AuditLog.Verify(_path).IsIntact);
    }

    private static void WriteEntries(AuditLog log, int count)
    {
        for (int i = 0; i < count; i++)
        {
            log.Record("decision", new Dictionary<string, string?>
            {
                ["tool"] = "browser.open_url",
                ["outcome"] = "Denied",
                ["reason"] = $"entry {i}",
            });
        }
    }
}
