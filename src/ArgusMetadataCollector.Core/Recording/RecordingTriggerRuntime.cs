using System.Collections.Concurrent;

namespace RMTecnologia.ArgusMetadataCollector.Core.Recording;

/// <summary>Estado em memória do sinal de gravação: conexões reutilizadas, o que foi enviado e falhas.</summary>
/// <remarks>Nada é gravado no banco: ao reiniciar, a entrada que tenha ficado ligada desliga sozinha ao fim do prazo.</remarks>
public sealed class RecordingTriggerRuntime : IDisposable
{
    private readonly ConcurrentDictionary<int, (string Fingerprint, AxisVirtualInputClient Client)> _clients = new();

    /// <summary>Um ciclo ou alteração de configuração por vez.</summary>
    internal SemaphoreSlim Gate { get; } = new(1, 1);

    /// <summary>Estado por doca configurada (<c>DockRecordingTrigger.Id</c>).</summary>
    internal ConcurrentDictionary<int, Tracking> Triggers { get; } = new();

    internal sealed class Tracking
    {
        /// <summary>Câmera e entrada do último comando de ligar ainda não desfeito.</summary>
        public (int CameraId, int Port)? Active { get; set; }
        public DateTime? ActiveSinceUtc { get; set; }
        public DateTime? LastSentUtc { get; set; }
        /// <summary>Fim de um teste pedido pela tela; até lá a entrada é tratada como ligada.</summary>
        public DateTime? TestUntilUtc { get; set; }
        public int Failures { get; set; }
        public string? LastError { get; set; }
        public DateTime? NextAttemptUtc { get; set; }
    }

    internal AxisVirtualInputClient? Client(int cameraId, string fingerprint) =>
        _clients.TryGetValue(cameraId, out var entry) && entry.Fingerprint == fingerprint ? entry.Client : null;

    internal AxisVirtualInputClient Replace(int cameraId, string fingerprint, AxisVirtualInputClient client)
    {
        if (_clients.TryGetValue(cameraId, out var old))
            old.Client.Dispose();
        _clients[cameraId] = (fingerprint, client);
        return client;
    }

    public void Dispose()
    {
        foreach (var entry in _clients.Values)
            entry.Client.Dispose();
        _clients.Clear();
        Gate.Dispose();
    }
}
