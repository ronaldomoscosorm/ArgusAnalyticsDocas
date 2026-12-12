using System.Collections.Concurrent;
using RMTecnologia.ArgusMetadataCollector.Core.Models.Entities;

namespace RMTecnologia.ArgusMetadataCollector.Core.Overlay;

/// <summary>Estado em memória dos overlays: conexões reutilizadas, valores enviados e falhas.</summary>
public sealed class OverlayRuntime : IDisposable
{
    private readonly ConcurrentDictionary<int, (string Fingerprint, AxisOverlayClient Client)> _clients = new();

    /// <summary>Um ciclo ou alteração de configuração por vez.</summary>
    internal SemaphoreSlim Gate { get; } = new(1, 1);

    internal ConcurrentDictionary<int, CameraState> Cameras { get; } = new();
    internal ConcurrentDictionary<int, OverlaySent> Sent { get; } = new();

    internal AxisOverlayClient? Client(int cameraId, string fingerprint) =>
        _clients.TryGetValue(cameraId, out var entry) && entry.Fingerprint == fingerprint ? entry.Client : null;

    internal AxisOverlayClient Replace(int cameraId, string fingerprint, AxisOverlayClient client)
    {
        if (_clients.TryGetValue(cameraId, out var old))
            old.Client.Dispose();
        _clients[cameraId] = (fingerprint, client);
        return client;
    }

    public void Dispose()
    {
        foreach (var (_, client) in _clients.Values)
            client.Dispose();
        _clients.Clear();
    }

    /// <summary>Falhas e conferências de uma câmera.</summary>
    internal sealed class CameraState
    {
        public int Failures { get; set; }
        public string? LastError { get; set; }
        public DateTime? NextAttemptUtc { get; set; }

        /// <summary>Última conferência dos textos na câmera; nula = conferir no próximo ciclo.</summary>
        public DateTime? VerifiedAtUtc { get; set; }
    }

    /// <summary>Último envio aceito de um overlay.</summary>
    internal sealed record OverlaySent(IReadOnlyDictionary<int, string> Values, string Text, DateTime AtUtc);
}
