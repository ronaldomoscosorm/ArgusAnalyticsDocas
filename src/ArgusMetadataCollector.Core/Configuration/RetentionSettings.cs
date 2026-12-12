namespace RMTecnologia.ArgusMetadataCollector.Core.Configuration;

/// <summary>Limpeza periódica por retenção (seção "Retention" do appsettings.json).</summary>
public class RetentionSettings
{
    /// <summary>Liga a limpeza automática. Padrão: true.</summary>
    /// <remarks>Com <c>false</c>, nenhum registro é excluído, mesmo com prazo vencido.</remarks>
    public bool Enabled { get; set; } = true;

    /// <summary>Intervalo entre execuções, em minutos. Padrão: 60.</summary>
    public int IntervalMinutes { get; set; } = 60;

    /// <summary>Mensagens brutas excluídas por transação. Lotes pequenos evitam bloquear a gravação da coleta. Padrão: 500.</summary>
    public int BatchSize { get; set; } = 500;
}
