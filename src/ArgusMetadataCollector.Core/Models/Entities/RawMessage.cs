namespace RMTecnologia.ArgusMetadataCollector.Core.Models.Entities;

/// <summary>Mensagem de aplicação original, armazenada byte a byte.</summary>
/// <remarks>
/// Na captura, corresponde a um documento XML remontado do track de metadados.
/// Na importação, corresponde ao arquivo inteiro. O payload nunca é reserializado.
/// </remarks>
public class RawMessage
{
    public long Id { get; set; }
    public MessageOrigin Origin { get; set; }

    public int? CameraId { get; set; }
    public Camera? Camera { get; set; }
    public int? CaptureSessionId { get; set; }
    public CaptureSession? CaptureSession { get; set; }
    public long? ConnectionSegmentId { get; set; }
    public ConnectionSegment? ConnectionSegment { get; set; }
    public int? ImportedFileId { get; set; }
    public ImportedFile? ImportedFile { get; set; }

    /// <summary>Horário de recebimento no coletor (ou de importação). Base da retenção.</summary>
    public DateTime ReceivedAtUtc { get; set; }

    /// <summary>Falso em importações: o horário real de captura é desconhecido.</summary>
    public bool CaptureTimeKnown { get; set; }

    public string Format { get; set; } = string.Empty;
    public byte[] Payload { get; set; } = Array.Empty<byte>();
    public long PayloadSize { get; set; }
    public string PayloadSha256 { get; set; } = string.Empty;

    public ParseStatus ParseStatus { get; set; }
    public string? ParseError { get; set; }
    public DateTime? ParsedAtUtc { get; set; }
    public string? ParserVersion { get; set; }

    public List<MetadataEvent> Events { get; set; } = new();
}
