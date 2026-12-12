namespace RMTecnologia.ArgusMetadataCollector.Core.Models.Entities;

/// <summary>Cópia datada e imutável da configuração do Object Analytics.</summary>
/// <remarks>Mudança de configuração gera nova linha; versões anteriores nunca são sobrescritas.</remarks>
public class ConfigurationSnapshot
{
    public int Id { get; set; }

    /// <summary>Nulo quando importado de arquivo sem câmera associada.</summary>
    public int? CameraId { get; set; }
    public Camera? Camera { get; set; }

    public string? ApiVersion { get; set; }

    /// <summary>Origem: método consultado na API ou nome do arquivo importado.</summary>
    public string Source { get; set; } = string.Empty;

    public DateTime CapturedAtUtc { get; set; }
    public string Sha256 { get; set; } = string.Empty;

    /// <summary>JSON original, sem reserialização.</summary>
    public string RawJson { get; set; } = string.Empty;
}
