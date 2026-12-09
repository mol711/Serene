#nullable enable
using System.Net;
using System.Net.Sockets;

namespace Serene.Desktop;

internal enum AiEndpointErrorKind
{
    None,
    Empty,
    InvalidUrl,
    CredentialsNotAllowed,
    UnsupportedScheme,
    InsecureHttpHost
}

internal sealed record AiEndpointValidationResult(
    bool IsValid,
    AiEndpointErrorKind ErrorKind,
    Uri? Uri)
{
    public static AiEndpointValidationResult Valid(Uri uri) => new(true, AiEndpointErrorKind.None, uri);
    public static AiEndpointValidationResult Invalid(AiEndpointErrorKind kind) => new(false, kind, null);
}

// Validates AI endpoint URLs both on save and immediately before sending HTTP requests (U2 §4).
// Allows https:// for any host, and http:// ONLY for localhost, 127.0.0.0/8, ::1,
// Tailscale CGNAT 100.64.0.0/10, and Tailscale MagicDNS (*.ts.net) checked lexically.
internal static class AiEndpointValidator
{
    private const string TailscaleMagicDnsSuffix = ".ts.net";

    public static AiEndpointValidationResult Validate(string? rawUrl)
    {
        if (string.IsNullOrWhiteSpace(rawUrl))
            return AiEndpointValidationResult.Invalid(AiEndpointErrorKind.Empty);

        string trimmed = rawUrl.Trim();
        if (!Uri.TryCreate(trimmed, UriKind.Absolute, out Uri? uri) || string.IsNullOrWhiteSpace(uri.DnsSafeHost))
            return AiEndpointValidationResult.Invalid(AiEndpointErrorKind.InvalidUrl);

        if (!string.IsNullOrEmpty(uri.UserInfo))
            return AiEndpointValidationResult.Invalid(AiEndpointErrorKind.CredentialsNotAllowed);

        if (string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
            return AiEndpointValidationResult.Valid(uri);

        if (!string.Equals(uri.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase))
            return AiEndpointValidationResult.Invalid(AiEndpointErrorKind.UnsupportedScheme);

        if (IsAllowedHttpHost(uri.DnsSafeHost))
            return AiEndpointValidationResult.Valid(uri);

        return AiEndpointValidationResult.Invalid(AiEndpointErrorKind.InsecureHttpHost);
    }

    public static bool IsAllowedHttpHost(string? host)
    {
        if (string.IsNullOrWhiteSpace(host))
            return false;

        string trimmed = host.Trim();

        if (string.Equals(trimmed, "localhost", StringComparison.OrdinalIgnoreCase))
            return true;

        if (IPAddress.TryParse(trimmed, out IPAddress? address))
            return IsAllowedHttpIpAddress(address);

        return IsTailscaleMagicDnsHost(trimmed);
    }

    private static bool IsAllowedHttpIpAddress(IPAddress address)
    {
        if (address.AddressFamily == AddressFamily.InterNetwork)
        {
            byte[] bytes = address.GetAddressBytes();
            if (bytes.Length != 4)
                return false;

            // 127.0.0.0/8 (IPv4 loopback)
            if (bytes[0] == 127)
                return true;

            // 100.64.0.0/10 (Tailscale CGNAT: 100.64.0.0 - 100.127.255.255)
            if (bytes[0] == 100 && (bytes[1] & 0xC0) == 64)
                return true;

            return false;
        }

        if (address.AddressFamily == AddressFamily.InterNetworkV6)
        {
            // ::1 only (reject IPv4-mapped IPv6 addresses to avoid ambiguity).
            return !address.IsIPv4MappedToIPv6 && IPAddress.IPv6Loopback.Equals(address);
        }

        return false;
    }

    // Lexical hostname check only (never resolves DNS).
    // Matches <label>[.<label>...].ts.net and rejects bare "ts.net", ".ts.net", "..ts.net", or "*.ts.net.example.com".
    private static bool IsTailscaleMagicDnsHost(string host)
    {
        if (!host.EndsWith(TailscaleMagicDnsSuffix, StringComparison.OrdinalIgnoreCase))
            return false;

        int prefixLength = host.Length - TailscaleMagicDnsSuffix.Length;
        if (prefixLength <= 0)
            return false;

        string prefix = host.Substring(0, prefixLength);
        if (prefix.StartsWith('.') || prefix.EndsWith('.'))
            return false;

        string[] labels = prefix.Split('.');
        foreach (string label in labels)
        {
            if (string.IsNullOrEmpty(label) || label.StartsWith('-') || label.EndsWith('-'))
                return false;

            foreach (char ch in label)
            {
                bool isValidChar = (ch >= 'a' && ch <= 'z') ||
                                   (ch >= 'A' && ch <= 'Z') ||
                                   (ch >= '0' && ch <= '9') ||
                                   ch == '-';
                if (!isValidChar)
                    return false;
            }
        }

        return true;
    }
}
