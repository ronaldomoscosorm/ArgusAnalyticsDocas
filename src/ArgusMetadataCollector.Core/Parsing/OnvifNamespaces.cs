using System.Xml.Linq;

namespace RMTecnologia.ArgusMetadataCollector.Core.Parsing;

/// <summary>URIs de namespace usados para identificar elementos independentemente do prefixo.</summary>
public static class OnvifNamespaces
{
    public static readonly XNamespace Schema = "http://www.onvif.org/ver10/schema";
    public static readonly XNamespace WsNotification = "http://docs.oasis-open.org/wsn/b-2";
    public static readonly XNamespace Addressing = "http://www.w3.org/2005/08/addressing";

    public const string OnvifTopics = "http://www.onvif.org/ver10/topics";
    public const string AxisTopics = "http://www.axis.com/2009/event/topics";

    /// <summary>Prefixo canônico para cada namespace de tópico conhecido.</summary>
    public static readonly IReadOnlyDictionary<string, string> CanonicalTopicPrefixes = new Dictionary<string, string>
    {
        [OnvifTopics] = "tns1",
        [AxisTopics] = "tnsaxis"
    };
}
