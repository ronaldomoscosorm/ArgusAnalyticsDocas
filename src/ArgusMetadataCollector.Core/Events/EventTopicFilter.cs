using System.Text.RegularExpressions;
using RMTecnologia.ArgusMetadataCollector.Core.Parsing;

namespace RMTecnologia.ArgusMetadataCollector.Core.Events;

/// <summary>
/// Filtros do parâmetro RTSP <c>eventtopic</c> (dialeto ConcreteSet da Axis).
/// </summary>
/// <remarks>
/// Declarações e mensagens usam os prefixos <c>tns1</c>/<c>tnsaxis</c>; o filtro usa <c>onvif</c>/<c>axis</c>
/// (documentação Axis, "Event data streaming"). <see cref="Normalize"/> converte a forma das declarações para a do filtro.
/// <c>//.</c> no fim seleciona o tópico e toda a subárvore; sem ele, só o tópico exato. <c>|</c> combina caminhos.
/// </remarks>
public static partial class EventTopicFilter
{
    private static readonly IReadOnlyDictionary<string, string> FilterPrefixes = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["tns1"] = "onvif",
        ["onvif"] = "onvif",
        ["tnsaxis"] = "axis",
        ["axis"] = "axis"
    };

    private static readonly IReadOnlyDictionary<string, string> CanonicalPrefixes = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["onvif"] = OnvifNamespaces.CanonicalTopicPrefixes[OnvifNamespaces.OnvifTopics],
        ["axis"] = OnvifNamespaces.CanonicalTopicPrefixes[OnvifNamespaces.AxisTopics]
    };

    [GeneratedRegex(@"^[A-Za-z_][\w.\-]*$")]
    private static partial Regex SegmentName();

    /// <summary>
    /// Valida e converte um filtro para a sintaxe aceita pela câmera.
    /// </summary>
    /// <exception cref="ArgumentException">Sintaxe inválida, com o motivo em português.</exception>
    public static string Normalize(string filter)
    {
        ArgumentNullException.ThrowIfNull(filter);
        var paths = filter.Split('|', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        if (paths.Length == 0)
            throw new ArgumentException("Filtro de tópico vazio.");
        return string.Join('|', paths.Select(p => NormalizePath(p, filter)));
    }

    /// <summary>Filtro (já normalizado) que corresponde a um tópico declarado na forma canônica (<c>tns1:…/tnsaxis:…</c>).</summary>
    public static bool Matches(string normalizedFilter, string canonicalTopic) =>
        normalizedFilter.Split('|').Any(path =>
        {
            var subtree = path.EndsWith("//.", StringComparison.Ordinal);
            var canonical = ToCanonical(subtree ? path[..^3] : path);
            return subtree
                ? canonicalTopic == canonical || canonicalTopic.StartsWith(canonical + "/", StringComparison.Ordinal)
                : canonicalTopic == canonical;
        });

    /// <summary>Expressão de filtro para um tópico declarado; nulo se algum segmento usa namespace sem prefixo de filtro conhecido.</summary>
    public static string? FromCanonicalTopic(string canonicalTopic, bool subtree = false)
    {
        var segments = canonicalTopic.Split('/');
        for (var i = 0; i < segments.Length; i++)
        {
            var colon = segments[i].IndexOf(':');
            if (colon < 0)
                continue;
            if (segments[i].StartsWith('{') || !FilterPrefixes.TryGetValue(segments[i][..colon], out var prefix))
                return null;
            segments[i] = prefix + segments[i][colon..];
        }
        return string.Join('/', segments) + (subtree ? "//." : string.Empty);
    }

    private static string NormalizePath(string path, string original)
    {
        if (path.Any(char.IsWhiteSpace) || path.IndexOfAny(new[] { '&', '?', '#', ',', '*' }) >= 0)
            throw new ArgumentException($"Filtro '{original}': caracteres não permitidos (espaço, & ? # , *).");

        var subtree = path.EndsWith("//.", StringComparison.Ordinal);
        var body = subtree ? path[..^3] : path;
        var segments = body.Split('/');
        if (segments.Any(string.IsNullOrEmpty))
            throw new ArgumentException($"Filtro '{original}': segmento vazio. Use '//.' só no fim para incluir subtópicos.");

        for (var i = 0; i < segments.Length; i++)
        {
            var colon = segments[i].IndexOf(':');
            var name = colon < 0 ? segments[i] : segments[i][(colon + 1)..];
            if (colon >= 0)
            {
                var prefix = segments[i][..colon];
                if (!FilterPrefixes.TryGetValue(prefix, out var mapped))
                    throw new ArgumentException($"Filtro '{original}': prefixo '{prefix}' desconhecido. Use onvif: (tns1) ou axis: (tnsaxis).");
                segments[i] = $"{mapped}:{name}";
            }
            else if (i == 0)
            {
                throw new ArgumentException($"Filtro '{original}': o primeiro segmento precisa de prefixo (onvif: ou axis:).");
            }
            if (!SegmentName().IsMatch(name))
                throw new ArgumentException($"Filtro '{original}': nome de tópico inválido '{name}'.");
        }

        return string.Join('/', segments) + (subtree ? "//." : string.Empty);
    }

    private static string ToCanonical(string normalizedPath) =>
        string.Join('/', normalizedPath.Split('/').Select(s =>
        {
            var colon = s.IndexOf(':');
            return colon < 0 ? s : CanonicalPrefixes[s[..colon]] + s[colon..];
        }));
}
