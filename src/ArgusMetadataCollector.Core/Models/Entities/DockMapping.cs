namespace RMTecnologia.ArgusMetadataCollector.Core.Models.Entities;

/// <summary>Vínculo cadastrado pelo usuário entre cenário da câmera e doca, com vigência.</summary>
public class DockMapping
{
    public int Id { get; set; }
    public int CameraId { get; set; }
    public Camera? Camera { get; set; }
    public string ScenarioKey { get; set; } = string.Empty;
    public string DockCode { get; set; } = string.Empty;
    public DateTime ValidFromUtc { get; set; }
    public DateTime? ValidToUtc { get; set; }
}
