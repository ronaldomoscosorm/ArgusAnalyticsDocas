using RMTecnologia.ArgusMetadataCollector.Core.Signals;

namespace RMTecnologia.ArgusMetadataCollector.Api.Models;

/// <summary>Sinalizador de uma doca.</summary>
public sealed class UpdateDockSignalRequest
{
    /// <summary>Aparelho (ex.: Axis D4200-VE) cadastrado em Câmeras, com credencial do perfil Operador.</summary>
    public int CameraId { get; set; }

    /// <summary>Ligado. Desligado, o coletor apaga o perfil que acendeu.</summary>
    public bool Enabled { get; set; }

    /// <summary>Perfil da doca livre, como cadastrado no aparelho.</summary>
    public string FreeProfile { get; set; } = "Verde fixo";

    /// <summary>Perfil sem dados confiáveis (coleta parada ou interrompida); vazio = apagar.</summary>
    public string? NoDataProfile { get; set; } = "Verde fixo";

    /// <summary>Perfil por faixa (Amarelo, Laranja…); faixa ausente usa "&lt;faixa&gt; fixo".</summary>
    public Dictionary<string, string> LevelProfiles { get; set; } = new();

    internal SignalOptions ToOptions() => new(CameraId, Enabled, FreeProfile, NoDataProfile, LevelProfiles);
}
