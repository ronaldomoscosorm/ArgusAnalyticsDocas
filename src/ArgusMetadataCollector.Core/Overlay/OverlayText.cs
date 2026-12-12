using System.Text.Json;
using System.Text.RegularExpressions;
using RMTecnologia.ArgusMetadataCollector.Core.Models;
using RMTecnologia.ArgusMetadataCollector.Core.Models.Entities;

namespace RMTecnologia.ArgusMetadataCollector.Core.Overlay;

/// <summary>Aparência do overlay na câmera, com os slots no lugar dos campos.</summary>
public sealed record OverlayLayout(string Text, string Position, int? FontSize, string TextColor, string BackgroundColor)
{
    public string Serialize() => JsonSerializer.Serialize(this);

    public static OverlayLayout? Parse(string? json) => string.IsNullOrEmpty(json) ? null : JsonSerializer.Deserialize<OverlayLayout>(json);
}

/// <summary>Modelos de texto e slots de texto dinâmico (#D1 a #D16).</summary>
public static partial class OverlayText
{
    public const int SlotsPerOverlay = 3;
    public const int MaxSlot = 16;
    public const int MaxTemplateLength = 200;

    /// <summary>Exibido no lugar de um total negativo.</summary>
    public const string InvalidTotal = "--";

    public static readonly IReadOnlyList<string> Positions = new[] { "topLeft", "top", "topRight", "bottomLeft", "bottom", "bottomRight" };
    public static readonly IReadOnlyList<string> Colors = new[] { "black", "white", "red", "transparent", "semiTransparent" };

    private static readonly string[] Fields = { "{entradas}", "{saidas}", "{total}" };

    [GeneratedRegex(@"\{[^{}\r\n]*\}")]
    private static partial Regex Placeholder();

    [GeneratedRegex(@"\}\d")]
    private static partial Regex DigitAfterPlaceholder();

    /// <summary>Texto, posição e slot iniciais de um overlay novo.</summary>
    public static CameraOverlay Default(int cameraId, OverlayKind kind) => kind == OverlayKind.Camera
        ? new CameraOverlay { CameraId = cameraId, Kind = kind, FirstSlot = 1, Position = "topLeft",
            Template = "Entradas: {entradas}\nSaídas: {saidas}\nTotal: {total}" }
        : new CameraOverlay { CameraId = cameraId, Kind = kind, FirstSlot = 4, Position = "topRight",
            Template = "RESUMO DO SITE\nEntradas: {entradas}\nSaídas: {saidas}\nTotal: {total}" };

    /// <summary>Valida texto, aparência e slots.</summary>
    /// <exception cref="ArgumentException">Configuração inválida.</exception>
    public static void Validate(CameraOverlay overlay)
    {
        ArgumentNullException.ThrowIfNull(overlay);
        if (string.IsNullOrWhiteSpace(overlay.Template) || overlay.Template.Length > MaxTemplateLength)
            throw new ArgumentException($"Informe o texto do overlay, com até {MaxTemplateLength} caracteres.");
        var fields = Placeholder().Matches(overlay.Template).Select(m => m.Value).ToList();
        if (fields.Count == 0)
            throw new ArgumentException("O texto deve usar ao menos um dos campos {entradas}, {saidas} ou {total}.");
        if (fields.FirstOrDefault(f => !Fields.Contains(f)) is { } unknown)
            throw new ArgumentException($"Campo desconhecido no texto: {unknown}. Use {{entradas}}, {{saidas}} ou {{total}}.");
        if (DigitAfterPlaceholder().IsMatch(overlay.Template))
            throw new ArgumentException("Separe o campo do número seguinte com um espaço.");
        if (!Positions.Contains(overlay.Position))
            throw new ArgumentException($"Posição inválida: {overlay.Position}.");
        if (!Colors.Contains(overlay.TextColor) || !Colors.Contains(overlay.BackgroundColor))
            throw new ArgumentException("Cor inválida.");
        if (overlay.FontSize is < 8 or > 200)
            throw new ArgumentException("Tamanho da fonte deve ficar entre 8 e 200.");
        if (overlay.FirstSlot < 1 || overlay.FirstSlot > MaxSlot - SlotsPerOverlay + 1)
            throw new ArgumentException($"O primeiro slot deve ficar entre 1 e {MaxSlot - SlotsPerOverlay + 1}.");
    }

    /// <summary>Dois overlays da mesma câmera não podem usar o mesmo slot.</summary>
    public static bool SlotsOverlap(CameraOverlay a, CameraOverlay b) => Math.Abs(a.FirstSlot - b.FirstSlot) < SlotsPerOverlay;

    public static OverlayLayout LayoutOf(CameraOverlay overlay)
    {
        // % e # são modificadores na câmera; dobrados, aparecem como texto.
        var text = overlay.Template.Replace("\r", string.Empty).Replace("%", "%%").Replace("#", "##");
        for (var i = 0; i < Fields.Length; i++)
            text = text.Replace(Fields[i], $"#D{overlay.FirstSlot + i}");
        return new OverlayLayout(text, overlay.Position, overlay.FontSize, overlay.TextColor, overlay.BackgroundColor);
    }

    /// <summary>Valor de cada slot usado pelo texto. <paramref name="count"/> nulo = sem dados confiáveis.</summary>
    /// <param name="overlay">Overlay.</param>
    /// <param name="count">Contagem do dia.</param>
    /// <param name="partial">Falta dado recente de alguma câmera somada.</param>
    /// <param name="allowNegative">
    /// Verdadeiro para o saldo de uma entre várias câmeras, em que se entra por uma porta e sai por outra.
    /// Falso para o total do site: negativo é inconsistência e aparece como <see cref="InvalidTotal"/>.
    /// </param>
    /// <param name="staleText">Texto sem dados.</param>
    public static IReadOnlyDictionary<int, string> ValuesOf(CameraOverlay overlay, PeopleCount? count, bool partial, bool allowNegative, string staleText)
    {
        string[] values;
        if (count is null)
            values = new[] { staleText, staleText, staleText };
        else
        {
            values = new[] { $"{count.Entries}", $"{count.Exits}", count.Total < 0 && !allowNegative ? InvalidTotal : $"{count.Total}" };
            if (partial)
                values = values.Select(v => $"{v} (parcial)").ToArray();
        }
        return Enumerable.Range(0, Fields.Length).Where(i => overlay.Template.Contains(Fields[i]))
            .ToDictionary(i => overlay.FirstSlot + i, i => values[i]);
    }

    /// <summary>Compara textos sem diferenciar as formas de quebra de linha aceitas pela câmera.</summary>
    public static bool Same(string a, string b) => string.Equals(Normalize(a), Normalize(b), StringComparison.Ordinal);

    /// <summary>Verdadeiro quando a câmera devolve o texto já com os valores no lugar dos slots.</summary>
    public static bool IsRenderingOf(string text, string layoutText, string staleText)
    {
        var value = $@"(?:(?:-?\d+|{Regex.Escape(InvalidTotal)})(?: \(parcial\))?|{Regex.Escape(staleText)})?";
        var pattern = string.Join(value, SlotToken().Split(Normalize(layoutText)).Where((_, i) => i % 2 == 0).Select(Regex.Escape));
        return Regex.IsMatch(Normalize(text), $@"\A{pattern}\z", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1))
            && Normalize(text).Any(char.IsLetter);
    }

    private static string Normalize(string s) =>
        s.Replace("\r", string.Empty).Replace("\\n", "\n").Replace("%0A", "\n", StringComparison.OrdinalIgnoreCase).Trim();

    /// <summary>Verdadeiro quando o texto de outro overlay exibe algum dos slots.</summary>
    public static bool UsesAnySlot(string text, IEnumerable<int> slots)
    {
        var used = SlotToken().Matches(text.Replace("##", string.Empty)).Select(m => m.Groups[1].Value).ToHashSet();
        return slots.Any(s => used.Contains(s.ToString(System.Globalization.CultureInfo.InvariantCulture)));
    }

    [GeneratedRegex(@"#D(\d+)")]
    private static partial Regex SlotToken();
}
