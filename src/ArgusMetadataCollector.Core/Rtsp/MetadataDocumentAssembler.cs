namespace RMTecnologia.ArgusMetadataCollector.Core.Rtsp;

/// <summary>
/// Remonta documentos XML do track de metadados ONVIF a partir de pacotes RTP.
/// </summary>
/// <remarks>
/// O último pacote de cada documento tem o bit marker. Após uma lacuna de sequência não é possível
/// saber onde o próximo documento começa, então os fragmentos são descartados até o próximo marker
/// e a perda é contabilizada.
/// </remarks>
public sealed class MetadataDocumentAssembler
{
    private readonly int _maxDocumentBytes;
    private readonly MemoryStream _buffer = new();
    private ushort? _lastSequence;
    private bool _discarding;

    public MetadataDocumentAssembler(int maxDocumentBytes)
    {
        _maxDocumentBytes = maxDocumentBytes;
    }

    /// <summary>Lacunas de sequência RTP observadas.</summary>
    public long SequenceGaps { get; private set; }

    /// <summary>Documentos descartados (incompletos ou acima do limite).</summary>
    public long DiscardedDocuments { get; private set; }

    /// <summary>Adiciona um pacote; retorna o documento quando completo.</summary>
    public byte[]? Append(RtpPacket packet)
    {
        if (_lastSequence is { } last && packet.SequenceNumber != (ushort)(last + 1))
        {
            SequenceGaps++;
            DiscardedDocuments++;
            _buffer.SetLength(0);
            _discarding = true;
        }
        _lastSequence = packet.SequenceNumber;

        if (_discarding)
        {
            if (packet.Marker)
                _discarding = false;
            return null;
        }

        _buffer.Write(packet.Payload.Span);

        if (_buffer.Length > _maxDocumentBytes)
        {
            DiscardedDocuments++;
            _buffer.SetLength(0);
            _discarding = !packet.Marker;
            return null;
        }

        if (!packet.Marker)
            return null;

        var document = _buffer.ToArray();
        _buffer.SetLength(0);
        return document.Length == 0 ? null : document;
    }
}
