using System.Collections.Concurrent;
using System.Globalization;
using System.Net.Sockets;
using System.Text;
using Microsoft.Extensions.Logging;

namespace RMTecnologia.ArgusMetadataCollector.Core.Rtsp;

/// <inheritdoc />
/// <remarks>
/// Implementa apenas o necessário para o track de metadados: OPTIONS, DESCRIBE, SETUP com
/// RTP intercalado sobre TCP, PLAY, keepalive (GET_PARAMETER ou OPTIONS) e TEARDOWN.
/// Uma única tarefa lê o socket e separa respostas RTSP, RTP e RTCP.
/// </remarks>
public sealed class RtspMetadataClient : IRtspMetadataClient
{
    private static readonly TimeSpan MinKeepAlive = TimeSpan.FromSeconds(5);

    private readonly RtspClientOptions _options;
    private readonly ILogger _logger;
    private readonly TimeProvider _time;

    public RtspMetadataClient(RtspClientOptions options, ILogger logger, TimeProvider? time = null)
    {
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _time = time ?? TimeProvider.System;
    }

    /// <inheritdoc />
    public async Task<RtspProbeResult> ProbeAsync(CancellationToken cancellationToken)
    {
        await using var connection = await Connection.OpenAsync(_options, _logger, cancellationToken);
        var methods = await connection.OptionsAsync(cancellationToken);
        var (sdp, _) = await connection.DescribeAsync(cancellationToken);
        var tracks = SdpParser.ParseTracks(sdp);
        return new RtspProbeResult(tracks, SdpParser.FindMetadataTrack(sdp), methods);
    }

    /// <inheritdoc />
    public async Task RunAsync(IRtspMetadataObserver observer, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(observer);

        await using var connection = await Connection.OpenAsync(_options, _logger, cancellationToken);
        var assembler = new MetadataDocumentAssembler(_options.MaxDocumentBytes);
        var rtpChannel = 0;

        connection.FrameReceived = frame =>
        {
            if (frame.Channel != rtpChannel || !RtpPacket.TryParse(frame.Payload, out var packet))
                return;

            var discardedBefore = assembler.DiscardedDocuments;
            var document = assembler.Append(packet);
            if (assembler.DiscardedDocuments != discardedBefore)
                observer.OnDocumentsDiscarded(assembler.DiscardedDocuments);
            if (document is not null)
                observer.OnDocument(document, _time.GetUtcNow().UtcDateTime);
        };

        var methods = await connection.OptionsAsync(cancellationToken);
        var (sdp, baseUri) = await connection.DescribeAsync(cancellationToken);
        var track = SdpParser.FindMetadataTrack(sdp)
            ?? throw new RtspException(RtspFailureKind.NotSupported,
                "O SDP não contém track de metadados (vnd.onvif.metadata). Verifique os parâmetros event/analytics da URL.");

        var controlUri = SdpParser.ResolveControl(baseUri, track.Control);
        var setup = await connection.SendAsync("SETUP", controlUri,
            new[] { new KeyValuePair<string, string>("Transport", "RTP/AVP/TCP;unicast;interleaved=0-1") }, cancellationToken);

        var (sessionId, timeout) = ParseSession(setup.GetHeader("Session"));
        rtpChannel = ParseInterleavedChannel(setup.GetHeader("Transport")) ?? 0;
        connection.SessionId = sessionId;

        await observer.OnSessionEstablishedAsync(new RtspPlayInfo(sessionId, timeout, controlUri, rtpChannel), cancellationToken);

        await connection.SendAsync("PLAY", baseUri,
            new[] { new KeyValuePair<string, string>("Range", "npt=0.000-") }, cancellationToken);

        _logger.LogInformation("RTSP em reprodução: sessão {SessionId}, timeout {Timeout}s, canal {Channel}",
            sessionId, timeout.TotalSeconds, rtpChannel);

        var keepAliveMethod = methods.Contains("GET_PARAMETER", StringComparer.OrdinalIgnoreCase) ? "GET_PARAMETER" : "OPTIONS";
        var interval = _options.KeepAliveInterval ?? TimeSpan.FromTicks(Math.Max(MinKeepAlive.Ticks, timeout.Ticks / 2));

        try
        {
            while (true)
            {
                var delay = Task.Delay(interval, _time, cancellationToken);
                var finished = await Task.WhenAny(delay, connection.ReadLoop);
                if (finished == connection.ReadLoop)
                {
                    await connection.ReadLoop;
                    throw new RtspException(RtspFailureKind.Network, "Conexão encerrada pela câmera.");
                }
                await delay;

                await connection.SendAsync(keepAliveMethod, baseUri, Array.Empty<KeyValuePair<string, string>>(), cancellationToken);
                observer.OnSessionVerified(_time.GetUtcNow().UtcDateTime);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            await connection.TryTeardownAsync(baseUri);
        }
    }

    internal static (string SessionId, TimeSpan Timeout) ParseSession(string? header)
    {
        if (string.IsNullOrWhiteSpace(header))
            throw new RtspException(RtspFailureKind.Protocol, "Resposta ao SETUP sem cabeçalho Session.");

        var parts = header.Split(';');
        var timeout = TimeSpan.FromSeconds(60);
        foreach (var part in parts.Skip(1))
        {
            var kv = part.Split('=', 2);
            if (kv.Length == 2 && kv[0].Trim().Equals("timeout", StringComparison.OrdinalIgnoreCase)
                && int.TryParse(kv[1].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var seconds) && seconds > 0)
                timeout = TimeSpan.FromSeconds(seconds);
        }
        return (parts[0].Trim(), timeout);
    }

    internal static int? ParseInterleavedChannel(string? transport)
    {
        if (transport is null)
            return null;
        foreach (var part in transport.Split(';'))
        {
            var kv = part.Split('=', 2);
            if (kv.Length == 2 && kv[0].Trim().Equals("interleaved", StringComparison.OrdinalIgnoreCase)
                && int.TryParse(kv[1].Split('-')[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out var channel))
                return channel;
        }
        return null;
    }

    /// <summary>Conexão TCP com leitura contínua e correlação de respostas por CSeq.</summary>
    private sealed class Connection : IAsyncDisposable
    {
        private readonly RtspClientOptions _options;
        private readonly ILogger _logger;
        private readonly TcpClient _tcp;
        private readonly NetworkStream _stream;
        private readonly RtspAuthenticator? _authenticator;
        private readonly SemaphoreSlim _writeLock = new(1, 1);
        private readonly ConcurrentDictionary<int, TaskCompletionSource<RtspMessage>> _pending = new();
        private readonly CancellationTokenSource _readCts = new();
        private int _cseq;

        private Connection(RtspClientOptions options, ILogger logger, TcpClient tcp)
        {
            _options = options;
            _logger = logger;
            _tcp = tcp;
            _stream = tcp.GetStream();
            if (!string.IsNullOrEmpty(options.UserName))
                _authenticator = new RtspAuthenticator(options.UserName, options.Password ?? string.Empty, options.AllowBasicAuthentication);
            ReadLoop = Task.Run(() => ReadLoopAsync(_readCts.Token));
        }

        public Task ReadLoop { get; }
        public Action<InterleavedFrame>? FrameReceived { get; set; }
        public string? SessionId { get; set; }

        public static async Task<Connection> OpenAsync(RtspClientOptions options, ILogger logger, CancellationToken cancellationToken)
        {
            var tcp = new TcpClient { NoDelay = true };
            using var connectCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            connectCts.CancelAfter(options.ConnectTimeout);
            try
            {
                await tcp.ConnectAsync(options.Uri.Host, options.Uri.IsDefaultPort || options.Uri.Port < 0 ? 554 : options.Uri.Port, connectCts.Token);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                tcp.Dispose();
                throw new RtspException(RtspFailureKind.Network,
                    $"Tempo esgotado ao conectar em {options.Uri.Host}:{options.Uri.Port}.");
            }
            catch (SocketException ex)
            {
                tcp.Dispose();
                throw new RtspException(RtspFailureKind.Network,
                    $"Falha de rede ao conectar em {options.Uri.Host}:{options.Uri.Port}: {ex.SocketErrorCode}.", innerException: ex);
            }
            catch
            {
                tcp.Dispose();
                throw;
            }

            return new Connection(options, logger, tcp);
        }

        public async Task<IReadOnlyList<string>> OptionsAsync(CancellationToken cancellationToken)
        {
            var response = await SendAsync("OPTIONS", _options.Uri.AbsoluteUri, Array.Empty<KeyValuePair<string, string>>(), cancellationToken);
            return (response.GetHeader("Public") ?? string.Empty)
                .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        }

        public async Task<(string Sdp, string BaseUri)> DescribeAsync(CancellationToken cancellationToken)
        {
            var uri = _options.Uri.AbsoluteUri;
            var response = await SendAsync("DESCRIBE", uri,
                new[] { new KeyValuePair<string, string>("Accept", "application/sdp") }, cancellationToken);
            var baseUri = response.GetHeader("Content-Base") ?? response.GetHeader("Content-Location") ?? uri;
            return (Encoding.UTF8.GetString(response.Body), baseUri);
        }

        public async Task<RtspMessage> SendAsync(string method, string uri, IReadOnlyList<KeyValuePair<string, string>> headers, CancellationToken cancellationToken)
        {
            var response = await SendOnceAsync(method, uri, headers, cancellationToken);

            if (response.StatusCode == 401 && _authenticator is not null)
            {
                var hadChallenge = _authenticator.HasChallenge;
                if (_authenticator.AcceptChallenge(response.GetHeaders("WWW-Authenticate"), out var stale) && (!hadChallenge || stale))
                    response = await SendOnceAsync(method, uri, headers, cancellationToken);
            }

            if (response.StatusCode is >= 200 and < 300)
                return response;

            var kind = response.StatusCode switch
            {
                401 or 403 => RtspFailureKind.Authentication,
                404 or 415 or 451 or 454 or 455 or 459 or 461 => RtspFailureKind.NotSupported,
                _ => RtspFailureKind.Protocol
            };
            var message = response.StatusCode == 401 && _authenticator is null
                ? "A câmera exige autenticação e nenhuma credencial foi cadastrada."
                : response.StatusCode is 401 or 403
                    ? $"Credenciais rejeitadas pela câmera ({response.StatusCode})."
                    : $"{method} recusado pela câmera: {response.StatusCode} {response.ReasonPhrase}.";
            throw new RtspException(kind, message, response.StatusCode);
        }

        private async Task<RtspMessage> SendOnceAsync(string method, string uri, IReadOnlyList<KeyValuePair<string, string>> headers, CancellationToken cancellationToken)
        {
            var cseq = Interlocked.Increment(ref _cseq);
            var completion = new TaskCompletionSource<RtspMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
            _pending[cseq] = completion;

            var request = new StringBuilder();
            request.Append(CultureInfo.InvariantCulture, $"{method} {uri} RTSP/1.0\r\nCSeq: {cseq}\r\nUser-Agent: {_options.UserAgent}\r\n");
            if (SessionId is not null)
                request.Append(CultureInfo.InvariantCulture, $"Session: {SessionId}\r\n");
            var authorization = _authenticator?.CreateHeader(method, uri);
            if (authorization is not null)
                request.Append("Authorization: ").Append(authorization).Append("\r\n");
            foreach (var header in headers)
                request.Append(header.Key).Append(": ").Append(header.Value).Append("\r\n");
            request.Append("\r\n");

            var bytes = Encoding.ASCII.GetBytes(request.ToString());
            await _writeLock.WaitAsync(cancellationToken);
            try
            {
                await _stream.WriteAsync(bytes, cancellationToken);
            }
            catch (IOException ex)
            {
                _pending.TryRemove(cseq, out _);
                throw new RtspException(RtspFailureKind.Network, "Falha ao enviar requisição RTSP.", innerException: ex);
            }
            finally
            {
                _writeLock.Release();
            }

            _logger.LogDebug("RTSP {Method} {Uri} CSeq {CSeq}", method, uri, cseq);

            try
            {
                return await completion.Task.WaitAsync(_options.ResponseTimeout, cancellationToken);
            }
            catch (TimeoutException)
            {
                throw new RtspException(RtspFailureKind.Timeout, $"Sem resposta da câmera para {method} em {_options.ResponseTimeout.TotalSeconds:0}s.");
            }
            finally
            {
                _pending.TryRemove(cseq, out _);
            }
        }

        public async Task TryTeardownAsync(string uri)
        {
            if (SessionId is null || ReadLoop.IsCompleted)
                return;
            try
            {
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(3));
                await SendOnceAsync("TEARDOWN", uri, Array.Empty<KeyValuePair<string, string>>(), cts.Token);
            }
            catch (Exception ex) when (ex is RtspException or OperationCanceledException or IOException)
            {
                _logger.LogDebug(ex, "TEARDOWN não confirmado");
            }
        }

        private async Task ReadLoopAsync(CancellationToken cancellationToken)
        {
            var reader = new RtspFrameReader(_stream);
            try
            {
                while (true)
                {
                    var item = await reader.ReadAsync(cancellationToken);
                    switch (item)
                    {
                        case InterleavedFrame frame:
                            FrameReceived?.Invoke(frame);
                            break;
                        case RtspMessage { IsResponse: true } response when response.CSeq is { } cseq:
                            if (_pending.TryGetValue(cseq, out var completion))
                                completion.TrySetResult(response);
                            break;
                        case RtspMessage request:
                            _logger.LogDebug("Mensagem RTSP da câmera ignorada: {StartLine}", request.StartLine);
                            break;
                    }
                }
            }
            catch (Exception ex)
            {
                var failure = ex switch
                {
                    RtspException rtsp => rtsp,
                    OperationCanceledException => new RtspException(RtspFailureKind.Network, "Leitura cancelada."),
                    IOException or SocketException or ObjectDisposedException =>
                        new RtspException(RtspFailureKind.Network, "Conexão com a câmera perdida.", innerException: ex),
                    _ => new RtspException(RtspFailureKind.Protocol, "Erro ao ler fluxo RTSP.", innerException: ex)
                };
                foreach (var pending in _pending.Values)
                    pending.TrySetException(failure);
                if (ex is not OperationCanceledException)
                    throw failure;
            }
        }

        public async ValueTask DisposeAsync()
        {
            _readCts.Cancel();
            _tcp.Dispose();
            try { await ReadLoop; } catch { }
            _readCts.Dispose();
            _writeLock.Dispose();
        }
    }
}

/// <inheritdoc />
public sealed class RtspClientFactory : IRtspClientFactory
{
    private readonly ILoggerFactory _loggerFactory;
    private readonly TimeProvider _time;

    public RtspClientFactory(ILoggerFactory loggerFactory, TimeProvider time)
    {
        _loggerFactory = loggerFactory ?? throw new ArgumentNullException(nameof(loggerFactory));
        _time = time ?? throw new ArgumentNullException(nameof(time));
    }

    /// <inheritdoc />
    public IRtspMetadataClient Create(RtspClientOptions options) =>
        new RtspMetadataClient(options, _loggerFactory.CreateLogger<RtspMetadataClient>(), _time);
}
