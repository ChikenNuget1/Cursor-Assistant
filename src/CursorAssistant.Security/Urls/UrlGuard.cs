using System.Net;
using System.Net.Sockets;

namespace CursorAssistant.Security.Urls;

public sealed record UrlCheck(bool IsAllowed, string? NormalizedUrl, string Reason);

/// <summary>
/// Allows only plain web URLs. Other schemes can launch local programs or read local files when
/// handed to the shell, so they are refused outright; the policy can narrow the schemes further but
/// never widen them beyond http and https.
/// </summary>
public sealed class UrlGuard
{
    public const int MaxUrlLength = 2048;

    private static readonly HashSet<string> PermittedSchemes = new(StringComparer.OrdinalIgnoreCase) { "http", "https" };

    private readonly HashSet<string> _schemes;
    private readonly bool _allowPrivateNetwork;

    public UrlGuard(IEnumerable<string> allowedSchemes, bool allowPrivateNetwork)
    {
        _schemes = new HashSet<string>(allowedSchemes.Where(PermittedSchemes.Contains), StringComparer.OrdinalIgnoreCase);
        _allowPrivateNetwork = allowPrivateNetwork;
    }

    public UrlCheck Check(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return Deny("The URL is empty.");
        }

        if (raw.Length > MaxUrlLength)
        {
            return Deny("The URL is too long.");
        }

        if (raw.Any(c => char.IsControl(c) || char.IsWhiteSpace(c)))
        {
            return Deny("The URL contains whitespace or control characters.");
        }

        if (!Uri.TryCreate(raw, UriKind.Absolute, out Uri? uri))
        {
            return Deny("The URL is not a valid absolute address.");
        }

        if (!_schemes.Contains(uri.Scheme))
        {
            return Deny($"Only {string.Join(" and ", _schemes.Order())} links can be opened; '{uri.Scheme}' is not permitted.");
        }

        if (!string.IsNullOrEmpty(uri.UserInfo))
        {
            return Deny("URLs containing user names or passwords are not permitted.");
        }

        if (uri.HostNameType is not (UriHostNameType.Dns or UriHostNameType.IPv4 or UriHostNameType.IPv6))
        {
            return Deny("The URL has no valid host.");
        }

        if (!_allowPrivateNetwork && IsLocalOrPrivate(uri, out string why))
        {
            return Deny($"Addresses on this computer or the local network are not permitted ({why}).");
        }

        return new UrlCheck(true, uri.AbsoluteUri, "Allowed.");
    }

    internal static bool IsLocalOrPrivate(Uri uri, out string why)
    {
        string host = uri.IdnHost.Trim('[', ']').TrimEnd('.');

        if (IPAddress.TryParse(host, out IPAddress? ip))
        {
            why = "private or loopback IP address";
            return IsPrivate(ip);
        }

        if (host.Equals("localhost", StringComparison.OrdinalIgnoreCase)
            || host.EndsWith(".localhost", StringComparison.OrdinalIgnoreCase)
            || host.EndsWith(".local", StringComparison.OrdinalIgnoreCase)
            || host.EndsWith(".internal", StringComparison.OrdinalIgnoreCase)
            || host.EndsWith(".lan", StringComparison.OrdinalIgnoreCase)
            || host.EndsWith(".home.arpa", StringComparison.OrdinalIgnoreCase))
        {
            why = "local host name";
            return true;
        }

        if (!host.Contains('.', StringComparison.Ordinal))
        {
            why = "single-label intranet host name";
            return true;
        }

        // Hosts made only of decimal or 0x-hex labels are obfuscated IP addresses.
        if (host.Split('.').All(IsNumericLabel))
        {
            why = "numeric host name";
            return true;
        }

        why = string.Empty;
        return false;
    }

    private static bool IsNumericLabel(string label) =>
        label.Length > 0
        && (label.All(char.IsAsciiDigit)
            || (label.Length > 2 && label.StartsWith("0x", StringComparison.OrdinalIgnoreCase) && label[2..].All(char.IsAsciiHexDigit)));

    private static bool IsPrivate(IPAddress ip)
    {
        if (ip.IsIPv4MappedToIPv6)
        {
            ip = ip.MapToIPv4();
        }

        if (IPAddress.IsLoopback(ip))
        {
            return true;
        }

        if (ip.AddressFamily == AddressFamily.InterNetwork)
        {
            byte[] b = ip.GetAddressBytes();
            return b[0] switch
            {
                0 => true,
                10 => true,
                100 => b[1] is >= 64 and <= 127,
                127 => true,
                169 => b[1] == 254,
                172 => b[1] is >= 16 and <= 31,
                192 => b[1] == 168,
                _ => b[0] >= 224,
            };
        }

        if (ip.AddressFamily == AddressFamily.InterNetworkV6)
        {
            if (ip.Equals(IPAddress.IPv6None) || ip.Equals(IPAddress.IPv6Any))
            {
                return true;
            }

            byte[] b = ip.GetAddressBytes();
            return ip.IsIPv6LinkLocal
                || ip.IsIPv6SiteLocal
                || ip.IsIPv6Multicast
                || (b[0] & 0xFE) == 0xFC;
        }

        return true;
    }

    private static UrlCheck Deny(string reason) => new(false, null, reason);
}
