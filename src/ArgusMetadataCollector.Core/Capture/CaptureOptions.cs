using System.Text.Json;

namespace RMTecnologia.ArgusMetadataCollector.Core.Capture;

/// <summary>O que capturar em uma sessão (gravado em <c>CaptureSession.FiltersJson</c>).</summary>
public sealed record CaptureOptions
{
    /// <summary>Tópico do Object Analytics que transporta SVG de apresentação.</summary>
    public const string XInternalDataTopic = "tnsaxis:CameraApplicationPlatform/ObjectAnalytics/xinternal_data";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>Adiciona event=on à URL RTSP.</summary>
    public bool IncludeEvents { get; init; } = true;

    /// <summary>Adiciona analytics=polygon (frames de cena dos produtores habilitados).</summary>
    public bool IncludeAnalyticsPolygon { get; init; }

    /// <summary>
    /// Expressões de tópico enviadas no parâmetro eventtopic, já normalizadas por
    /// <see cref="Events.EventTopicFilter.Normalize"/> (prefixos onvif:/axis:). Vazio = todos os eventos da câmera.
    /// </summary>
    public IReadOnlyList<string> EventTopicFilters { get; init; } = Array.Empty<string>();

    /// <summary>Falso (padrão): mensagens contendo somente xinternal_data não são gravadas e são contadas como excluídas.</summary>
    public bool IncludeXInternalData { get; init; }

    public bool AllTopics => EventTopicFilters.Count == 0;

    public string ToJson() => JsonSerializer.Serialize(this, Json);

    public static CaptureOptions FromJson(string json) =>
        string.IsNullOrWhiteSpace(json) || json == "[]"
            ? new CaptureOptions()
            : JsonSerializer.Deserialize<CaptureOptions>(json, Json) ?? new CaptureOptions();
}
