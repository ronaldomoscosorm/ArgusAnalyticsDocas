namespace RMTecnologia.ArgusMetadataCollector.Core.Configuration;

/// <summary>Réplica dos dados no Postgres do Supabase (seção <c>Replication</c>).</summary>
public class ReplicationSettings
{
    /// <summary>Intervalo entre envios, em segundos. Padrão: 30.</summary>
    public int IntervalSeconds { get; set; } = 30;

    /// <summary>
    /// Envio leve da situação das docas, em segundos: só a última permanência de cada doca, para o painel acompanhar o sinalizador.
    /// Padrão: 5. Zero desliga; o ciclo completo continua corrigindo tudo.
    /// </summary>
    public int LiveIntervalSeconds { get; set; } = 5;

    /// <summary>Eventos por lote. Padrão: 1000.</summary>
    public int BatchSize { get; set; } = 1000;

    /// <summary>Lotes de eventos por ciclo; o restante segue no próximo. Padrão: 20.</summary>
    public int MaxBatchesPerCycle { get; set; } = 20;

    /// <summary>Janela recalculada das permanências e dos alertas, em horas. Padrão: 12.</summary>
    /// <remarks>A doca ocupada no início da janela é recalculada desde a entrada (ver <c>ReplicaStayTracker</c>).</remarks>
    public int RecentWindowHours { get; set; } = 12;

    /// <summary>Tempo máximo de cada comando no banco remoto, em segundos. Padrão: 60.</summary>
    public int CommandTimeoutSeconds { get; set; } = 60;
}
