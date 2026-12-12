namespace RMTecnologia.ArgusMetadataCollector.Core.Models.Entities;

/// <summary>Período contínuo de conexão dentro de uma sessão.</summary>
public class ConnectionSegment
{
    public long Id { get; set; }
    public int CaptureSessionId { get; set; }
    public CaptureSession? CaptureSession { get; set; }
    public DateTime ConnectedAtUtc { get; set; }
    public DateTime? DisconnectedAtUtc { get; set; }
    public string? DisconnectReason { get; set; }
    public DateTime? LastVerifiedAtUtc { get; set; }
}
