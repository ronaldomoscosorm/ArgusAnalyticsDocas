using System.Globalization;
using RMTecnologia.ArgusMetadataCollector.Core.Helpers;
using RMTecnologia.ArgusMetadataCollector.Core.Models.Entities;

namespace RMTecnologia.ArgusMetadataCollector.Core.Overlay;

/// <summary>Converte o total acumulado da câmera em passagens do dia. Mesma regra de <c>docs/contagem-pessoas.sql</c>.</summary>
public static class PeopleCounterMath
{
    private const string ObjectClass = "human";
    private const string ClassTotalItem = "totalHuman";

    /// <summary>Início do dia de contagem que contém <paramref name="nowUtc"/>.</summary>
    /// <param name="nowUtc">Momento avaliado.</param>
    /// <param name="resetMinutes">Horário do reinício diário, em minutos.</param>
    /// <param name="manualResetUtc">Zeragem pelo usuário, que encurta o dia em que ocorreu.</param>
    public static DateTime PeriodStart(DateTime nowUtc, int resetMinutes, DateTime? manualResetUtc = null)
    {
        var local = TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(nowUtc, DateTimeKind.Utc), BrazilTime.SaoPaulo);
        var start = local.Date.AddMinutes(resetMinutes);
        if (start > local)
            start = start.AddDays(-1);
        var startUtc = TimeZoneInfo.ConvertTimeToUtc(DateTime.SpecifyKind(start, DateTimeKind.Unspecified), BrazilTime.SaoPaulo);
        return manualResetUtc is { } manual && manual > startUtc && manual <= nowUtc ? manual : startUtc;
    }

    /// <summary>Aplica um evento de cruzamento ao contador. Só pessoas são contadas.</summary>
    /// <param name="counter">Contador da regra.</param>
    /// <param name="receivedAtUtc">Recebimento no coletor, que define o dia.</param>
    /// <param name="periodStartUtc">Início do dia a que o evento pertence.</param>
    /// <param name="data">Itens Data do evento.</param>
    public static void Apply(PeopleCounter counter, DateTime receivedAtUtc, DateTime periodStartUtc, IReadOnlyDictionary<string, string?> data)
    {
        ArgumentNullException.ThrowIfNull(counter);
        ArgumentNullException.ThrowIfNull(data);

        // Sem nenhum total por classe, a regra conta uma classe só e vale o total geral.
        var hasClasses = data.Keys.Any(k => k.Length > 5 && k.StartsWith("total", StringComparison.Ordinal) && char.IsUpper(k[5]));
        if (!long.TryParse(data.GetValueOrDefault(hasClasses ? ClassTotalItem : "total"), NumberStyles.None, CultureInfo.InvariantCulture, out var total))
            return;
        var reset = ParseTime(data.GetValueOrDefault("resetTime"));

        long delta;
        if (counter.LastTotal is not { } last)
        {
            // Só um acumulado zerado dentro do dia pertence inteiro a ele; senão conta-se apenas a passagem recebida.
            var isPerson = !hasClasses || string.Equals(data.GetValueOrDefault("reason"), ObjectClass, StringComparison.OrdinalIgnoreCase);
            delta = reset >= periodStartUtc ? total : isPerson ? Math.Min(total, 1) : 0;
        }
        else if (reset is not null && counter.LastResetUtc is not null ? reset > counter.LastResetUtc : total < last)
            delta = total;
        else if (reset < counter.LastResetUtc || total <= last)
            return;
        else
            delta = total - last;

        counter.LastTotal = total;
        counter.LastResetUtc = reset;
        if (delta == 0)
            return;
        StartPeriod(counter, periodStartUtc);
        counter.PeriodCount += delta;
        counter.LastCrossingUtc = receivedAtUtc;
    }

    /// <summary>Zera o acumulado quando o dia de contagem mudou.</summary>
    public static void StartPeriod(PeopleCounter counter, DateTime periodStartUtc)
    {
        ArgumentNullException.ThrowIfNull(counter);
        if (counter.PeriodStartUtc == periodStartUtc)
            return;
        counter.PeriodStartUtc = periodStartUtc;
        counter.PeriodCount = 0;
    }

    /// <remarks>A câmera envia o deslocamento sem dois-pontos ("-0300").</remarks>
    private static DateTime? ParseTime(string? value)
    {
        if (value is { Length: > 5 } && value[^5] is '+' or '-')
            value = value!.Insert(value.Length - 2, ":");
        return DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var time) ? time.UtcDateTime : null;
    }
}
