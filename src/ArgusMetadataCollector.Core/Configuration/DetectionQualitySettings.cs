namespace RMTecnologia.ArgusMetadataCollector.Core.Configuration;

/// <summary>Limites das checagens de qualidade da detecção das docas (seção <c>DetectionQuality</c>).</summary>
/// <remarks>São regras fixas sobre os eventos já gravados: não usam internet nem mudam permanências, cores ou alertas.</remarks>
public class DetectionQualitySettings
{
    /// <summary>Período padrão da análise, em horas (padrão 24).</summary>
    public int DefaultHours { get; set; } = 24;

    /// <summary>Parte do tempo ocupado com mais de um veículo contado na vaga que gera atenção, em % (padrão 1).</summary>
    public double OverCountWarnPercent { get; set; } = 1;

    /// <summary>Parte do tempo ocupado com mais de um veículo contado na vaga que gera alerta, em % (padrão 5).</summary>
    public double OverCountAlertPercent { get; set; } = 5;

    /// <summary>Queda de detecção a partir desta fração da tolerância é "perto do limite" (padrão 0,75).</summary>
    public double NearLimitRatio { get; set; } = 0.75;

    /// <summary>Duas permanências da mesma doca separadas por até este tempo são um possível corte, em segundos (padrão 180).</summary>
    public int SplitGapSeconds { get; set; } = 180;

    /// <summary>Quedas de detecção por hora de ocupação que geram atenção (padrão 60).</summary>
    public double FlickerPerHourWarn { get; set; } = 60;

    /// <summary>Ocupações curtas descartadas no período que geram atenção (padrão 5).</summary>
    public int ShortBlipsWarn { get; set; } = 5;
}
