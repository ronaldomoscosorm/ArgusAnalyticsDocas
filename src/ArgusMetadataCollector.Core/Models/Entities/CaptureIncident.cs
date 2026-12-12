namespace RMTecnologia.ArgusMetadataCollector.Core.Models.Entities;

/// <summary>Interrupção ou falha observável durante a coleta.</summary>
public class CaptureIncident
{
    public long Id { get; set; }
    public int CaptureSessionId { get; set; }
    public CaptureSession? CaptureSession { get; set; }
    public long? ConnectionSegmentId { get; set; }
    public CaptureIncidentType Type { get; set; }
    public DateTime StartedAtUtc { get; set; }
    public DateTime? EndedAtUtc { get; set; }
    public string? Reason { get; set; }

    /// <summary>Registros afetados, quando conhecido.</summary>
    public long? AffectedRecords { get; set; }
}
