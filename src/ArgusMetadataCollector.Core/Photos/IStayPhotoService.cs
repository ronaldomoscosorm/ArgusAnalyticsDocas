using RMTecnologia.ArgusMetadataCollector.Core.Models.Entities;

namespace RMTecnologia.ArgusMetadataCollector.Core.Photos;

/// <summary>Fotos de conferência de uma doca.</summary>
/// <param name="CameraId">Câmera que tira as fotos.</param>
public sealed record DockPhotoOptions(int CameraId, bool Enabled);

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
public sealed record PhotoOverview(IReadOnlyList<DockPhotoView> Docks, IReadOnlyList<PhotoCamera> Cameras, int CaptureIntervalSeconds, int RetentionDays,
    int StoredPhotos, long StoredBytes);

public sealed record StayPhotoView(long Id, StayPhotoKind Kind, DateTime CapturedAtUtc, string? Note, int Bytes);

/// <param name="Finalized">Falso enquanto a permanência está em andamento (ainda com todas as fotos).</param>
/// <param name="Reasons">Momentos suspeitos, em horário de Brasília.</param>
public sealed record StayPhotoSetView(int Id, string DockCode, DateTime StayStartUtc, DateTime? StayEndUtc, double? DurationSeconds, string? Level,
    bool Suspect, IReadOnlyList<string> Reasons, bool Finalized, IReadOnlyList<StayPhotoView> Photos);

public sealed record StayPhotoQuery(string? DockCode, DateTime? FromUtc, DateTime? ToUtc, bool SuspectOnly, int Page = 1, int PageSize = 20);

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

    /// <summary>Tira uma foto agora, sem guardar, para conferir câmera e enquadramento.</summary>
    /// <exception cref="StayPhotoException">A câmera não respondeu ou recusou.</exception>
    Task<byte[]> TestAsync(string dockCode, CancellationToken cancellationToken = default);

    /// <summary>Permanências com fotos, da mais recente para a mais antiga.</summary>
    Task<StayPhotoPage> ListAsync(StayPhotoQuery query, CancellationToken cancellationToken = default);

    /// <summary>Caminho do arquivo JPEG; nulo se a foto não existe mais.</summary>
    Task<string?> PhotoFileAsync(long photoId, CancellationToken cancellationToken = default);

    /// <summary>Um ciclo: tira as fotos das docas ocupadas, escolhe as fotos das permanências encerradas e apaga as vencidas.</summary>
    Task RunOnceAsync(CancellationToken cancellationToken = default);
}
