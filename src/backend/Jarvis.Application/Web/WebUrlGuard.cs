using System.Net;
using System.Net.Sockets;

namespace Jarvis.Application.Web;

public static class WebUrlGuard
{
    public static bool TryValidatePublicHttpUri(
        string? rawUrl,
        out Uri? uri,
        out string? error)
    {
        uri = null;
        if (string.IsNullOrWhiteSpace(rawUrl))
        {
            error = "URL is required.";
            return false;
        }

        var trimmed = rawUrl.Trim();
        if (!Uri.TryCreate(trimmed, UriKind.Absolute, out var parsed)
            || (parsed.Scheme != Uri.UriSchemeHttp && parsed.Scheme != Uri.UriSchemeHttps))
        {
            error = "URL must be an absolute http or https URL.";
            return false;
        }

        if (!string.IsNullOrEmpty(parsed.UserInfo))
        {
            error = "URL must not contain embedded credentials.";
            return false;
        }

        var host = parsed.IdnHost;
        if (string.IsNullOrWhiteSpace(host))
        {
            error = "URL host is missing.";
            return false;
        }

        if (IsDisallowedHostname(host))
        {
            error = $"Host '{host}' is not allowed for public web fetch.";
            return false;
        }

        if (IPAddress.TryParse(host, out var ipAddress) && IsDisallowedIpAddress(ipAddress))
        {
            error = $"IP address '{ipAddress}' is not allowed for public web fetch.";
            return false;
        }

        uri = parsed;
        error = null;
        return true;
    }

    public static bool IsDisallowedHostname(string host)
    {
        var normalized = host.Trim().TrimEnd('.').ToLowerInvariant();
        if (normalized is "localhost" or "ip6-localhost" or "ip6-loopback")
        {
            return true;
        }

        return normalized.EndsWith(".localhost", StringComparison.Ordinal)
            || normalized.EndsWith(".local", StringComparison.Ordinal)
            || normalized.EndsWith(".internal", StringComparison.Ordinal)
            || normalized.EndsWith(".localdomain", StringComparison.Ordinal);
    }

    public static bool IsDisallowedIpAddress(IPAddress address)
    {
        ArgumentNullException.ThrowIfNull(address);

        if (address.IsIPv4MappedToIPv6)
        {
            address = address.MapToIPv4();
        }

        if (address.AddressFamily == AddressFamily.InterNetwork)
        {
            var bytes = address.GetAddressBytes();
            var b0 = bytes[0];
            var b1 = bytes[1];

            if (b0 == 0) return true;                                  // 0.0.0.0/8
            if (b0 == 10) return true;                                 // 10.0.0.0/8
            if (b0 == 100 && b1 is >= 64 and <= 127) return true;      // 100.64.0.0/10 (CGNAT)
            if (b0 == 127) return true;                                // 127.0.0.0/8 (loopback)
            if (b0 == 169 && b1 == 254) return true;                   // 169.254.0.0/16 (link-local/metadata)
            if (b0 == 172 && b1 is >= 16 and <= 31) return true;       // 172.16.0.0/12
            if (b0 == 192 && b1 == 168) return true;                   // 192.168.0.0/16
            if (b0 == 192 && b1 == 0 && bytes[2] == 0) return true;    // 192.0.0.0/24
            if (b0 == 192 && b1 == 0 && bytes[2] == 2) return true;    // 192.0.2.0/24 (TEST-NET-1)
            if (b0 == 198 && b1 is 18 or 19) return true;              // 198.18.0.0/15 (benchmark)
            if (b0 == 198 && b1 == 51 && bytes[2] == 100) return true; // 198.51.100.0/24 (TEST-NET-2)
            if (b0 == 203 && b1 == 0 && bytes[2] == 113) return true;  // 203.0.113.0/24 (TEST-NET-3)
            if (b0 >= 224) return true;                                // multicast + reserved (224.0.0.0/4+)
            return false;
        }

        if (address.AddressFamily == AddressFamily.InterNetworkV6)
        {
            if (IPAddress.IsLoopback(address)
                || address.Equals(IPAddress.IPv6Any)
                || address.IsIPv6LinkLocal
                || address.IsIPv6SiteLocal
                || address.IsIPv6Multicast)
            {
                return true;
            }

            var bytes = address.GetAddressBytes();
            // fc00::/7 (Unique Local Addresses) and ff00::/8 (Multicast)
            if ((bytes[0] & 0xFE) == 0xFC || bytes[0] == 0xFF)
            {
                return true;
            }

            return false;
        }

        return true;
    }
}
