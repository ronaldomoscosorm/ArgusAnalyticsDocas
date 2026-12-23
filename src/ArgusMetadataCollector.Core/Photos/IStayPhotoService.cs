using RMTecnologia.ArgusMetadataCollector.Core.Models.Entities;

namespace RMTecnologia.ArgusMetadataCollector.Core.Photos;

/// <summary>Fotos de conferência de uma doca.</summary>
/// <param name="CameraId">Câmera que tira as fotos.</param>
/// <param name="Region">Região da vaga na foto; nula usa a região padrão.</param>
/// <param name="AutoJoin">Junta sozinho os casos de "provável mesmo caminhão" com nota de pelo menos <paramref name="AutoJoinThreshold"/>.</param>
/// <param name="LiveCheck">Confere por foto se o caminhão continua na vaga antes de liberar a doca.</param>
/// <param name="AiCheck">Consulta o Claude quando a comparação das fotos fica em dúvida.</param>
/// <param name="CloudUpload">Envia as fotos de entrada e saída ao Supabase, para o painel.</param>
public sealed record DockPhotoOptions(int CameraId, bool Enabled, PhotoRegion? Region = null, bool AutoJoin = false, double AutoJoinThreshold = 0.85,
    bool LiveCheck = false, bool AiCheck = false, bool CloudUpload = false);

/// <summary>O que o administrador decidiu sobre uma permanência.</summary>
public enum StayDecisionAction
{
    /// <summary>Mesmo caminhão: junta os tempos com a permanência anterior.</summary>
    Join,

    /// <summary>Caminhões diferentes: mantém separadas.</summary>
    KeepSeparate,

    /// <summary>O caminhão já estava na doca: a entrada passa a ser a da primeira foto parecida.</summary>
    AdjustStart,

    /// <summary>A entrada registrada está certa.</summary>
    KeepStart,

    /// <summary>Desfaz a decisão.</summary>
    Undo,
}

/// <summary>O que o administrador decidiu sobre um vazio dentro de uma permanência.</summary>
public enum StaySwapAction
{
    /// <summary>Dois caminhões: separa os tempos.</summary>
    Split,

    /// <summary>Mesmo caminhão: a permanência continua inteira.</summary>
    Keep,

    /// <summary>Desfaz a decisão.</summary>
    Undo,
}

public enum DockPhotoState
{
    /// <summary>Sem configuração ou desligado.</summary>
    Disabled,

    /// <summary>Ligado, com a doca livre.</summary>
    Idle,

    /// <summary>Permanência em andamento: tirando fotos.</summary>
    Capturing,

    /// <summary>A última foto falhou; <c>LastError</c> diz por quê.</summary>
    Failed,
}

/// <summary>Fotos de uma doca e o que o coletor fez por último.</summary>
/// <param name="Situation">Livre, nome da faixa, Sem dados ou Desativada.</param>
/// <param name="CurrentPhotos">Fotos já tiradas na permanência em andamento.</param>
public sealed record DockPhotoView(string DockCode, string Situation, bool Occupied, DockPhotoOptions? Options, string? CameraName, DockPhotoState State,
    DateTime? CurrentStayStartUtc, int CurrentPhotos, DateTime? LastCaptureUtc, string? LastError, DateTime? NextAttemptUtc);

public sealed record PhotoCamera(int CameraId, string Name, string Host);

/// <param name="StoredPhotos">Fotos guardadas (todas as docas).</param>
/// <param name="StoredBytes">Espaço ocupado por elas.</param>
/// <param name="SimilarityThreshold">Nota a partir da qual duas fotos mostram o mesmo caminhão.</param>
public sealed record PhotoOverview(IReadOnlyList<DockPhotoView> Docks, IReadOnlyList<PhotoCamera> Cameras, int CaptureIntervalSeconds, int RetentionDays,
    int StoredPhotos, long StoredBytes, double SimilarityThreshold, PhotoRegion DefaultRegion, PhotoAiView Ai, PhotoUploadView Upload);

/// <summary>Situação do envio das fotos ao Supabase.</summary>
/// <param name="Pending">Permanências com fotos na fila.</param>
/// <param name="LastError">Por que o último envio falhou; nulo se funcionou.</param>
public sealed record PhotoUploadView(int Pending, DateTime? LastUploadUtc, string? LastError);

/// <summary>Situação da consulta ao Claude.</summary>
/// <param name="HasKey">Há chave da API gravada.</param>
/// <param name="CallsToday">Consultas de hoje (horário de Brasília), desde o início do serviço.</param>
/// <param name="LastError">Por que a última consulta falhou; nulo se ela funcionou.</param>
public sealed record PhotoAiView(bool HasKey, string Model, int CallsToday, int MaxCallsPerDay, DateTime? LastAnswerUtc, string? LastError);

public sealed record StayPhotoView(long Id, StayPhotoKind Kind, DateTime CapturedAtUtc, string? Note, int Bytes);

/// <summary>Vazio em que o caminhão pode ter sido trocado.</summary>
/// <param name="ColorScore">Semelhança só de cor entre as duas fotos; nula sem as duas fotos do caminhão parado.</param>
/// <param name="Pending">A decisão ainda não chegou ao Supabase.</param>
public sealed record StaySwapView(int Id, DateTime FromUtc, DateTime ToUtc, double GapSeconds, double? ColorScore, long? BeforePhotoId, long? AfterPhotoId,
    StaySwapState State, bool Automatic, DateTime? DecidedAtUtc, bool Pending, string? Error, string? AiVerdict, string? AiReason);

/// <param name="Finalized">Falso enquanto a permanência está em andamento (ainda com todas as fotos).</param>
/// <param name="Reasons">Momentos suspeitos, em horário de Brasília.</param>
/// <param name="SameTruckScore">Nota da comparação com a permanência anterior ("provável mesmo caminhão"); nula sem marcação.</param>
/// <param name="SameTruckPhotoId">Última foto da permanência anterior, para mostrar lado a lado.</param>
/// <param name="AlreadySinceUtc">Horário provável em que o caminhão já estava na doca; nulo sem marcação.</param>
/// <param name="AlreadyPhotoId">Foto da presença curta comparada.</param>
/// <param name="CanJoin">A permanência existe no cálculo do coletor e pode ser juntada com a anterior.</param>
/// <param name="DecisionPending">A decisão ainda não chegou ao Supabase.</param>
/// <param name="AiVerdict"><c>SameTruck</c>, <c>DifferentTruck</c>, <c>EmptyBay</c> ou <c>Uncertain</c>, em relação à permanência anterior; nulo sem consulta.</param>
public sealed record StayPhotoSetView(int Id, string DockCode, DateTime StayStartUtc, DateTime? StayEndUtc, double? DurationSeconds, string? Level,
    bool Suspect, IReadOnlyList<string> Reasons, bool Finalized, IReadOnlyList<StayPhotoView> Photos,
    double? SameTruckScore, long? SameTruckPhotoId, DateTime? PreviousEndUtc, DateTime? AlreadySinceUtc, double? AlreadyScore, long? AlreadyPhotoId,
    StayDecision Decision, bool DecisionAutomatic, DateTime? DecidedAtUtc, bool DecisionPending, string? DecisionError, bool CanJoin,
    string? AiVerdict, string? AiReason, IReadOnlyList<StaySwapView> Swaps);

/// <param name="Filter">
/// <c>marked</c> (qualquer marcação, padrão da tela), <c>suspect</c> (possível troca), <c>same</c> (provável mesmo caminhão),
/// <c>already</c> (caminhão já estava na doca), <c>decided</c> (com decisão) ou <c>all</c>. Nulo: usa <paramref name="SuspectOnly"/>.
/// </param>
public sealed record StayPhotoQuery(string? DockCode, DateTime? FromUtc, DateTime? ToUtc, bool SuspectOnly, int Page = 1, int PageSize = 20, string? Filter = null);

public sealed record StayPhotoPage(IReadOnlyList<StayPhotoSetView> Items, int Total, int Page, int PageSize);

/// <summary>
/// Fotos de conferência das permanências: enquanto a doca está ocupada, tira uma foto da câmera a cada intervalo; quando a permanência
/// termina, guarda a de entrada, a de saída e as de antes e depois dos momentos suspeitos de troca de caminhão, e apaga as demais.
/// Usa a permanência do coletor; a coleta, as cores e o sinalizador não dependem disto.
/// </summary>
public interface IStayPhotoService
{
    Task<PhotoOverview> GetAsync(CancellationToken cancellationToken = default);

    /// <exception cref="ArgumentException">Doca sem cenário vinculado ou câmera que é sinalizador.</exception>
    /// <exception cref="KeyNotFoundException">Câmera inexistente.</exception>
    Task<PhotoOverview> UpdateAsync(string dockCode, DockPhotoOptions options, CancellationToken cancellationToken = default);

    /// <summary>Remove a configuração; as fotos já guardadas ficam até o prazo.</summary>
    Task<PhotoOverview> RemoveAsync(string dockCode, CancellationToken cancellationToken = default);

    /// <summary>Confere a chave da API do Claude com a Anthropic e a grava cifrada. Nulo ou vazio apaga a chave.</summary>
    /// <exception cref="ArgumentException">A Anthropic recusou a chave ou não foi possível conferi-la.</exception>
    Task<PhotoOverview> SetAiKeyAsync(string? apiKey, CancellationToken cancellationToken = default);

    /// <summary>Tira uma foto agora, sem guardar, para conferir câmera e enquadramento.</summary>
    /// <exception cref="StayPhotoException">A câmera não respondeu ou recusou.</exception>
    Task<byte[]> TestAsync(string dockCode, CancellationToken cancellationToken = default);

    /// <summary>Permanências com fotos, da mais recente para a mais antiga.</summary>
    Task<StayPhotoPage> ListAsync(StayPhotoQuery query, CancellationToken cancellationToken = default);

    /// <summary>
    /// Registra a decisão do administrador e a envia ao Supabase (<c>argus.stay_decisions</c>), onde passa a valer no painel, nos relatórios e
    /// nos indicadores. Sem conexão, fica pendente e é reenviada. Os dados do coletor não mudam.
    /// </summary>
    /// <exception cref="KeyNotFoundException">Permanência sem fotos com esse número.</exception>
    /// <exception cref="ArgumentException">A ação não se aplica (ex.: ajustar a entrada sem a marcação "caminhão já estava na doca").</exception>
    Task<StayPhotoSetView> DecideAsync(int setId, StayDecisionAction action, CancellationToken cancellationToken = default);

    /// <summary>Separa, mantém inteira ou desfaz a decisão de um vazio da permanência. Vai ao Supabase como as outras decisões.</summary>
    /// <exception cref="KeyNotFoundException">Vazio inexistente nessa permanência.</exception>
    Task<StayPhotoSetView> DecideSwapAsync(int setId, int swapId, StaySwapAction action, CancellationToken cancellationToken = default);

    /// <summary>Caminho do arquivo JPEG; nulo se a foto não existe mais.</summary>
    Task<string?> PhotoFileAsync(long photoId, CancellationToken cancellationToken = default);

    /// <summary>Um ciclo: tira as fotos das docas ocupadas, escolhe as fotos das permanências encerradas e apaga as vencidas.</summary>
    Task RunOnceAsync(CancellationToken cancellationToken = default);
}
