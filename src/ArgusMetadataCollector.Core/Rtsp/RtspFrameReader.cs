using System.Text;

namespace RMTecnologia.ArgusMetadataCollector.Core.Rtsp;

/// <summary>
/// Separa mensagens RTSP de blocos RTP/RTCP intercalados no mesmo fluxo TCP.
/// </summary>
/// <remarks>
/// Uma leitura de socket pode conter vários blocos ou parte de um; o leitor mantém buffer
/// próprio e nunca assume alinhamento entre leitura, pacote e documento.
/// </remarks>
public sealed class RtspFrameReader
{
    private const int MaxHeaderBytes = 64 * 1024;
    private const int MaxBodyBytes = 1024 * 1024;
    private static readonly byte[] HeaderTerminator = "\r\n\r\n"u8.ToArray();

    private readonly Stream _stream;
    private byte[] _buffer = new byte[128 * 1024];
    private int _start;
    private int _end;

    public RtspFrameReader(Stream stream)
    {
        _stream = stream ?? throw new ArgumentNullException(nameof(stream));
    }

    /// <summary>Lê o próximo item: <see cref="RtspMessage"/> ou <see cref="InterleavedFrame"/>.</summary>
    public async ValueTask<object> ReadAsync(CancellationToken cancellationToken)
    {
        await EnsureAsync(1, cancellationToken);

        if (_buffer[_start] == (byte)'$')
        {
            await EnsureAsync(4, cancellationToken);
            var channel = _buffer[_start + 1];
            var length = (_buffer[_start + 2] << 8) | _buffer[_start + 3];
            await EnsureAsync(4 + length, cancellationToken);
            var payload = _buffer.AsSpan(_start + 4, length).ToArray();
            _start += 4 + length;
            return new InterleavedFrame(channel, payload);
        }

        int headerLength;
        while ((headerLength = _buffer.AsSpan(_start, _end - _start).IndexOf(HeaderTerminator)) < 0)
        {
            if (_end - _start >= MaxHeaderBytes)
                throw new RtspException(RtspFailureKind.Protocol, "Cabeçalho RTSP excede o limite ou fluxo dessincronizado.");
            await FillAsync(cancellationToken);
        }

        var headerText = Encoding.ASCII.GetString(_buffer, _start, headerLength);
        _start += headerLength + HeaderTerminator.Length;

        var message = ParseHeader(headerText);
        var contentLength = int.TryParse(message.GetHeader("Content-Length"), out var cl) ? cl : 0;
        if (contentLength is < 0 or > MaxBodyBytes)
            throw new RtspException(RtspFailureKind.Protocol, $"Content-Length inválido: {contentLength}.");

        if (contentLength == 0)
            return message;

        await EnsureAsync(contentLength, cancellationToken);
        var body = _buffer.AsSpan(_start, contentLength).ToArray();
        _start += contentLength;

        return new RtspMessage
        {
            StartLine = message.StartLine,
            IsResponse = message.IsResponse,
            StatusCode = message.StatusCode,
            ReasonPhrase = message.ReasonPhrase,
            Headers = message.Headers,
            Body = body
        };
    }

    private static RtspMessage ParseHeader(string text)
    {
        var lines = text.Split("\r\n");
        var startLine = lines[0];
        var headers = new List<KeyValuePair<string, string>>();
        foreach (var line in lines.Skip(1))
        {
            var colon = line.IndexOf(':');
            if (colon > 0)
                headers.Add(new(line[..colon].Trim(), line[(colon + 1)..].Trim()));
        }

        if (startLine.StartsWith("RTSP/", StringComparison.Ordinal))
        {
            var parts = startLine.Split(' ', 3);
            if (parts.Length < 2 || !int.TryParse(parts[1], out var status))
                throw new RtspException(RtspFailureKind.Protocol, "Linha de status RTSP inválida.");

            return new RtspMessage
            {
                StartLine = startLine,
                IsResponse = true,
                StatusCode = status,
                ReasonPhrase = parts.Length > 2 ? parts[2] : string.Empty,
                Headers = headers
            };
        }

        if (startLine.Length == 0 || !char.IsAsciiLetterUpper(startLine[0]))
            throw new RtspException(RtspFailureKind.Protocol, "Fluxo RTSP dessincronizado.");

        return new RtspMessage { StartLine = startLine, Headers = headers };
    }

    private async ValueTask EnsureAsync(int count, CancellationToken cancellationToken)
    {
        if (count > _buffer.Length)
        {
            var bigger = new byte[count];
            Buffer.BlockCopy(_buffer, _start, bigger, 0, _end - _start);
            _end -= _start;
            _start = 0;
            _buffer = bigger;
        }

        while (_end - _start < count)
            await FillAsync(cancellationToken);
    }

    private async ValueTask FillAsync(CancellationToken cancellationToken)
    {
        if (_end == _buffer.Length)
        {
            if (_start == 0)
                throw new RtspException(RtspFailureKind.Protocol, "Buffer RTSP esgotado.");
            Buffer.BlockCopy(_buffer, _start, _buffer, 0, _end - _start);
            _end -= _start;
            _start = 0;
        }

        var read = await _stream.ReadAsync(_buffer.AsMemory(_end), cancellationToken);
        if (read == 0)
            throw new RtspException(RtspFailureKind.Network, "Conexão encerrada pela câmera.");
        _end += read;
    }
}
