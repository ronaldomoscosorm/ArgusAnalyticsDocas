namespace RMTecnologia.ArgusMetadataCollector.Core.Analytics;

/// <summary>Tipos de cenário publicados pelo Object Analytics no item <c>scenarioType</c>.</summary>
public static class ScenarioTypes
{
    public const string ItemName = "scenarioType";

    /// <summary>Sufixo do evento que acompanha cada cruzamento, sem contagem.</summary>
    public const string PassthroughEvent = "Passthrough";

    /// <summary>O <c>total</c> é acumulado desde o último reset, e não a quantidade de objetos presentes.</summary>
    public static bool IsCounting(string? scenarioType) =>
        string.Equals(scenarioType, "CrosslineCounting", StringComparison.OrdinalIgnoreCase);

    public static bool IsOccupancy(string? scenarioType) =>
        string.Equals(scenarioType, "OccupancyInArea", StringComparison.OrdinalIgnoreCase);
}
