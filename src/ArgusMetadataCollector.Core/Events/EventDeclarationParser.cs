using System.Xml;
using System.Xml.Linq;
using RMTecnologia.ArgusMetadataCollector.Core.Parsing;

namespace RMTecnologia.ArgusMetadataCollector.Core.Events;

/// <summary>Declaração de um tópico de evento informada pela câmera (GetEventInstances).</summary>
/// <param name="Topic">Tópico canônico, igual ao das mensagens recebidas (<c>tns1:…/tnsaxis:…</c>).</param>
/// <param name="FilterExpression">Expressão para <c>eventtopic</c>; nula se o namespace não tem prefixo de filtro conhecido.</param>
/// <param name="NiceName">Nome amigável declarado (<c>aev:NiceName</c>), quando houver.</param>
/// <param name="IsProperty">Evento com estado (<c>aev:isProperty="true"</c>): envia Initialized ao assinar e Changed depois.</param>
/// <param name="Source">Itens Source declarados.</param>
/// <param name="Key">Itens Key declarados.</param>
/// <param name="Data">Itens Data declarados.</param>
public sealed record EventDeclaration(
    string Topic,
    string? FilterExpression,
    string? NiceName,
    bool IsProperty,
    IReadOnlyList<DeclaredItem> Source,
    IReadOnlyList<DeclaredItem> Key,
    IReadOnlyList<DeclaredItem> Data);

/// <summary>Item SimpleItemInstance declarado.</summary>
/// <param name="Name">Nome (<c>Name</c>).</param>
/// <param name="Type">Tipo XSD declarado, ex. <c>xsd:boolean</c>.</param>
/// <param name="NiceName">Nome amigável, quando houver.</param>
/// <param name="IsPropertyState">Item que representa o estado do evento.</param>
/// <param name="Values">Valores possíveis declarados, com o rótulo da câmera.</param>
public sealed record DeclaredItem(string Name, string? Type, string? NiceName, bool IsPropertyState, IReadOnlyList<DeclaredValue> Values);

/// <summary>Valor declarado de um item.</summary>
public sealed record DeclaredValue(string Value, string? UserString);

/// <summary>Leitura segura da resposta SOAP de GetEventInstances.</summary>
public static class EventDeclarationParser
{
    public const string AevNamespace = "http://www.axis.com/vapix/ws/event1";
    public const string TopicNamespace = "http://docs.oasis-open.org/wsn/t-1";
    private static readonly XNamespace Aev = AevNamespace;

    /// <summary>Lê as declarações. DTD e entidades externas são recusadas.</summary>
    /// <exception cref="MetadataParseException">XML inválido, SOAP Fault ou resposta sem TopicSet.</exception>
    public static IReadOnlyList<EventDeclaration> Parse(byte[] response)
    {
        ArgumentNullException.ThrowIfNull(response);
        XDocument doc;
        try
        {
            using var stream = new MemoryStream(response, writable: false);
            using var reader = XmlReader.Create(stream, new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit,
                XmlResolver = null,
                MaxCharactersFromEntities = 0,
                IgnoreComments = true
            });
            doc = XDocument.Load(reader);
        }
        catch (XmlException ex)
        {
            throw new MetadataParseException($"Resposta de GetEventInstances não é XML válido: {ex.Message}", ex);
        }

        var fault = doc.Descendants().FirstOrDefault(e => e.Name.LocalName == "Fault");
        if (fault is not null)
        {
            var reason = fault.Descendants().FirstOrDefault(e => e.Name.LocalName == "Text")?.Value
                ?? fault.Descendants().FirstOrDefault(e => e.Name.LocalName == "faultstring")?.Value ?? "sem motivo";
            throw new MetadataParseException($"A câmera respondeu SOAP Fault: {reason.Trim()}");
        }

        var topicSet = doc.Descendants().FirstOrDefault(e => e.Name.LocalName == "TopicSet")
            ?? throw new MetadataParseException("Resposta sem TopicSet: a câmera não informou declarações de eventos.");

        var result = new List<EventDeclaration>();
        foreach (var child in topicSet.Elements())
            Walk(child, new List<string>(), result);
        return result.OrderBy(d => d.Topic, StringComparer.Ordinal).ToList();
    }

    private static void Walk(XElement element, List<string> path, List<EventDeclaration> result)
    {
        if (element.Name.Namespace == Aev)
            return;

        path.Add(Segment(element.Name));
        var isTopic = element.Attributes().Any(a => a.Name.LocalName == "topic" && a.Value.Trim() == "true");
        if (isTopic)
        {
            var topic = string.Join('/', path);
            var message = element.Element(Aev + "MessageInstance");
            result.Add(new EventDeclaration(
                topic,
                EventTopicFilter.FromCanonicalTopic(topic),
                (string?)element.Attribute(Aev + "NiceName"),
                string.Equals((string?)message?.Attribute(Aev + "isProperty"), "true", StringComparison.OrdinalIgnoreCase),
                Items(message, "SourceInstance"),
                Items(message, "KeyInstance"),
                Items(message, "DataInstance")));
        }

        foreach (var child in element.Elements())
            Walk(child, path, result);
        path.RemoveAt(path.Count - 1);
    }

    private static string Segment(XName name) =>
        OnvifNamespaces.CanonicalTopicPrefixes.TryGetValue(name.NamespaceName, out var prefix)
            ? $"{prefix}:{name.LocalName}"
            : string.IsNullOrEmpty(name.NamespaceName) ? name.LocalName : $"{{{name.NamespaceName}}}{name.LocalName}";

    private static IReadOnlyList<DeclaredItem> Items(XElement? message, string group) =>
        message?.Element(Aev + group)?.Elements(Aev + "SimpleItemInstance").Select(i => new DeclaredItem(
            (string?)i.Attribute("Name") ?? string.Empty,
            (string?)i.Attribute("Type"),
            (string?)i.Attribute(Aev + "NiceName"),
            string.Equals((string?)i.Attribute("isPropertyState"), "true", StringComparison.OrdinalIgnoreCase),
            i.Elements(Aev + "Value").Select(v => new DeclaredValue(v.Value, (string?)v.Attribute(Aev + "UserString"))).ToList()
        )).ToList() ?? new List<DeclaredItem>();
}
