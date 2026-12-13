using RMTecnologia.ArgusMetadataCollector.Core.Analytics;
using RMTecnologia.ArgusMetadataCollector.Core.Overlay;

namespace RMTecnologia.ArgusMetadataCollector.Api.Models;

/// <summary>Configuração geral do overlay.</summary>
public sealed class UpdateOverlayRequest
{
    /// <summary>Liga a escrita nas câmeras. Desligar remove os textos criados pelo coletor.</summary>
    public bool Enabled { get; set; }

    /// <summary>Horário de Brasília em que a contagem recomeça (HH:mm).</summary>
    public string ResetTime { get; set; } = "00:00";
}

/// <summary>Texto e aparência de um overlay.</summary>
public class OverlayOptionsRequest
{
    /// <summary>Texto livre, com até 500 caracteres. Campos opcionais: {entradas}, {saidas}, {total}, {alarme:DOCA} e {tempo:DOCA}.</summary>
    public string Template { get; set; } = string.Empty;

    /// <summary>topLeft, top, topRight, bottomLeft, bottom ou bottomRight.</summary>
    public string Position { get; set; } = "topLeft";

    /// <summary>Tamanho da fonte (8 a 200); vazio = padrão da câmera.</summary>
    public int? FontSize { get; set; }

    /// <summary>black, white, red, transparent ou semiTransparent.</summary>
    public string TextColor { get; set; } = "white";

    /// <summary>Mesmas opções de <see cref="TextColor"/>.</summary>
    public string BackgroundColor { get; set; } = "semiTransparent";

    /// <summary>Primeiro slot de texto dinâmico (1 a 16). Cada campo diferente do texto usa um, em sequência.</summary>
    public int FirstSlot { get; set; } = 1;

    internal OverlayOptions ToOptions(bool enabled) => new(enabled, Template, Position, FontSize, TextColor, BackgroundColor, FirstSlot);
}

/// <summary>Overlay de uma câmera e regras contadas.</summary>
public sealed class UpdateCameraOverlayRequest : OverlayOptionsRequest
{
    /// <summary>Exibe o texto no vídeo desta câmera. Desligado, as regras continuam somadas no resumo.</summary>
    public bool Enabled { get; set; }

    /// <summary>Regras de cruzamento de linha contadas; obrigatórias só quando o texto exibe a contagem.</summary>
    public List<CounterRuleRequest> Counters { get; set; } = new();
}

/// <summary>Regra de cruzamento de linha contada.</summary>
public sealed class CounterRuleRequest
{
    /// <summary>Canal do Object Analytics.</summary>
    public int Device { get; set; } = 1;

    /// <summary>Número do cenário.</summary>
    public string ScenarioKey { get; set; } = string.Empty;

    /// <summary>In (entrada) ou Out (saída).</summary>
    public CountingDirection Direction { get; set; }
}

/// <summary>Câmera que exibe o resumo do site.</summary>
public sealed class UpdateSummaryOverlayRequest : OverlayOptionsRequest
{
    /// <summary>Câmera escolhida; vazio = nenhuma.</summary>
    public int? CameraId { get; set; }
}
