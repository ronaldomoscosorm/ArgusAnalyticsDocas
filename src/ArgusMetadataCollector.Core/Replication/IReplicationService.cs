namespace RMTecnologia.ArgusMetadataCollector.Core.Replication;

/// <summary>Situação da réplica no Supabase, sem a connection string.</summary>
public sealed record ReplicationStatusView(bool Enabled, bool HasConnectionString, string? Target, bool HasRootCertificate, Guid? CollectorId,
    long EventsReplicated, long PendingEvents, DateTime? LastSuccessUtc, DateTime? LastAttemptUtc, string? LastError, DateTime? UpdatedAtUtc);

/// <summary>Resultado de um ciclo de envio.</summary>
public sealed record ReplicationRunResult(int Events, int Sessions, int Stays, int Notifications, bool MoreEventsPending);

/// <summary>Resultado do teste de conexão.</summary>
public sealed record ReplicationTestResult(bool Success, string Message, string? ServerVersion);

/// <summary>Réplica dos dados do coletor no Postgres do Supabase: configuração, teste e envio incremental.</summary>
/// <remarks>
/// O SQLite local continua sendo o banco principal: sem internet, os dados ficam pendentes e são enviados quando a conexão volta.
/// As mensagens brutas (XML) não são enviadas.
/// </remarks>
public interface IReplicationService
{
    Task<ReplicationStatusView> GetStatusAsync(CancellationToken cancellationToken = default);

    /// <summary>Grava a configuração. <c>connectionString</c> nula mantém a atual; <c>rootCertificatePem</c> nulo mantém o atual e vazio remove.</summary>
    Task<ReplicationStatusView> UpdateAsync(bool enabled, string? connectionString, string? rootCertificatePem, bool removeConnectionString,
        CancellationToken cancellationToken = default);

    /// <summary>Conecta com a configuração gravada e cria ou atualiza a estrutura no esquema <c>argus</c>.</summary>
    Task<ReplicationTestResult> TestAsync(CancellationToken cancellationToken = default);

    /// <summary>Envia o que estiver pendente; nulo quando a réplica está desativada.</summary>
    Task<ReplicationRunResult?> RunOnceAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Envio leve: publica só a última permanência de cada doca, com o mesmo cálculo do sinalizador, quando ela muda.
    /// Nulo quando desligado, antes do primeiro ciclo completo, com escrita em andamento ou em falha; senão, quantas linhas mudaram.
    /// </summary>
    Task<int?> PublishLiveAsync(CancellationToken cancellationToken = default);
}
