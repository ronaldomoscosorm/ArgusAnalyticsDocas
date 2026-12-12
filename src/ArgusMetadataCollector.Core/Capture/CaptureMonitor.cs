using System.Collections.Concurrent;
using RMTecnologia.ArgusMetadataCollector.Core.Models;

namespace RMTecnologia.ArgusMetadataCollector.Core.Capture;

/// <summary>Estado em tempo real de uma sessão em execução.</summary>
/// <remarks>Conexão ativa (<see cref="LastVerifiedAtUtc"/>) é distinta de recepção recente de dados (<see cref="LastDocumentAtUtc"/>).</remarks>
public sealed record CaptureLiveStatus(
    int SessionId,
    bool Connected,
    DateTime? ConnectedSinceUtc,
    DateTime? LastVerifiedAtUtc,
    DateTime? LastDocumentAtUtc,
    int QueueDepth,
    CaptureHealth Health,
    string? HealthMessage,
    string? LastError,
    DateTime? NextRetryAtUtc);

/// <summary>Registro em memória do estado das sessões em execução.</summary>
public interface ICaptureMonitor
{
    void Update(int sessionId, Func<CaptureLiveStatus, CaptureLiveStatus> change);
    void Remove(int sessionId);
    CaptureLiveStatus? Get(int sessionId);
    IReadOnlyList<CaptureLiveStatus> GetAll();
}

/// <inheritdoc />
public sealed class CaptureMonitor : ICaptureMonitor
{
    private readonly ConcurrentDictionary<int, CaptureLiveStatus> _status = new();

    /// <inheritdoc />
    public void Update(int sessionId, Func<CaptureLiveStatus, CaptureLiveStatus> change) =>
        _status.AddOrUpdate(sessionId,
            id => change(new CaptureLiveStatus(id, false, null, null, null, 0, CaptureHealth.Healthy, null, null, null)),
            (_, current) => change(current));

    /// <inheritdoc />
    public void Remove(int sessionId) => _status.TryRemove(sessionId, out _);

    /// <inheritdoc />
    public CaptureLiveStatus? Get(int sessionId) => _status.TryGetValue(sessionId, out var s) ? s : null;

    /// <inheritdoc />
    public IReadOnlyList<CaptureLiveStatus> GetAll() => _status.Values.OrderBy(s => s.SessionId).ToList();
}
