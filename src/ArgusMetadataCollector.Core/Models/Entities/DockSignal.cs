namespace RMTecnologia.ArgusMetadataCollector.Core.Models.Entities;

/// <summary>Sinalizador luminoso de uma doca (ex.: Axis D4200-VE), que mostra a cor da faixa atual.</summary>
/// <remarks>O aparelho é cadastrado em Câmeras, que guarda endereço, credencial e certificado.</remarks>
public class DockSignal
{
    public int Id { get; set; }

    /// <summary>Código da doca, em maiúsculas.</summary>
    public string DockCode { get; set; } = string.Empty;

    /// <summary>Aparelho cadastrado em Câmeras.</summary>
    public int CameraId { get; set; }

    public bool Enabled { get; set; }

    /// <summary>Perfil da doca livre.</summary>
    public string FreeProfile { get; set; } = "Verde fixo";

    /// <summary>Perfil sem dados confiáveis da doca (coleta parada ou interrompida). Nulo = apagar.</summary>
    public string? NoDataProfile { get; set; } = "Verde fixo";

    /// <summary>Perfil por faixa de <c>DockStays:Levels</c>, em JSON. Faixa ausente usa "&lt;faixa&gt; fixo".</summary>
    public string LevelProfiles { get; set; } = "{}";

    /// <summary>Perfil iniciado pelo coletor no aparelho; nulo = nenhum.</summary>
    public string? AppliedProfile { get; set; }

    public DateTime? AppliedAtUtc { get; set; }
    public DateTime UpdatedAtUtc { get; set; }
}
