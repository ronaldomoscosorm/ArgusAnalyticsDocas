using System.Globalization;
using System.Text;
using RMTecnologia.ArgusMetadataCollector.Core.Configuration;
using RMTecnologia.ArgusMetadataCollector.Core.Models;
using RMTecnologia.ArgusMetadataCollector.Core.Models.Entities;

namespace RMTecnologia.ArgusMetadataCollector.Core.Plates;

/// <summary>Separa a leitura de placa de um evento ONVIF do AXIS License Plate Verifier.</summary>
/// <remarks>
/// Nada é suposto além do que veio no evento: sem tópico do LPV ou sem placa, não há leitura. Os nomes dos campos vêm de
/// <see cref="PlateSettings"/>; a busca não diferencia maiúsculas e procura em Data, depois Key, depois Source.
/// </remarks>
public static class PlateReadExtractor
{
    private static readonly string[] KnownEventTypes = { "New", "Update", "Lost", "Conditional" };

    /// <summary>Verdadeiro quando o tópico é do LPV.</summary>
    public static bool IsPlateTopic(string? topic, PlateSettings settings) =>
        !string.IsNullOrEmpty(topic) && settings.TopicContains.Any(t => !string.IsNullOrWhiteSpace(t)
            && topic.Contains(t.Trim(), StringComparison.OrdinalIgnoreCase));

    /// <summary>Leitura do evento, ou nulo se o evento não é uma leitura de placa.</summary>
    public static PlateRead? Extract(MetadataEvent ev, PlateSettings settings)
    {
        ArgumentNullException.ThrowIfNull(ev);
        ArgumentNullException.ThrowIfNull(settings);
        if (!settings.Enabled || ev.Kind != MetadataEventKind.Notification || !IsPlateTopic(ev.Topic, settings))
            return null;
        if (ev.Operation == PropertyOperation.Deleted || (settings.IgnoreInitialized && ev.Operation == PropertyOperation.Initialized))
            return null;

        var items = ev.Items.Where(i => !i.IsElementItem)
            .OrderBy(i => i.Group switch { MessageItemGroup.Data => 0, MessageItemGroup.Key => 1, _ => 2 })
            .ThenBy(i => i.Ordinal)
            .ToList();

        string? Find(IEnumerable<string> names)
        {
            foreach (var name in names)
            {
                var value = items.FirstOrDefault(i => string.Equals(i.Name, name, StringComparison.OrdinalIgnoreCase)
                    && !string.IsNullOrWhiteSpace(i.Value))?.Value;
                if (value is not null)
                    return Clip(value.Trim(), 100);
            }
            return null;
        }

        var plate = Find(settings.PlateItems);
        if (plate is null)
            return null;
        var normalized = Normalize(plate);
        if (normalized.Length == 0)
            return null;

        return new PlateRead
        {
            RawMessageId = ev.RawMessageId,
            NotificationIndex = ev.NotificationIndex,
            CameraId = ev.CameraId,
            CaptureSessionId = ev.CaptureSessionId,
            TimeUtc = ev.CameraTimeUtc ?? ev.ReceivedAtUtc,
            ReceivedAtUtc = ev.ReceivedAtUtc,
            Topic = ev.Topic is null ? null : Clip(ev.Topic, 500),
            Plate = Clip(plate, 50),
            PlateNormalized = Clip(normalized, 50),
            EventType = Clip50(Find(settings.EventTypeItems) ?? EventTypeFromTopic(ev.Topic)),
            Country = Clip50(Find(settings.CountryItems)),
            Region = Clip50(Find(settings.RegionItems)),
            Area = Clip50(Find(settings.AreaItems)),
            Direction = Clip50(Find(settings.DirectionItems)),
            ListName = Find(settings.ListItems),
            Confidence = ParseConfidence(Find(settings.ConfidenceItems)),
            VehicleId = Find(settings.VehicleIdItems)
        };
    }

    /// <summary>Placa em maiúsculas, só letras e números ("abc-1d23" → "ABC1D23").</summary>
    public static string Normalize(string? plate)
    {
        if (string.IsNullOrEmpty(plate))
            return string.Empty;
        var builder = new StringBuilder(plate.Length);
        foreach (var c in plate.Normalize(NormalizationForm.FormC))
        {
            if (char.IsLetterOrDigit(c))
                builder.Append(char.ToUpperInvariant(c));
        }
        return builder.ToString();
    }

    /// <summary>Último segmento do tópico quando ele nomeia o tipo do evento (ex.: ".../New").</summary>
    internal static string? EventTypeFromTopic(string? topic)
    {
        if (string.IsNullOrEmpty(topic))
            return null;
        var last = topic[(topic.LastIndexOf('/') + 1)..];
        last = last[(last.IndexOf(':') + 1)..];
        return KnownEventTypes.FirstOrDefault(t => last.EndsWith(t, StringComparison.OrdinalIgnoreCase));
    }

    private static double? ParseConfidence(string? raw) =>
        raw is not null && double.TryParse(raw.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var value)
            && double.IsFinite(value) ? value : null;

    private static string Clip(string value, int max) => value.Length <= max ? value : value[..max];

    private static string? Clip50(string? value) => value is null ? null : Clip(value, 50);
}
