namespace RMTecnologia.ArgusMetadataCollector.Core.Retention;

/// <summary>Política de retenção por horário de recebimento e informações de armazenamento.</summary>
/// <remarks>
/// A retenção vale por sessão: mensagens com <c>ReceivedAtUtc</c> anterior a (agora − dias) são excluídas
/// junto com seus eventos normalizados. Sessões sem prazo e arquivos importados nunca são excluídos
/// automaticamente. Exportações são arquivos independentes e não são afetadas.
/// </remarks>
public interface IRetentionService
{
    /// <summary>Estima o que seria excluído agora se a sessão passasse a usar <paramref name="retentionDays"/>.</summary>
    /// <param name="sessionId">Sessão.</param>
    /// <param name="retentionDays">Novo prazo em dias; nulo = sem exclusão automática.</param>
    /// <param name="cancellationToken">Cancelamento.</param>
    Task<RetentionPreview> PreviewAsync(int sessionId, int? retentionDays, CancellationToken cancellationToken = default);

    /// <summary>Altera o prazo de retenção de uma sessão.</summary>
    /// <param name="sessionId">Sessão.</param>
    /// <param name="retentionDays">Novo prazo em dias; nulo = sem exclusão automática.</param>
    /// <param name="confirmedAffectedMessages">
    /// Obrigatório quando o prazo é reduzido: a quantidade de mensagens exibida na prévia.
    /// Se a quantidade atual for maior, a alteração é recusada para que a prévia seja refeita.
    /// </param>
    /// <param name="cancellationToken">Cancelamento.</param>
    /// <exception cref="BusinessRuleException">Redução sem confirmação ou com prévia desatualizada.</exception>
    Task<RetentionPreview> ChangeRetentionAsync(int sessionId, int? retentionDays, long? confirmedAffectedMessages, CancellationToken cancellationToken = default);

    /// <summary>Exclui, em lotes, as mensagens vencidas de todas as sessões com prazo.</summary>
    Task<RetentionRunResult> PurgeExpiredAsync(CancellationToken cancellationToken = default);

    /// <summary>Tamanho do banco, espaço livre em disco e resultado da última limpeza.</summary>
    Task<StorageStatus> GetStorageStatusAsync(CancellationToken cancellationToken = default);
}

/// <summary>Efeito de uma política de retenção sobre uma sessão.</summary>
/// <param name="SessionId">Sessão.</param>
/// <param name="CurrentRetentionDays">Prazo atual (nulo = sem exclusão automática).</param>
/// <param name="RetentionDays">Prazo avaliado.</param>
/// <param name="IsReduction">Verdadeiro quando o prazo avaliado é menor que o atual.</param>
/// <param name="CutoffUtc">Mensagens recebidas antes deste instante seriam excluídas agora.</param>
/// <param name="AffectedMessages">Mensagens brutas que seriam excluídas agora.</param>
/// <param name="AffectedEvents">Eventos normalizados que seriam excluídos agora.</param>
/// <param name="AffectedBytes">Soma do tamanho dos payloads afetados.</param>
public sealed record RetentionPreview(
    int SessionId,
    int? CurrentRetentionDays,
    int? RetentionDays,
    bool IsReduction,
    DateTime? CutoffUtc,
    long AffectedMessages,
    long AffectedEvents,
    long AffectedBytes);

/// <summary>Resultado de uma execução da limpeza.</summary>
public sealed record RetentionRunResult(
    DateTime StartedAtUtc,
    DateTime FinishedAtUtc,
    int SessionsEvaluated,
    long MessagesDeleted,
    long EventsDeleted,
    long BytesDeleted,
    string? Error);

/// <summary>Situação do armazenamento local.</summary>
/// <param name="DatabasePath">Arquivo SQLite.</param>
/// <param name="DatabaseBytes">Tamanho do arquivo principal.</param>
/// <param name="WalBytes">Tamanho do arquivo -wal.</param>
/// <param name="FreeDiskBytes">Espaço livre no volume do banco; nulo se não foi possível obter.</param>
/// <param name="RawMessages">Mensagens brutas armazenadas.</param>
/// <param name="PayloadBytes">Soma dos payloads armazenados.</param>
/// <param name="MetadataEvents">Eventos normalizados armazenados.</param>
/// <param name="LastRetentionRun">Última limpeza executada desde o início do serviço.</param>
public sealed record StorageStatus(
    string DatabasePath,
    long DatabaseBytes,
    long WalBytes,
    long? FreeDiskBytes,
    long RawMessages,
    long PayloadBytes,
    long MetadataEvents,
    RetentionRunResult? LastRetentionRun);
