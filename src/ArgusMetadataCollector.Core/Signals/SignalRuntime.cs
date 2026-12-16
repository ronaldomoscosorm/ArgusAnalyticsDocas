using System.Collections.Concurrent;

namespace RMTecnologia.ArgusMetadataCollector.Core.Signals;

/// <summary>Estado em memória dos sinalizadores: conexões reutilizadas, conferências e falhas.</summary>
public sealed class SignalRuntime : IDisposable
{
    private readonly ConcurrentDictionary<int, (string Fingerprint, AxisSirenLightClient Client)> _clients = new();

    /// <summary>Um ciclo ou alteração de configuração por vez.</summary>
    internal SemaphoreSlim Gate { get; } = new(1, 1);

    /// <summary>Estado por sinalizador (<c>DockSignal.Id</c>).</summary>
    internal ConcurrentDictionary<int, Tracking> Signals { get; } = new();

    /// <summary>Testes de cores em andamento, por sinalizador. Só em memória: reiniciar o serviço encerra o teste.</summary>
    internal ConcurrentDictionary<int, Demo> Demos { get; } = new();

    /// <summary>Sequência de perfis do teste de cores.</summary>
    internal sealed record Demo(IReadOnlyList<string> Profiles, DateTime StartUtc, int StepSeconds)
    {
        public DateTime EndsAtUtc => StartUtc.AddSeconds(StepSeconds * Profiles.Count);

        /// <summary>Índice do perfil atual; nulo quando o teste terminou.</summary>
        public int? StepAt(DateTime now)
        {
            var step = (int)Math.Floor((now - StartUtc).TotalSeconds / StepSeconds);
            return step >= 0 && step < Profiles.Count ? step : null;
        }
    }

    internal AxisSirenLightClient? Client(int cameraId, string fingerprint) =>
        _clients.TryGetValue(cameraId, out var entry) && entry.Fingerprint == fingerprint ? entry.Client : null;

    internal AxisSirenLightClient Replace(int cameraId, string fingerprint, AxisSirenLightClient client)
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

    /// <summary>Falhas e conferências de um sinalizador.</summary>
    internal sealed class Tracking
    {
        public int Failures { get; set; }
        public string? LastError { get; set; }
        public DateTime? NextAttemptUtc { get; set; }

        /// <summary>Última conferência completa no aparelho; nula = conferir no próximo ciclo.</summary>
        public DateTime? VerifiedAtUtc { get; set; }
    }
}
