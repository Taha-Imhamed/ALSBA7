using System.Globalization;
using System.Net;
using System.Net.Sockets;

namespace NetStealth.Services;

public static class DomainPolicy
{
    private static readonly string[] YoutubeRelated = ["youtube.com", "youtu.be", "googlevideo.com", "ytimg.com", "ggpht.com", "googleapis.com"];

    public static string Normalize(string input)
    {
        var value = input.Trim();
        if (Uri.TryCreate(value.Contains("://", StringComparison.Ordinal) ? value : "https://" + value, UriKind.Absolute, out var uri)) value = uri.Host;
        value = value.Trim().TrimEnd('.').ToLowerInvariant();
        if (IPAddress.TryParse(value, out _)) throw new ArgumentException("Enter a domain name, not an IP address.");
        try { value = new IdnMapping().GetAscii(value); } catch { throw new ArgumentException("That domain name is invalid."); }
        if (value.Length is < 3 or > 253 || !value.Contains('.') || value.Split('.').Any(label => label.Length is < 1 or > 63 || label.StartsWith('-') || label.EndsWith('-') || label.Any(c => !(char.IsAsciiLetterOrDigit(c) || c == '-'))))
            throw new ArgumentException("Enter a valid domain such as example.com.");
        return value;
    }

    public static IEnumerable<string> ExpandPreset(string domain)
    {
        if (domain == "youtube.com" || domain.EndsWith(".youtube.com", StringComparison.Ordinal)) return YoutubeRelated;
        return [domain];
    }

    public static bool IsAllowed(string host, IEnumerable<string> allowlist)
    {
        string normalized;
        try { normalized = Normalize(host); } catch { return false; }
        foreach (var domain in allowlist)
        {
            var d = domain.Trim().TrimStart('.').ToLowerInvariant();
            if (normalized == d || normalized.EndsWith("." + d, StringComparison.Ordinal)) return true;
        }
        return false;
    }

    public static async Task<TcpClient> ConnectAsync(string host, int port, CancellationToken token)
    {
        if (port is not (80 or 443)) throw new InvalidOperationException("Only HTTP and HTTPS ports (80 and 443) are permitted.");
        var addresses = await Dns.GetHostAddressesAsync(host, token);
        Exception? last = null;
        foreach (var address in addresses)
        {
            var client = new TcpClient(address.AddressFamily);
            try { await client.ConnectAsync(address, port, token); return client; }
            catch (Exception ex) { last = ex; client.Dispose(); }
        }
        throw new SocketException((int)SocketError.HostUnreachable) { HelpLink = last?.Message };
    }
}
