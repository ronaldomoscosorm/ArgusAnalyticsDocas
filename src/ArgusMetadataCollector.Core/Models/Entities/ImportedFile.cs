namespace RMTecnologia.ArgusMetadataCollector.Core.Models.Entities;

/// <summary>Arquivo importado (ex.: XML do AXIS Metadata Monitor).</summary>
public class ImportedFile
{
    public int Id { get; set; }
    public string FileName { get; set; } = string.Empty;
    public string Sha256 { get; set; } = string.Empty;
    public long SizeBytes { get; set; }
    public DateTime ImportedAtUtc { get; set; }
    public int? CameraId { get; set; }
    public Camera? Camera { get; set; }
}
