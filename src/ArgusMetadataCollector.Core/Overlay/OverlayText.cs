using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using RMTecnologia.ArgusMetadataCollector.Core.Configuration;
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
    public const int MaxSlot = 16;

    /// <summary>Validado aqui; o SQLite não aplica o tamanho declarado na coluna.</summary>
    public const int MaxTemplateLength = 500;

    /// <summary>Exibido no lugar de um total negativo e do tempo de uma doca livre.</summary>
    public const string InvalidTotal = "--";

    public static readonly IReadOnlyList<string> Positions = new[] { "topLeft", "top", "topRight", "bottomLeft", "bottom", "bottomRight" };
    public static readonly IReadOnlyList<string> Colors = new[] { "black", "white", "red", "transparent", "semiTransparent" };

    private const string Entries = "{entradas}";
    private const string Exits = "{saidas}";
    private const string Total = "{total}";

    private const string FieldHelp = "Use {entradas}, {saidas}, {total}, {alarme:DOCA} ou {tempo:DOCA}.";

    [GeneratedRegex(@"\{[^{}\r\n]*\}")]
    private static partial Regex Placeholder();

    /// <summary>Campo de doca: <c>{alarme:D01}</c> ou <c>{tempo:D01}</c>.</summary>
    [GeneratedRegex(@"^\{(?<kind>alarme|tempo):\s*(?<dock>[^{}]*[^{}\s])\s*\}$", RegexOptions.IgnoreCase)]
    private static partial Regex DockField();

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
        var fields = FieldsOf(overlay.Template);
        if (fields.FirstOrDefault(f => !IsCounting(f) && !DockField().IsMatch(f)) is { } unknown)
            throw new ArgumentException($"Campo desconhecido no texto: {unknown}. {FieldHelp}");
        if (Placeholder().Replace(overlay.Template, string.Empty).IndexOfAny(new[] { '{', '}' }) >= 0)
            throw new ArgumentException($"Há uma chave sem par no texto. {FieldHelp}");
        if (DigitAfterPlaceholder().IsMatch(overlay.Template))
            throw new ArgumentException("Separe o campo do número seguinte com um espaço.");
        if (!Positions.Contains(overlay.Position))
            throw new ArgumentException($"Posição inválida: {overlay.Position}.");
        if (!Colors.Contains(overlay.TextColor) || !Colors.Contains(overlay.BackgroundColor))
            throw new ArgumentException("Cor inválida.");
        if (overlay.FontSize is < 8 or > 200)
            throw new ArgumentException("Tamanho da fonte deve ficar entre 8 e 200.");
        if (fields.Count > MaxSlot)
            throw new ArgumentException($"O texto usa {fields.Count} campos diferentes; a câmera aceita até {MaxSlot}.");
        var lastStart = MaxSlot - Math.Max(1, fields.Count) + 1;
        if (overlay.FirstSlot < 1 || overlay.FirstSlot > lastStart)
            throw new ArgumentException($"Com {fields.Count} campo(s) no texto, o primeiro slot deve ficar entre 1 e {lastStart}.");
    }

    /// <summary>Campos diferentes do texto, na ordem em que aparecem; cada um ocupa um slot.</summary>
    public static IReadOnlyList<string> FieldsOf(string template) => Placeholder().Matches(template).Select(m => m.Value).Distinct().ToList();

    /// <summary>Verdadeiro quando o texto exibe a contagem de pessoas.</summary>
    public static bool UsesCounting(string template) => FieldsOf(template).Any(IsCounting);

    /// <summary>Docas exibidas no texto, em maiúsculas.</summary>
    public static IReadOnlySet<string> DocksOf(string template) => FieldsOf(template).Select(f => DockField().Match(f))
        .Where(m => m.Success).Select(m => m.Groups["dock"].Value.ToUpperInvariant()).ToHashSet();

    /// <summary>Deixa os campos de doca na forma <c>{alarme:D01}</c>.</summary>
    public static string Canonical(string template) => Placeholder().Replace(template, p =>
        DockField().Match(p.Value) is { Success: true } m
            ? $"{{{m.Groups["kind"].Value.ToLowerInvariant()}:{m.Groups["dock"].Value.ToUpperInvariant()}}}"
            : p.Value);

    private static bool IsCounting(string field) => field is Entries or Exits or Total;

    /// <summary>Dois overlays da mesma câmera não podem usar o mesmo slot.</summary>
    public static bool SlotsOverlap(CameraOverlay a, CameraOverlay b) =>
        a.FirstSlot < b.FirstSlot + FieldsOf(b.Template).Count && b.FirstSlot < a.FirstSlot + FieldsOf(a.Template).Count;

    /// <summary>Slots do overlay para mensagens: <c>#D1 a #D3</c>.</summary>
    public static string SlotRange(CameraOverlay overlay) =>
        FieldsOf(overlay.Template).Count is var n && n > 1 ? $"#D{overlay.FirstSlot} a #D{overlay.FirstSlot + n - 1}" : $"#D{overlay.FirstSlot}";

    public static OverlayLayout LayoutOf(CameraOverlay overlay)
    {
        var fields = FieldsOf(overlay.Template).ToList();
        var text = new StringBuilder();
        var position = 0;
        foreach (Match field in Placeholder().Matches(overlay.Template))
        {
            text.Append(Escape(overlay.Template[position..field.Index])).Append("#D").Append(overlay.FirstSlot + fields.IndexOf(field.Value));
            position = field.Index + field.Length;
        }
        text.Append(Escape(overlay.Template[position..]));
        return new OverlayLayout(text.ToString(), overlay.Position, overlay.FontSize, overlay.TextColor, overlay.BackgroundColor);
    }

    /// <summary>% e # são modificadores na câmera; dobrados, aparecem como texto.</summary>
    private static string Escape(string text) => text.Replace("\r", string.Empty).Replace("%", "%%").Replace("#", "##");

    /// <summary>Valor de cada slot usado pelo texto. Texto sem campos não usa slots.</summary>
    /// <param name="overlay">Overlay.</param>
    /// <param name="count">Contagem do dia; nula = sem dados confiáveis.</param>
    /// <param name="partial">Falta dado recente de alguma câmera somada.</param>
    /// <param name="allowNegative">
    /// Verdadeiro para o saldo de uma entre várias câmeras, em que se entra por uma porta e sai por outra.
    /// Falso para o total do site: negativo é inconsistência e aparece como <see cref="InvalidTotal"/>.
    /// </param>
    /// <param name="docks">Situação por doca; doca ausente = sem dados.</param>
    /// <param name="settings">Textos de cada situação.</param>
    public static IReadOnlyDictionary<int, string> ValuesOf(CameraOverlay overlay, PeopleCount? count, bool partial, bool allowNegative,
        IReadOnlyDictionary<string, DockNow> docks, OverlaySettings settings)
    {
        string Value(string field)
        {
            if (DockField().Match(field) is { Success: true } match)
            {
                var dock = docks.GetValueOrDefault(match.Groups["dock"].Value.ToUpperInvariant()) ?? DockNow.NoData;
                return match.Groups["kind"].Value.Equals("tempo", StringComparison.OrdinalIgnoreCase) ? Duration(dock.Elapsed) : AlarmOf(dock, settings);
            }
            if (count is null)
                return settings.StaleText;
            var value = field switch
            {
                Entries => $"{count.Entries}",
                Exits => $"{count.Exits}",
                _ => count.Total < 0 && !allowNegative ? InvalidTotal : $"{count.Total}"
            };
            return partial ? $"{value} (parcial)" : value;
        }
        return FieldsOf(overlay.Template).Select((field, i) => (Slot: overlay.FirstSlot + i, Value: Value(field))).ToDictionary(v => v.Slot, v => v.Value);
    }

    /// <summary>Texto com os valores enviados no lugar dos campos.</summary>
    public static string Render(CameraOverlay overlay, IReadOnlyDictionary<int, string> values)
    {
        var fields = FieldsOf(overlay.Template).ToList();
        return Placeholder().Replace(overlay.Template, m => values.GetValueOrDefault(overlay.FirstSlot + fields.IndexOf(m.Value)) ?? string.Empty);
    }

    private static string AlarmOf(DockNow dock, OverlaySettings settings) =>
        !dock.Enabled ? settings.DockDisabledText
        : !dock.HasData ? settings.StaleText
        : dock.Level is null ? settings.DockFreeText
        : settings.DockLevelTexts.GetValueOrDefault(dock.Level, dock.Level);

    private static string Duration(TimeSpan? elapsed) =>
        elapsed is not { } t ? InvalidTotal : t.TotalHours < 1 ? $"{t.Minutes} min" : $"{(int)t.TotalHours} h {t.Minutes:00} min";

    /// <summary>Compara textos sem diferenciar as formas de quebra de linha aceitas pela câmera.</summary>
    public static bool Same(string a, string b) => string.Equals(Normalize(a), Normalize(b), StringComparison.Ordinal);

    /// <summary>Verdadeiro quando a câmera devolve o texto já com os valores no lugar dos slots.</summary>
    public static bool IsRenderingOf(string text, string layoutText, OverlaySettings settings)
    {
        var words = settings.DockLevelTexts.SelectMany(l => new[] { l.Key, l.Value })
            .Concat(new[] { settings.StaleText, settings.DockFreeText, settings.DockDisabledText }).Where(w => w.Length > 0).Select(Regex.Escape);
        var value = $@"(?:(?:-?\d+|{Regex.Escape(InvalidTotal)})(?: \(parcial\))?|(?:\d+ h )?\d+ min|{string.Join('|', words)})?";
        var pattern = string.Join(value, SlotToken().Split(Normalize(layoutText)).Where((_, i) => i % 2 == 0).Select(Regex.Escape));
        return Regex.IsMatch(Normalize(text), $@"\A{pattern}\z", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1))
            && Normalize(text).Any(char.IsLetter);
    }

    /// <summary>
    /// Verdadeiro quando o texto, sozinho, identifica o overlay do coletor: tem slots e palavras próprias.
    /// Um texto livre pode ser igual a outro escrito à mão na câmera.
    /// </summary>
    public static bool IsDistinctive(string layoutText) =>
        SlotToken().IsMatch(layoutText) && SlotToken().Replace(layoutText, string.Empty).Any(char.IsLetter);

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
