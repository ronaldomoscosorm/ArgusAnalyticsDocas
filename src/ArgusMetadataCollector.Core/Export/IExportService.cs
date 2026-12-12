using RMTecnologia.ArgusMetadataCollector.Core.Query;

namespace RMTecnologia.ArgusMetadataCollector.Core.Export;

/// <summary>Exportação em fluxo dos registros filtrados: eventos em JSONL/CSV e mensagens originais em ZIP.</summary>
/// <remarks>
/// Cada exportação fixa um recorte (maior Id existente no início) para que a quantidade anunciada
/// seja exatamente a gravada, mesmo com a coleta inserindo registros durante a exportação.
/// Os arquivos gerados são cópias independentes: a limpeza por retenção não os afeta.
/// </remarks>
public interface IExportService
{
    /// <summary>Fixa o recorte de eventos e conta os registros a exportar.</summary>
    Task<EventExportPlan> PlanEventsAsync(EventQuery query, CancellationToken cancellationToken = default);

    /// <summary>Uma linha JSON por evento, com valores originais e itens na ordem recebida. Retorna as linhas gravadas.</summary>
    Task<long> WriteJsonlAsync(EventExportPlan plan, Stream output, CancellationToken cancellationToken = default);

    /// <summary>CSV (UTF-8 com BOM, separador ";") com fórmulas neutralizadas. Retorna as linhas de dados gravadas.</summary>
    Task<long> WriteCsvAsync(EventExportPlan plan, Stream output, CancellationToken cancellationToken = default);

    /// <summary>Fixa o recorte de mensagens originais e conta mensagens e bytes.</summary>
    Task<RawExportPlan> PlanRawAsync(EventQuery query, CancellationToken cancellationToken = default);

    /// <summary>
    /// ZIP com um arquivo por mensagem original (bytes idênticos aos recebidos) e <c>manifest.json</c>.
    /// Escreve de forma síncrona no <paramref name="output"/> (limitação do <see cref="System.IO.Compression.ZipArchive"/>).
    /// </summary>
    Task<long> WriteRawZipAsync(RawExportPlan plan, Stream output, CancellationToken cancellationToken = default);
}

/// <summary>Recorte de eventos a exportar.</summary>
public sealed record EventExportPlan(EventQuery Query, long MaxEventId, long Records, DateTime CreatedAtUtc);

/// <summary>Recorte de mensagens originais a exportar.</summary>
/// <remarks>
/// <c>SelectedByEvents</c> verdadeiro quando há filtro por cenário, tópico, operação ou horário da câmera: entram as mensagens com ao menos um
/// evento correspondente (a mensagem inteira, que pode conter outros eventos). Falso: entram todas as mensagens da
/// sessão/câmera/período de recebimento, inclusive as que não puderam ser interpretadas.
/// </remarks>
public sealed record RawExportPlan(EventQuery Query, long MaxRawMessageId, long MaxEventId, bool SelectedByEvents, long Messages, long PayloadBytes, DateTime CreatedAtUtc);
