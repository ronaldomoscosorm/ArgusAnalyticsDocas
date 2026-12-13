using RMTecnologia.ArgusMetadataCollector.Core.Analytics;

namespace RMTecnologia.ArgusMetadataCollector.Core.Models.Entities;

/// <summary>Configuração geral do overlay. Registro único; desligado por padrão.</summary>
public class OverlayConfiguration
{
    public int Id { get; set; }
    public bool Enabled { get; set; }

    /// <summary>Horário em que a contagem do dia recomeça, em minutos após 00:00 de Brasília.</summary>
    public int ResetMinutes { get; set; }

    /// <summary>Última vez que o usuário zerou a contagem; vale até o próximo reinício diário.</summary>
    public DateTime? ManualResetUtc { get; set; }

    public DateTime UpdatedAtUtc { get; set; }
}

/// <summary>Texto escrito pelo coletor no vídeo de uma câmera.</summary>
public class CameraOverlay
{
    public int Id { get; set; }
    public int CameraId { get; set; }
    public OverlayKind Kind { get; set; }
    public bool Enabled { get; set; }

    /// <summary>Texto livre, com os campos opcionais <c>{entradas}</c>, <c>{saidas}</c>, <c>{total}</c>, <c>{alarme:DOCA}</c> e <c>{tempo:DOCA}</c>.</summary>
    public string Template { get; set; } = string.Empty;

    public string Position { get; set; } = "topLeft";

    /// <summary>Nulo = tamanho padrão da câmera.</summary>
    public int? FontSize { get; set; }

    public string TextColor { get; set; } = "white";
    public string BackgroundColor { get; set; } = "semiTransparent";

    /// <summary>Primeiro slot de texto dinâmico (#D1 a #D16); cada campo diferente do texto usa um, em sequência.</summary>
    public int FirstSlot { get; set; }

    /// <summary>Identificador na câmera; pode mudar quando ela reinicia.</summary>
    public int? Identity { get; set; }

    /// <summary>Texto como a câmera o devolveu após a criação; reconhece o overlay do coletor. Nulo = nada criado.</summary>
    public string? AppliedText { get; set; }

    /// <summary>Aparência aplicada na câmera, em JSON.</summary>
    public string? AppliedLayout { get; set; }

    public DateTime UpdatedAtUtc { get; set; }
}

/// <summary>Regra de cruzamento de linha contada como entrada ou saída, com o acumulado do dia.</summary>
public class PeopleCounter
{
    public int Id { get; set; }
    public int CameraId { get; set; }
    public int Device { get; set; } = 1;
    public string ScenarioKey { get; set; } = string.Empty;
    public CountingDirection Direction { get; set; }

    /// <summary>Início do dia a que <see cref="PeriodCount"/> se refere; nulo = recalcular desde o início do dia atual.</summary>
    public DateTime? PeriodStartUtc { get; set; }
    public long PeriodCount { get; set; }

    public long LastEventId { get; set; }
    public long? LastTotal { get; set; }
    public DateTime? LastResetUtc { get; set; }
    public DateTime? LastCrossingUtc { get; set; }
}
