namespace RMTecnologia.ArgusMetadataCollector.Core.Rtsp;

/// <summary>Resposta (ou requisição enviada pela câmera) RTSP.</summary>
public sealed class RtspMessage
{
    public required string StartLine { get; init; }
    public bool IsResponse { get; init; }
    public int StatusCode { get; init; }
    public string ReasonPhrase { get; init; } = string.Empty;
    public IReadOnlyList<KeyValuePair<string, string>> Headers { get; init; } = Array.Empty<KeyValuePair<string, string>>();
    public byte[] Body { get; init; } = Array.Empty<byte>();

    public string? GetHeader(string name) =>
        Headers.FirstOrDefault(h => string.Equals(h.Key, name, StringComparison.OrdinalIgnoreCase)).Value;

    public IEnumerable<string> GetHeaders(string name) =>
        Headers.Where(h => string.Equals(h.Key, name, StringComparison.OrdinalIgnoreCase)).Select(h => h.Value);

    public int? CSeq => int.TryParse(GetHeader("CSeq"), out var value) ? value : null;
}

/// <summary>Bloco RTP/RTCP intercalado na conexão TCP ($ + canal + tamanho).</summary>
public readonly record struct InterleavedFrame(byte Channel, byte[] Payload);
