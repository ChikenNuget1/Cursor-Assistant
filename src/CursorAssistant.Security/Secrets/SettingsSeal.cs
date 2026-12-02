using System.Security.Cryptography;
using System.Text;

namespace CursorAssistant.Security.Secrets;

/// <summary>
/// Signs the user's settings files with a per-user key kept in the secret store (DPAPI), so an edit
/// made outside the trusted settings window, for example by an app the assistant was driving, is
/// detected and ignored instead of silently changing where API keys are sent.
/// </summary>
public sealed class SettingsSeal
{
    public const string KeyName = "settings-seal-key";
    private const int KeyBytes = 32;

    private readonly byte[]? _key;

    private SettingsSeal(byte[]? key, bool keyCreated)
    {
        _key = key;
        KeyCreated = keyCreated;
    }

    /// <summary>False if no key could be read or stored; files then load unverified.</summary>
    public bool IsAvailable => _key is not null;

    /// <summary>True if the key did not exist and was created now (first run with sealing).</summary>
    public bool KeyCreated { get; }

    public static SettingsSeal Open(ISecretStore secrets)
    {
        ArgumentNullException.ThrowIfNull(secrets);
        try
        {
            if (TryDecode(secrets.Read(KeyName), out byte[]? existing))
            {
                return new SettingsSeal(existing, keyCreated: false);
            }

            byte[] key = RandomNumberGenerator.GetBytes(KeyBytes);
            secrets.Write(KeyName, Convert.ToBase64String(key));
            return new SettingsSeal(key, keyCreated: true);
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or UnauthorizedAccessException or CryptographicException)
        {
            return Unavailable;
        }
    }

    /// <summary>A seal that cannot sign or verify anything (used when no secret store works).</summary>
    public static SettingsSeal Unavailable { get; } = new(null, keyCreated: false);

    /// <summary>Creates a seal from a known key. For tests.</summary>
    public static SettingsSeal FromKey(byte[] key, bool keyCreated = false)
    {
        ArgumentNullException.ThrowIfNull(key);
        if (key.Length < 16)
        {
            throw new ArgumentException("The key is too short.", nameof(key));
        }

        return new SettingsSeal((byte[])key.Clone(), keyCreated);
    }

    /// <summary>The signature for <paramref name="content"/>; <paramref name="purpose"/> binds it to one file.</summary>
    public string Sign(string purpose, string content)
    {
        if (_key is null)
        {
            throw new InvalidOperationException("Settings sealing is unavailable.");
        }

        return Convert.ToBase64String(Mac(_key, purpose, content));
    }

    public bool Verify(string purpose, string content, string? signature)
    {
        if (_key is null || string.IsNullOrWhiteSpace(signature))
        {
            return false;
        }

        byte[] given;
        try
        {
            given = Convert.FromBase64String(signature.Trim());
        }
        catch (FormatException)
        {
            return false;
        }

        return CryptographicOperations.FixedTimeEquals(given, Mac(_key, purpose, content));
    }

    private static byte[] Mac(byte[] key, string purpose, string content) =>
        HMACSHA256.HashData(key, Encoding.UTF8.GetBytes(purpose + "\n" + content));

    private static bool TryDecode(string? value, out byte[]? key)
    {
        key = null;
        if (string.IsNullOrWhiteSpace(value))
        {
            return false;
        }

        try
        {
            byte[] bytes = Convert.FromBase64String(value);
            if (bytes.Length != KeyBytes)
            {
                return false;
            }

            key = bytes;
            return true;
        }
        catch (FormatException)
        {
            return false;
        }
    }
}

public enum SealedFileStatus
{
    /// <summary>No file: use defaults.</summary>
    Missing,

    /// <summary>The seal matches.</summary>
    Valid,

    /// <summary>Written before sealing existed (no seal, key just created); accepted once and re-sealed on save.</summary>
    Legacy,

    /// <summary>No key is available, so the file could not be checked; accepted.</summary>
    Unverified,

    /// <summary>The content does not match its seal: changed outside the settings window.</summary>
    Tampered,
}

public sealed record SealedFileRead(SealedFileStatus Status, string? Content)
{
    /// <summary>Whether <see cref="Content"/> should be used.</summary>
    public bool IsTrusted => Status is SealedFileStatus.Valid or SealedFileStatus.Legacy or SealedFileStatus.Unverified;
}

/// <summary>A text file with a sibling <c>.seal</c> file holding its signature.</summary>
public sealed class SealedFile
{
    private readonly string _path;
    private readonly string _purpose;
    private readonly SettingsSeal _seal;

    public SealedFile(string path, string purpose, SettingsSeal seal)
    {
        _path = path;
        _purpose = purpose;
        _seal = seal;
    }

    public string SealPath => _path + ".seal";

    public SealedFileRead Read()
    {
        if (!File.Exists(_path))
        {
            return new SealedFileRead(SealedFileStatus.Missing, null);
        }

        string content = File.ReadAllText(_path);
        if (!_seal.IsAvailable)
        {
            return new SealedFileRead(SealedFileStatus.Unverified, content);
        }

        string? signature = File.Exists(SealPath) ? File.ReadAllText(SealPath) : null;
        if (_seal.Verify(_purpose, content, signature))
        {
            return new SealedFileRead(SealedFileStatus.Valid, content);
        }

        // An unsealed file is only accepted on the first run with sealing: once a key exists, every
        // save writes a seal, so a missing one means the file was replaced.
        return signature is null && _seal.KeyCreated
            ? new SealedFileRead(SealedFileStatus.Legacy, content)
            : new SealedFileRead(SealedFileStatus.Tampered, content);
    }

    public void Write(string content)
    {
        WriteAtomically(_path, content);
        if (_seal.IsAvailable)
        {
            WriteAtomically(SealPath, _seal.Sign(_purpose, content));
        }
    }

    private static void WriteAtomically(string path, string content)
    {
        string temp = path + ".tmp";
        File.WriteAllText(temp, content);
        File.Move(temp, path, overwrite: true);
    }
}
