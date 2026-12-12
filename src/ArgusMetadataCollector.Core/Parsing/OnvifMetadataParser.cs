using System.Globalization;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using Microsoft.Extensions.Options;
using RMTecnologia.ArgusMetadataCollector.Core.Configuration;
using RMTecnologia.ArgusMetadataCollector.Core.Models;

namespace RMTecnologia.ArgusMetadataCollector.Core.Parsing;

/// <inheritdoc />
/// <remarks>
/// Elementos são identificados por URI de namespace + nome local; prefixos podem variar.
/// DTD e entidades externas são proibidos. Nenhuma interpretação de negócio é feita aqui:
/// Initialized, active, triggerTime e contagens são apenas extraídos como vieram.
/// </remarks>
public sealed class OnvifMetadataParser : IOnvifMetadataParser
{
    private static readonly Regex ObjectAnalyticsTopicRegex = new(
        @"^tnsaxis:CameraApplicationPlatform/ObjectAnalytics/Device(?<device>\d+)Scenario(?<scenario>\d+|ANY)(?<type>\w*)$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

    private readonly ParserSettings _settings;

    public OnvifMetadataParser(IOptions<ParserSettings> settings)
    {
        _settings = settings?.Value ?? throw new ArgumentNullException(nameof(settings));
    }

    /// <inheritdoc />
    public string Version => "1.0.0";

    /// <inheritdoc />
    public ParsedMetadataDocument Parse(ReadOnlyMemory<byte> payload)
    {
        var document = LoadSecure(payload);
        var records = new List<ParsedRecord>();

        foreach (var element in document.Descendants())
        {
            if (element.Name == OnvifNamespaces.WsNotification + "NotificationMessage")
                records.Add(ParseNotification(element, records.Count));
            else if (element.Name == OnvifNamespaces.Schema + "Frame")
                records.Add(ParseFrame(element, records.Count));
        }

        return new ParsedMetadataDocument(records);
    }

    private XDocument LoadSecure(ReadOnlyMemory<byte> payload)
    {
        if (payload.Length > _settings.MaxDocumentBytes)
            throw new MetadataParseException(
                $"Documento com {payload.Length} bytes excede o limite de {_settings.MaxDocumentBytes} bytes.");

        var readerSettings = new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null,
            MaxCharactersFromEntities = 1024,
            MaxCharactersInDocument = _settings.MaxDocumentBytes,
            CloseInput = true
        };

        try
        {
            using var stream = new MemoryStream(payload.ToArray(), writable: false);
            using var reader = XmlReader.Create(stream, readerSettings);
            return XDocument.Load(reader, LoadOptions.None);
        }
        catch (XmlException ex)
        {
            throw new MetadataParseException($"XML inválido: {ex.Message}", ex);
        }
    }

    private static ParsedRecord ParseNotification(XElement notification, int index)
    {
        var topicElement = notification.Element(OnvifNamespaces.WsNotification + "Topic");
        var topicRaw = topicElement?.Value.Trim();
        var topic = topicElement is null ? null : CanonicalizeTopic(topicElement, topicRaw!);

        var producer = notification.Element(OnvifNamespaces.WsNotification + "ProducerReference")?
            .Element(OnvifNamespaces.Addressing + "Address")?.Value.Trim();

        var message = notification.Element(OnvifNamespaces.WsNotification + "Message")?
            .Element(OnvifNamespaces.Schema + "Message");

        var timeRaw = message?.Attribute("UtcTime")?.Value;
        var operationRaw = message?.Attribute("PropertyOperation")?.Value;

        var items = new List<ParsedItem>();
        if (message is not null)
        {
            AddItems(message, "Source", MessageItemGroup.Source, items);
            AddItems(message, "Key", MessageItemGroup.Key, items);
            AddItems(message, "Data", MessageItemGroup.Data, items);
        }

        var analytics = topic is null ? null : ObjectAnalyticsTopicRegex.Match(topic);
        var isAnalytics = analytics?.Success == true;

        return new ParsedRecord
        {
            Index = index,
            Kind = MetadataEventKind.Notification,
            CameraTimeRaw = timeRaw,
            CameraTimeUtc = ParseUtc(timeRaw),
            TopicRaw = topicRaw,
            Topic = topic,
            TopicDialect = topicElement?.Attribute("Dialect")?.Value,
            ProducerReference = producer,
            OperationRaw = operationRaw,
            Operation = ParseOperation(operationRaw),
            AnalyticsDevice = isAnalytics ? int.Parse(analytics!.Groups["device"].Value, CultureInfo.InvariantCulture) : null,
            ScenarioKey = isAnalytics ? analytics!.Groups["scenario"].Value.ToUpperInvariant() : null,
            AnalyticsEventType = isAnalytics ? analytics!.Groups["type"].Value : null,
            Items = items
        };
    }

    private static ParsedRecord ParseFrame(XElement frame, int index)
    {
        var timeRaw = frame.Attribute("UtcTime")?.Value;
        return new ParsedRecord
        {
            Index = index,
            Kind = MetadataEventKind.SceneFrame,
            CameraTimeRaw = timeRaw,
            CameraTimeUtc = ParseUtc(timeRaw)
        };
    }

    private static void AddItems(XElement message, string groupName, MessageItemGroup group, List<ParsedItem> target)
    {
        var container = message.Element(OnvifNamespaces.Schema + groupName);
        if (container is null)
            return;

        var ordinal = 0;
        foreach (var item in container.Elements())
        {
            if (item.Name == OnvifNamespaces.Schema + "SimpleItem")
            {
                target.Add(new ParsedItem(group, ordinal++, item.Attribute("Name")?.Value ?? string.Empty,
                    item.Attribute("Value")?.Value, IsElementItem: false));
            }
            else if (item.Name == OnvifNamespaces.Schema + "ElementItem")
            {
                var inner = string.Concat(item.Nodes().Select(n => n.ToString(SaveOptions.DisableFormatting)));
                target.Add(new ParsedItem(group, ordinal++, item.Attribute("Name")?.Value ?? string.Empty,
                    inner, IsElementItem: true));
            }
        }
    }

    /// <summary>
    /// Resolve o prefixo de cada segmento pelo namespace em escopo no elemento Topic
    /// (ex.: "tns1:Device/tnsaxis:IO/VirtualInput").
    /// </summary>
    internal static string CanonicalizeTopic(XElement topicElement, string topicRaw)
    {
        var segments = topicRaw.Split('/');
        for (var i = 0; i < segments.Length; i++)
        {
            var segment = segments[i];
            var colon = segment.IndexOf(':');
            if (colon <= 0)
                continue;

            var ns = topicElement.GetNamespaceOfPrefix(segment[..colon]);
            if (ns is null)
                continue;

            var local = segment[(colon + 1)..];
            segments[i] = OnvifNamespaces.CanonicalTopicPrefixes.TryGetValue(ns.NamespaceName, out var prefix)
                ? $"{prefix}:{local}"
                : $"{{{ns.NamespaceName}}}{local}";
        }

        return string.Join('/', segments);
    }

    private static PropertyOperation ParseOperation(string? raw)
    {
        if (raw is null)
            return PropertyOperation.Absent;

        return raw.Trim().ToLowerInvariant() switch
        {
            "initialized" => PropertyOperation.Initialized,
            "changed" => PropertyOperation.Changed,
            "deleted" => PropertyOperation.Deleted,
            _ => PropertyOperation.Unknown
        };
    }

    private static DateTime? ParseUtc(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return null;

        return DateTimeOffset.TryParse(raw, CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var value)
            ? value.UtcDateTime
            : null;
    }
}
