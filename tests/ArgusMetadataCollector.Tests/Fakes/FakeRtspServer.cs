using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using RMTecnologia.ArgusMetadataCollector.Core.Rtsp;

namespace RMTecnologia.ArgusMetadataCollector.Tests.Fakes;

/// <summary>
/// Servidor RTSP mínimo que imita a Axis: Digest com qop=auth, SDP com track ONVIF,
/// RTP intercalado fragmentado e queda de conexão programada.
/// </summary>
internal sealed class FakeRtspServer : IAsyncDisposable
{
    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    private readonly CancellationTokenSource _cts = new();
    private readonly List<Task> _handlers = new();
    private readonly Task _accept;

    public FakeRtspServer()
    {
        _listener.Start();
        _accept = AcceptLoopAsync();
    }

    public string UserName { get; init; } = "root";
    public string Password { get; init; } = "s3cret";
    public bool IncludeMetadataTrack { get; init; } = true;
    public int SessionTimeoutSeconds { get; init; } = 60;
    public int MaxRtpPayload { get; init; } = 50;

    /// <summary>Documentos enviados após PLAY, por índice de conexão (0 = primeira).</summary>
    public Func<int, IReadOnlyList<byte[]>> DocumentsFor { get; init; } = _ => Array.Empty<byte[]>();

    /// <summary>As primeiras N conexões são derrubadas após enviar os documentos.</summary>
    public int DropFirstConnections { get; init; }

    public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;
    public int Connections;
    public int KeepAlives;
    public int Teardowns;
    public int DocumentsSent;
    public ConcurrentQueue<string> AuthorizationHeaders { get; } = new();

    private async Task AcceptLoopAsync()
    {
        try
        {
            while (!_cts.IsCancellationRequested)
            {
                var client = await _listener.AcceptTcpClientAsync(_cts.Token);
                var index = Interlocked.Increment(ref Connections) - 1;
                lock (_handlers)
                    _handlers.Add(Task.Run(() => HandleAsync(client, index)));
            }
        }
        catch (Exception) when (_cts.IsCancellationRequested)
        {
        }
    }

    private async Task HandleAsync(TcpClient client, int index)
    {
        using var owned = client;
        var stream = client.GetStream();
        var writeLock = new SemaphoreSlim(1, 1);
        var sequence = (ushort)(1000 * (index + 1));

        async Task WriteAsync(byte[] data)
        {
            await writeLock.WaitAsync();
            try { await stream.WriteAsync(data); }
            finally { writeLock.Release(); }
        }

        try
        {
            while (!_cts.IsCancellationRequested)
            {
                var request = await ReadRequestAsync(stream, _cts.Token);
                if (request is null)
                    return;

                var (method, uri, headers) = request.Value;
                var cseq = headers.GetValueOrDefault("CSeq", "0");
                var auth = headers.GetValueOrDefault("Authorization");
                if (auth is not null)
                    AuthorizationHeaders.Enqueue(auth);

                if (method is "DESCRIBE" or "SETUP" or "PLAY" && !IsAuthorized(method, auth))
                {
                    await WriteAsync(Response(cseq, "401 Unauthorized",
                        "WWW-Authenticate: Digest realm=\"AXIS_TEST\", nonce=\"abc123\", algorithm=MD5, qop=\"auth\"\r\n"));
                    continue;
                }

                switch (method)
                {
                    case "OPTIONS":
                        await WriteAsync(Response(cseq, "200 OK", "Public: OPTIONS, DESCRIBE, SETUP, PLAY, GET_PARAMETER, TEARDOWN\r\n"));
                        break;
                    case "DESCRIBE":
                        var sdp = "v=0\r\no=- 1 1 IN IP4 127.0.0.1\r\ns=fake\r\nt=0 0\r\na=control:*\r\n" +
                                  "m=video 0 RTP/AVP 96\r\na=rtpmap:96 H264/90000\r\na=control:trackID=1\r\n" +
                                  (IncludeMetadataTrack ? "m=application 0 RTP/AVP 98\r\na=rtpmap:98 vnd.onvif.metadata/90000\r\na=control:trackID=2\r\n" : "");
                        var body = Encoding.ASCII.GetBytes(sdp);
                        await WriteAsync(Concat(Response(cseq, "200 OK",
                            $"Content-Base: rtsp://127.0.0.1:{Port}/axis-media/media.amp/\r\nContent-Type: application/sdp\r\nContent-Length: {body.Length}\r\n"), body));
                        break;
                    case "SETUP":
                        await WriteAsync(Response(cseq, "200 OK",
                            $"Session: 77{index};timeout={SessionTimeoutSeconds}\r\nTransport: RTP/AVP/TCP;unicast;interleaved=0-1\r\n"));
                        break;
                    case "PLAY":
                        await WriteAsync(Response(cseq, "200 OK", $"Session: 77{index}\r\n"));
                        _ = Task.Run(async () =>
                        {
                            await WriteAsync(new byte[] { (byte)'$', 1, 0, 8, 0x80, 200, 0, 1, 0, 0, 0, 0 });
                            foreach (var document in DocumentsFor(index))
                            {
                                for (var offset = 0; offset < document.Length; offset += MaxRtpPayload)
                                {
                                    var length = Math.Min(MaxRtpPayload, document.Length - offset);
                                    var marker = offset + length >= document.Length;
                                    await WriteAsync(RtpFrame(sequence++, marker, document.AsSpan(offset, length)));
                                }
                                Interlocked.Increment(ref DocumentsSent);
                            }
                            if (index < DropFirstConnections)
                            {
                                await Task.Delay(100);
                                client.Client.Close();
                            }
                        });
                        break;
                    case "GET_PARAMETER":
                        Interlocked.Increment(ref KeepAlives);
                        await WriteAsync(Response(cseq, "200 OK", $"Session: 77{index}\r\n"));
                        break;
                    case "TEARDOWN":
                        Interlocked.Increment(ref Teardowns);
                        await WriteAsync(Response(cseq, "200 OK", ""));
                        return;
                    default:
                        await WriteAsync(Response(cseq, "501 Not Implemented", ""));
                        break;
                }
            }
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or SocketException or OperationCanceledException)
        {
        }
    }

    private bool IsAuthorized(string method, string? header)
    {
        if (header is null || !header.StartsWith("Digest ", StringComparison.Ordinal))
            return false;
        var p = RtspAuthenticator.ParseParameters(header["Digest ".Length..]);
        static string Md5(string s) => Convert.ToHexString(MD5.HashData(Encoding.UTF8.GetBytes(s))).ToLowerInvariant();
        var ha1 = Md5($"{p.GetValueOrDefault("username")}:AXIS_TEST:{Password}");
        var ha2 = Md5($"{method}:{p.GetValueOrDefault("uri")}");
        var expected = Md5($"{ha1}:abc123:{p.GetValueOrDefault("nc")}:{p.GetValueOrDefault("cnonce")}:auth:{ha2}");
        return p.GetValueOrDefault("username") == UserName && p.GetValueOrDefault("response") == expected;
    }

    private static byte[] RtpFrame(ushort sequence, bool marker, ReadOnlySpan<byte> payload)
    {
        var frame = new byte[4 + 12 + payload.Length];
        var length = 12 + payload.Length;
        frame[0] = (byte)'$';
        frame[1] = 0;
        frame[2] = (byte)(length >> 8);
        frame[3] = (byte)length;
        frame[4] = 0x80;
        frame[5] = (byte)((marker ? 0x80 : 0) | 98);
        frame[6] = (byte)(sequence >> 8);
        frame[7] = (byte)sequence;
        payload.CopyTo(frame.AsSpan(16));
        return frame;
    }

    private static byte[] Response(string cseq, string status, string headers) =>
        Encoding.ASCII.GetBytes($"RTSP/1.0 {status}\r\nCSeq: {cseq}\r\n{headers}\r\n");

    private static byte[] Concat(byte[] a, byte[] b) => a.Concat(b).ToArray();

    private static async Task<(string Method, string Uri, Dictionary<string, string> Headers)?> ReadRequestAsync(Stream stream, CancellationToken ct)
    {
        var bytes = new List<byte>();
        var one = new byte[1];
        while (true)
        {
            var read = await stream.ReadAsync(one, ct);
            if (read == 0)
                return null;
            bytes.Add(one[0]);
            var n = bytes.Count;
            if (n >= 4 && bytes[n - 4] == '\r' && bytes[n - 3] == '\n' && bytes[n - 2] == '\r' && bytes[n - 1] == '\n')
                break;
        }

        var lines = Encoding.ASCII.GetString(bytes.ToArray()).Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
        var start = lines[0].Split(' ');
        var headers = lines.Skip(1).Select(l => l.Split(':', 2)).Where(p => p.Length == 2)
            .ToDictionary(p => p[0].Trim(), p => p[1].Trim(), StringComparer.OrdinalIgnoreCase);
        return (start[0], start[1], headers);
    }

    public async ValueTask DisposeAsync()
    {
        _cts.Cancel();
        _listener.Stop();
        try { await _accept; } catch { }
        Task[] handlers;
        lock (_handlers)
            handlers = _handlers.ToArray();
        await Task.WhenAll(handlers.Select(h => h.ContinueWith(_ => { })));
    }
}
