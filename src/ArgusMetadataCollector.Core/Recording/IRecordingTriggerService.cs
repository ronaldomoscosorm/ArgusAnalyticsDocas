namespace RMTecnologia.ArgusMetadataCollector.Core.Recording;

/// <summary>Configuração do sinal de gravação de uma doca.</summary>
/// <param name="CameraId">Câmera cuja entrada virtual é acionada.</param>
/// <param name="Port">Entrada virtual, de 1 a 64.</param>
public sealed record RecordingTriggerOptions(int CameraId, int Port, bool Enabled);

public enum RecordingTriggerState
{
    /// <summary>Sem configuração ou desligado.</summary>
    Disabled,

    /// <summary>Ligado, com a doca livre: a entrada virtual está desligada.</summary>
    Idle,

    /// <summary>Doca com permanência (ou teste em andamento): a entrada virtual está ligada.</summary>
    Active,

    /// <summary>O último comando à câmera falhou; <c>LastError</c> diz por quê.</summary>
    Failed,
}

/// <summary>Sinal de gravação de uma doca e o que o coletor fez por último.</summary>
/// <param name="Situation">Livre, nome da faixa, Sem dados ou Desativada.</param>
/// <param name="Occupied">Verdadeiro com permanência em andamento (a partir da primeira faixa).</param>
public sealed record DockRecordingView(string DockCode, string Situation, bool Occupied, RecordingTriggerOptions? Options, string? CameraName,
    RecordingTriggerState State, DateTime? ActiveSinceUtc, DateTime? LastSentUtc, string? LastError, DateTime? NextAttemptUtc, DateTime? TestUntilUtc);

public sealed record RecordingCamera(int CameraId, string Name, string Host);

/// <param name="HoldSeconds">Prazo que a câmera mantém a entrada ligada depois de cada comando.</param>
public sealed record RecordingOverview(IReadOnlyList<DockRecordingView> Docks, IReadOnlyList<RecordingCamera> Cameras, int HoldSeconds, int RefreshIntervalSeconds,
    int TestSeconds);

/// <summary>
/// Mantém ligada uma entrada virtual da câmera enquanto a doca tem permanência, para o gravador (ex.: AXIS Camera Station) gravar o
/// tempo todo em que há caminhão. Usa a permanência do coletor, com a tolerância de quedas, e não a detecção crua da câmera.
/// </summary>
public interface IRecordingTriggerService
{
    Task<RecordingOverview> GetAsync(CancellationToken cancellationToken = default);

    /// <exception cref="ArgumentException">Entrada fora de 1 a 64, ou doca sem cenário vinculado.</exception>
    /// <exception cref="KeyNotFoundException">Câmera inexistente.</exception>
    Task<RecordingOverview> UpdateAsync(string dockCode, RecordingTriggerOptions options, CancellationToken cancellationToken = default);

    /// <summary>Remove a configuração; a entrada que o coletor tenha ligado é desligada antes, se a câmera responder.</summary>
    Task<RecordingOverview> RemoveAsync(string dockCode, CancellationToken cancellationToken = default);

    /// <summary>Liga a entrada por alguns segundos, para conferir a regra do gravador. Funciona com o sinal desligado.</summary>
    /// <exception cref="RecordingTriggerException">A câmera não respondeu ou recusou.</exception>
    Task<RecordingOverview> TestAsync(string dockCode, CancellationToken cancellationToken = default);

    /// <summary>Um ciclo: liga, religa ou desliga as entradas conforme a situação das docas.</summary>
    Task RunOnceAsync(CancellationToken cancellationToken = default);
}
