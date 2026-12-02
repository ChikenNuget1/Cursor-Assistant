using CursorAssistant.Security.Secrets;

namespace CursorAssistant.Tests.Security;

public sealed class ProtectedFileSecretStoreTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "ca-secrets-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_dir))
        {
            Directory.Delete(_dir, recursive: true);
        }
    }

    [Fact]
    public void Secrets_round_trip_and_are_not_stored_in_plain_text()
    {
        var store = new ProtectedFileSecretStore(_dir);
        const string secret = "sk-live-ÄÖÜ-0123456789";

        store.Write("deepseek-api-key", secret);

        Assert.Equal(secret, store.Read("deepseek-api-key"));
        byte[] onDisk = File.ReadAllBytes(Path.Combine(_dir, "deepseek-api-key.dpapi"));
        Assert.DoesNotContain("0123456789", System.Text.Encoding.UTF8.GetString(onDisk), StringComparison.Ordinal);
        Assert.DoesNotContain("0123456789", System.Text.Encoding.Unicode.GetString(onDisk), StringComparison.Ordinal);
        Assert.Empty(Directory.GetFiles(_dir, "*.tmp"));
    }

    [Fact]
    public void Missing_secrets_read_as_null_and_delete_reports_absence()
    {
        var store = new ProtectedFileSecretStore(_dir);

        Assert.Null(store.Read("anthropic-api-key"));
        Assert.False(store.Exists("anthropic-api-key"));
        Assert.False(store.Delete("anthropic-api-key"));
    }

    [Theory]
    [InlineData("../escape")]
    [InlineData("a\\b")]
    [InlineData("")]
    public void Names_cannot_point_outside_the_store(string name)
    {
        Assert.Throws<ArgumentException>(() => new ProtectedFileSecretStore(_dir).Write(name, "x"));
    }

    [Fact]
    public void Tampered_files_are_rejected()
    {
        var store = new ProtectedFileSecretStore(_dir);
        store.Write("deepseek-api-key", "secret-value");
        string path = Path.Combine(_dir, "deepseek-api-key.dpapi");
        byte[] bytes = File.ReadAllBytes(path);
        bytes[^1] ^= 0xFF;
        File.WriteAllBytes(path, bytes);

        Assert.Throws<InvalidOperationException>(() => store.Read("deepseek-api-key"));
    }
}

public sealed class FallbackSecretStoreTests
{
    [Fact]
    public void Keys_can_be_saved_on_this_machine_whatever_state_credential_manager_is_in()
    {
        string dir = Path.Combine(Path.GetTempPath(), "ca-secrets-" + Guid.NewGuid().ToString("N"));
        var store = new FallbackSecretStore(
            new WindowsCredentialStore("CursorAssistant.Tests." + Guid.NewGuid().ToString("N")),
            new ProtectedFileSecretStore(dir));
        try
        {
            store.Write("deepseek-api-key", "sk-test-value-123456");

            Assert.Equal("sk-test-value-123456", store.Read("deepseek-api-key"));
            Assert.True(store.Exists("deepseek-api-key"));
        }
        finally
        {
            store.Delete("deepseek-api-key");
            if (Directory.Exists(dir))
            {
                Directory.Delete(dir, recursive: true);
            }
        }

        Assert.False(store.Exists("deepseek-api-key"));
    }

    [Fact]
    public void Writes_go_to_the_primary_store_when_it_works()
    {
        var primary = new MemoryStore();
        var fallback = new MemoryStore();
        var store = new FallbackSecretStore(primary, fallback);

        store.Write("k", "v1");

        Assert.Equal("v1", primary.Read("k"));
        Assert.Null(fallback.Read("k"));
        Assert.False(store.LastWriteUsedFallback);
        Assert.Equal("v1", store.Read("k"));
    }

    [Fact]
    public void A_full_credential_manager_falls_back_and_the_newest_key_wins()
    {
        var primary = new MemoryStore();
        primary.Write("k", "old");
        primary.Broken = true;
        var fallback = new MemoryStore();
        var store = new FallbackSecretStore(primary, fallback);

        store.Write("k", "new");

        Assert.True(store.LastWriteUsedFallback);
        Assert.Equal("new", store.Read("k"));
    }

    [Fact]
    public void When_the_primary_recovers_the_fallback_copy_is_removed()
    {
        var primary = new MemoryStore { Broken = true };
        var fallback = new MemoryStore();
        var store = new FallbackSecretStore(primary, fallback);
        store.Write("k", "first");

        primary.Broken = false;
        store.Write("k", "second");

        Assert.Null(fallback.Read("k"));
        Assert.Equal("second", store.Read("k"));
    }

    [Fact]
    public void Delete_removes_the_key_from_both_stores()
    {
        var primary = new MemoryStore();
        var fallback = new MemoryStore();
        primary.Write("k", "a");
        fallback.Write("k", "b");
        var store = new FallbackSecretStore(primary, fallback);

        Assert.True(store.Delete("k"));
        Assert.False(store.Exists("k"));
    }

    private sealed class MemoryStore : ISecretStore
    {
        private readonly Dictionary<string, string> _values = [];

        public bool Broken { get; set; }

        public string? Read(string name) => _values.GetValueOrDefault(name);

        public void Write(string name, string secret)
        {
            if (Broken)
            {
                throw new InvalidOperationException("Credential Manager write failed (Win32 error 8).");
            }

            _values[name] = secret;
        }

        public bool Delete(string name)
        {
            if (Broken)
            {
                throw new InvalidOperationException("Credential Manager delete failed.");
            }

            return _values.Remove(name);
        }

        public bool Exists(string name) => _values.ContainsKey(name);
    }
}
