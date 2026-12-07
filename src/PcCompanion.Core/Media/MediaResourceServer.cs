using System.Net;
using System.Net.Sockets;
using System.Text;

namespace PcCompanion.Core.Media;

/// <summary>
/// Minimal loopback HTTP server that exposes high-resolution covers and LRC lyrics to the tablet.
/// The tablet reaches it through an ADB reverse tunnel on 127.0.0.1.
/// </summary>
public sealed class MediaResourceServer : IAsyncDisposable
{
    private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(5);
    private const int MaxRequestBytes = 8 * 1024;
    private const string CoverPrefix = "/media/cover/";
    private const string LyricsPrefix = "/media/lyrics/";

    private readonly TcpListener _listener;
    private readonly MediaResourceStore _store;
    private readonly object _gate = new();
    private CancellationTokenSource? _cancellation;
    private Task? _acceptTask;
    private bool _started;
    private bool _stopping;

    public MediaResourceServer(MediaResourceStore store, int port)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        if (port is < 0 or > 65535)
        {
            throw new ArgumentOutOfRangeException(nameof(port));
        }

        _listener = new TcpListener(IPAddress.Loopback, port);
    }

    public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;

    public string BaseUrl => $"http://127.0.0.1:{Port}";

    public string CoverUrl(string id) => $"{BaseUrl}{CoverPrefix}{id}";

    public string LyricsUrl(string id) => $"{BaseUrl}{LyricsPrefix}{id}.lrc";

    public Task StartAsync(CancellationToken cancellationToken = default)
    {
        if (_started)
        {
            throw new InvalidOperationException("The media resource server is already started.");
        }

        _started = true;
        _stopping = false;
        _cancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        _listener.Start();
        _acceptTask = AcceptLoopAsync(_cancellation.Token);
        return Task.CompletedTask;
    }

    public async Task StopAsync()
    {
        CancellationTokenSource? cancellation;
        Task? acceptTask;
        lock (_gate)
        {
            if (!_started || _stopping)
            {
                return;
            }

            _stopping = true;
            _started = false;
            cancellation = _cancellation;
            acceptTask = _acceptTask;
            _cancellation = null;
            _acceptTask = null;
        }

        cancellation?.Cancel();
        try
        {
            _listener.Stop();
        }
        catch (SocketException)
        {
        }

        if (acceptTask is not null)
        {
            try
            {
                await acceptTask.ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
            }
        }

        cancellation?.Dispose();
    }

    public async ValueTask DisposeAsync()
    {
        await StopAsync().ConfigureAwait(false);
    }

    private async Task AcceptLoopAsync(CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            TcpClient client;
            try
            {
                client = await _listener.AcceptTcpClientAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return;
            }
            catch (SocketException) when (_stopping)
            {
                return;
            }
            catch (ObjectDisposedException) when (_stopping)
            {
                return;
            }

            client.NoDelay = true;
            _ = HandleClientAsync(client, cancellationToken);
        }
    }

    private async Task HandleClientAsync(TcpClient client, CancellationToken cancellationToken)
    {
        using (client)
        {
            try
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                timeout.CancelAfter(RequestTimeout);
                var stream = client.GetStream();
                var path = await ReadRequestPathAsync(stream, timeout.Token).ConfigureAwait(false);
                var response = path is null
                    ? BuildResponse(400, "Bad Request", "text/plain; charset=utf-8", Encoding.UTF8.GetBytes("Bad request"))
                    : Resolve(path);
                await stream.WriteAsync(response, timeout.Token).ConfigureAwait(false);
                await stream.FlushAsync(timeout.Token).ConfigureAwait(false);
            }
            catch (Exception ex) when (
                ex is IOException or SocketException or OperationCanceledException or ObjectDisposedException)
            {
            }
        }
    }

    private byte[] Resolve(string path)
    {
        if (path.StartsWith(CoverPrefix, StringComparison.Ordinal))
        {
            var id = path[CoverPrefix.Length..];
            var resource = _store.Get(MediaResourceKind.Cover, id);
            return resource is null ? NotFound() : Ok(resource.ContentType, resource.Data);
        }

        if (path.StartsWith(LyricsPrefix, StringComparison.Ordinal))
        {
            var id = path[LyricsPrefix.Length..];
            if (id.EndsWith(".lrc", StringComparison.OrdinalIgnoreCase))
            {
                id = id[..^4];
            }

            var resource = _store.Get(MediaResourceKind.Lyrics, id);
            return resource is null ? NotFound() : Ok(resource.ContentType, resource.Data);
        }

        return NotFound();
    }

    private static async Task<string?> ReadRequestPathAsync(NetworkStream stream, CancellationToken cancellationToken)
    {
        var buffer = new byte[MaxRequestBytes];
        var length = 0;
        while (length < buffer.Length)
        {
            var read = await stream.ReadAsync(buffer.AsMemory(length), cancellationToken).ConfigureAwait(false);
            if (read == 0)
            {
                return null;
            }

            length += read;
            var headerEnd = FindHeaderEnd(buffer.AsSpan(0, length));
            if (headerEnd < 0)
            {
                continue;
            }

            var header = Encoding.ASCII.GetString(buffer, 0, headerEnd);
            var requestLine = header.Split("\r\n", 2, StringSplitOptions.None)[0];
            var parts = requestLine.Split(' ');
            if (parts.Length < 2 || !parts[0].Equals("GET", StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }

            var path = parts[1];
            if (path.Length == 0 || path[0] != '/')
            {
                return null;
            }

            var queryIndex = path.IndexOf('?');
            return queryIndex >= 0 ? path[..queryIndex] : path;
        }

        return null;
    }

    private static int FindHeaderEnd(ReadOnlySpan<byte> data)
    {
        for (var index = 0; index + 3 < data.Length; index++)
        {
            if (data[index] == (byte)'\r' &&
                data[index + 1] == (byte)'\n' &&
                data[index + 2] == (byte)'\r' &&
                data[index + 3] == (byte)'\n')
            {
                return index;
            }
        }

        return -1;
    }

    private static byte[] Ok(string contentType, byte[] body) =>
        BuildResponse(200, "OK", contentType, body);

    private static byte[] NotFound() =>
        BuildResponse(404, "Not Found", "text/plain; charset=utf-8", Encoding.UTF8.GetBytes("Resource not found"));

    private static byte[] BuildResponse(int status, string reason, string contentType, byte[] body)
    {
        var header = Encoding.ASCII.GetBytes(
            $"HTTP/1.1 {status} {reason}\r\n" +
            $"Content-Type: {contentType}\r\n" +
            $"Content-Length: {body.Length}\r\n" +
            "Cache-Control: no-store\r\n" +
            "Connection: close\r\n\r\n");
        var response = new byte[header.Length + body.Length];
        header.CopyTo(response, 0);
        body.CopyTo(response, header.Length);
        return response;
    }
}
