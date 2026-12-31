using System.Collections.Concurrent;

namespace RMTecnologia.ArgusMetadataCollector.Core.Docks;

/// <summary>
/// Sentido do limite de cada cenário (<see cref="ThresholdStateFilter.ActiveMeansEmpty"/>), guardado por uma hora: o tempo real recalcula as docas a
/// cada 10 s e não precisa ler três dias de eventos a cada vez.
/// </summary>
public sealed class ThresholdPolarityCache
{
    /// <summary>Validade de um sentido calculado.</summary>
    public static readonly TimeSpan Lifetime = TimeSpan.FromHours(1);

    private readonly ConcurrentDictionary<(int CameraId, string ScenarioKey), (bool? Value, DateTime ComputedUtc)> _items = new();

    /// <summary>Sentido guardado e ainda válido; falso quando é preciso calcular de novo.</summary>
    public bool TryGet(int cameraId, string scenarioKey, out bool? activeMeansEmpty)
    {
        if (_items.TryGetValue((cameraId, scenarioKey), out var item) && DateTime.UtcNow - item.ComputedUtc < Lifetime)
        {
            activeMeansEmpty = item.Value;
            return true;
        }
        activeMeansEmpty = null;
        return false;
    }

    public void Set(int cameraId, string scenarioKey, bool? activeMeansEmpty) =>
        _items[(cameraId, scenarioKey)] = (activeMeansEmpty, DateTime.UtcNow);
}
