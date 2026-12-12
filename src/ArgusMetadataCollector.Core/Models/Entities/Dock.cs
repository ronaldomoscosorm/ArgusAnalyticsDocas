namespace RMTecnologia.ArgusMetadataCollector.Core.Models.Entities;

/// <summary>Situação operacional de uma doca. Sem registro, a doca é considerada ativa.</summary>
/// <remarks>
/// Desativar não apaga nem deixa de gravar eventos e permanências: a doca só deixa de gerar alertas e aparece como desativada
/// nos painéis.
/// </remarks>
public class Dock
{
    /// <summary>Código da doca em maiúsculas, como nos vínculos (ex.: D01).</summary>
    public string Code { get; set; } = string.Empty;

    public bool Enabled { get; set; } = true;

    public DateTime UpdatedAtUtc { get; set; }
}
