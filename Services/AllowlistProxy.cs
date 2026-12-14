using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace NetStealth.Services;

public sealed class AllowlistProxy : IAsyncDisposable
{
    public const int DefaultPort = 8899;
    private TcpListener? _listener;
    private CancellationTokenSource? _cts;
    private Func<IReadOnlyCollection<string>>? _getDomains;
    public bool IsRunning => _listener is not null;

    public async Task StartAsync(Func<IReadOnlyCollection<string>> getDomains, int port = DefaultPort)
    {
        if (IsRunning) return;
        _getDomains = getDomains;
        _cts = new CancellationTokenSource();
        _listener = new TcpListener(IPAddress.Loopback, port);
        _listener.Start(64);
        _ = AcceptLoopAsync(_listener, _cts.Token);
        await Task.CompletedTask;
    }

    public async Task StopAsync()
    {
        var listener = _listener;
        _listener = null;
        _cts?.Cancel();
        listener?.Stop();
        if (_cts is not null) { _cts.Dispose(); _cts = null; }
        await Task.CompletedTask;
    }

    private async Task AcceptLoopAsync(TcpListener listener, CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            TcpClient client;
            try { client = await listener.AcceptTcpClientAsync(token); }
            catch (OperationCanceledException) { break; }
            catch (ObjectDisposedException) { break; }
            catch { if (token.IsCancellationRequested) break; else continue; }
            _ = HandleClientAsync(client, token);
        }
    }

    private async Task HandleClientAsync(TcpClient client, CancellationToken token)
    {
        using (client)
        {
            try
            {
                client.NoDelay = true;
                var stream = client.GetStream();
                var headerBytes = await ReadHeaderAsync(stream, token);
                var header = Encoding.ASCII.GetString(headerBytes);
                var firstLine = header.Split("\r\n", 2)[0].Split(' ', StringSplitOptions.RemoveEmptyEntries);
                if (firstLine.Length < 2) { await Reply(stream, "HTTP/1.1 400 Bad Request\r\nConnection: close\r\n\r\n", token); return; }
                var allow = _getDomains?.Invoke() ?? [];
                if (firstLine[0].Equals("CONNECT", StringComparison.OrdinalIgnoreCase))
                {
                    var target = ParseHostPort(firstLine[1], 443);
                    var host = DomainPolicy.Normalize(target.Host);
                    if (!DomainPolicy.IsAllowed(host, allow)) { await Reply(stream, "HTTP/1.1 403 Forbidden\r\nConnection: close\r\nContent-Length: 0\r\n\r\n", token); return; }
                    using var remote = await DomainPolicy.ConnectAsync(host, target.Port, token);
                    await Reply(stream, "HTTP/1.1 200 Connection Established\r\n\r\n", token);
                    await TunnelAsync(client, remote, token);
                }
                else
                {
                    if (!Uri.TryCreate(firstLine[1], UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https"))
                    { await Reply(stream, "HTTP/1.1 400 Bad Request\r\nConnection: close\r\n\r\n", token); return; }
                    var host = DomainPolicy.Normalize(uri.Host);
                    if (!DomainPolicy.IsAllowed(host, allow)) { await Reply(stream, "HTTP/1.1 403 Forbidden\r\nConnection: close\r\nContent-Length: 0\r\n\r\n", token); return; }
                    var port = uri.IsDefaultPort ? (uri.Scheme == "https" ? 443 : 80) : uri.Port;
                    using var remote = await DomainPolicy.ConnectAsync(host, port, token);
                    var rewritten = firstLine[0] + " " + uri.PathAndQuery + " HTTP/1.1\r\n" + header[(header.IndexOf("\r\n", StringComparison.Ordinal) + 2)..];
                    var outStream = remote.GetStream();
                    await outStream.WriteAsync(Encoding.ASCII.GetBytes(rewritten), token);
                    await Task.WhenAll(CopyAsync(stream, outStream, token), CopyAsync(outStream, stream, token));
                }
            }
            catch { /* Invalid requests and unavailable hosts fail closed. */ }
        }
    }

    private static async Task<byte[]> ReadHeaderAsync(NetworkStream stream, CancellationToken token)
    {
        using var buffer = new MemoryStream();
        var one = new byte[1];
        while (buffer.Length < 32768)
        {
            var n = await stream.ReadAsync(one.AsMemory(0, 1), token);
            if (n == 0) break;
            buffer.WriteByte(one[0]);
            var len = buffer.Length;
            if (len >= 4)
            {
                var b = buffer.GetBuffer();
                if (b[len - 4] == 13 && b[len - 3] == 10 && b[len - 2] == 13 && b[len - 1] == 10) return buffer.ToArray();
            }
        }
        throw new InvalidDataException("HTTP request header exceeded limit or was incomplete.");
    }

    private static (string Host, int Port) ParseHostPort(string authority, int defaultPort)
    {
        var idx = authority.LastIndexOf(':');
        if (idx > 0 && int.TryParse(authority[(idx + 1)..], out var port)) return (authority[..idx].Trim('[', ']'), port);
        return (authority.Trim('[', ']'), defaultPort);
    }

    private static async Task TunnelAsync(TcpClient client, TcpClient remote, CancellationToken token)
    {
        var a = CopyAsync(client.GetStream(), remote.GetStream(), token);
        var b = CopyAsync(remote.GetStream(), client.GetStream(), token);
        await Task.WhenAny(a, b);
    }

    private static async Task CopyAsync(Stream from, Stream to, CancellationToken token)
    {
        var buffer = new byte[32768];
        while (!token.IsCancellationRequested)
        {
            var n = await from.ReadAsync(buffer, token);
            if (n == 0) break;
            await to.WriteAsync(buffer.AsMemory(0, n), token);
            await to.FlushAsync(token);
        }
    }

    private static Task Reply(Stream stream, string text, CancellationToken token) => stream.WriteAsync(Encoding.ASCII.GetBytes(text), token).AsTask();
    public async ValueTask DisposeAsync() => await StopAsync();
}
