using System.Globalization;

namespace RMTecnologia.ArgusMetadataCollector.Core.Helpers;

/// <summary>Conversões entre UTC (armazenamento) e America/Sao_Paulo (exibição e entrada do usuário).</summary>
public static class BrazilTime
{
    private static readonly string[] LocalFormats =
    {
        "dd/MM/yyyy", "dd/MM/yyyy HH:mm", "dd/MM/yyyy HH:mm:ss",
        "yyyy-MM-dd", "yyyy-MM-dd HH:mm", "yyyy-MM-dd HH:mm:ss", "yyyy-MM-ddTHH:mm", "yyyy-MM-ddTHH:mm:ss"
    };

    public static TimeZoneInfo SaoPaulo { get; } = Resolve();

    /// <summary>
    /// Interpreta um horário informado pelo usuário e devolve UTC.
    /// Com offset/Z (ISO 8601) o offset informado é respeitado; sem offset, vale America/Sao_Paulo.
    /// </summary>
    public static bool TryParseToUtc(string? text, out DateTime utc)
    {
        utc = default;
        if (string.IsNullOrWhiteSpace(text))
            return false;
        text = text.Trim();

        if ((text.EndsWith('Z') || text.Contains('+') || text.LastIndexOf('-') > 9)
            && DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.None, out var withOffset))
        {
            utc = withOffset.UtcDateTime;
            return true;
        }

        if (DateTime.TryParseExact(text, LocalFormats, CultureInfo.InvariantCulture, DateTimeStyles.None, out var local))
        {
            utc = TimeZoneInfo.ConvertTimeToUtc(DateTime.SpecifyKind(local, DateTimeKind.Unspecified), SaoPaulo);
            return true;
        }

        return false;
    }

    public static string Format(DateTime? utc) =>
        utc is null ? "-" : TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(utc.Value, DateTimeKind.Utc), SaoPaulo)
            .ToString("dd/MM/yyyy HH:mm:ss", CultureInfo.InvariantCulture);

    private static TimeZoneInfo Resolve()
    {
        foreach (var id in new[] { "America/Sao_Paulo", "E. South America Standard Time" })
        {
            try { return TimeZoneInfo.FindSystemTimeZoneById(id); }
            catch (TimeZoneNotFoundException) { }
        }
        return TimeZoneInfo.CreateCustomTimeZone("BRT", TimeSpan.FromHours(-3), "BRT", "BRT");
    }
}
