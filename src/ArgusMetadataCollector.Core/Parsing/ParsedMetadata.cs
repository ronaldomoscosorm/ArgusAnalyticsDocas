using RMTecnologia.ArgusMetadataCollector.Core.Models;

namespace RMTecnologia.ArgusMetadataCollector.Core.Parsing;

/// <summary>Resultado da interpretação de um documento de metadados.</summary>
public sealed record ParsedMetadataDocument(IReadOnlyList<ParsedRecord> Records)
{
    public int NotificationCount => Records.Count(r => r.Kind == MetadataEventKind.Notification);
    public int FrameCount => Records.Count(r => r.Kind == MetadataEventKind.SceneFrame);
}

/// <summary>Registro normalizado (notificação ou frame), na ordem do documento.</summary>
public sealed record ParsedRecord
{
    public required int Index { get; init; }
    public required MetadataEventKind Kind { get; init; }
    public string? CameraTimeRaw { get; init; }
    public DateTime? CameraTimeUtc { get; init; }
    public string? TopicRaw { get; init; }
    public string? Topic { get; init; }
    public string? TopicDialect { get; init; }
    public string? ProducerReference { get; init; }
    public string? OperationRaw { get; init; }
    public PropertyOperation Operation { get; init; }
    public int? AnalyticsDevice { get; init; }
    public string? ScenarioKey { get; init; }
    public string? AnalyticsEventType { get; init; }
    public IReadOnlyList<ParsedItem> Items { get; init; } = Array.Empty<ParsedItem>();
}

/// <summary>Item de Source/Key/Data, preservando ordem e nomes repetidos.</summary>
public sealed record ParsedItem(MessageItemGroup Group, int Ordinal, string Name, string? Value, bool IsElementItem);
