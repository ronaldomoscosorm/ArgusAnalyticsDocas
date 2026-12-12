using System.Collections.Concurrent;
using Microsoft.EntityFrameworkCore;
using RMTecnologia.ArgusMetadataCollector.Core.Analytics;
using RMTecnologia.ArgusMetadataCollector.Core.Data;
using RMTecnologia.ArgusMetadataCollector.Core.Models;
using RMTecnologia.ArgusMetadataCollector.Core.Models.Entities;

namespace RMTecnologia.ArgusMetadataCollector.Core.Overlay;

/// <summary>Entradas e saídas do dia.</summary>
public sealed record PeopleCount(long Entries, long Exits)
{
    public long Total => Entries - Exits;
}

/// <summary>Atualiza a contagem de pessoas com os eventos já gravados no banco local.</summary>
public interface IPeopleCountingService
{
    /// <summary>Processa os eventos novos e devolve a contagem do dia por câmera que tem regra cadastrada.</summary>
    /// <remarks>Não aceita chamadas simultâneas; quem chama serializa.</remarks>
    Task<IReadOnlyDictionary<int, PeopleCount>> UpdateAsync(int resetMinutes, DateTime? manualResetUtc, CancellationToken cancellationToken = default);
}

/// <summary>Último evento examinado por regra. Em memória, para não gravar no banco a cada ciclo sem passagens.</summary>
public sealed class PeopleCountingCursor
{
    internal ConcurrentDictionary<int, long> LastExamined { get; } = new();
}

/// <inheritdoc />
public class PeopleCountingService : IPeopleCountingService
{
    private const int IdWindow = 20_000;

    private readonly CollectorDbContext _db;
    private readonly PeopleCountingCursor _cursor;
    private readonly TimeProvider _time;

    public PeopleCountingService(CollectorDbContext db, PeopleCountingCursor cursor, TimeProvider time)
    {
        _db = db ?? throw new ArgumentNullException(nameof(db));
        _cursor = cursor ?? throw new ArgumentNullException(nameof(cursor));
        _time = time ?? throw new ArgumentNullException(nameof(time));
    }

    /// <inheritdoc />
    public async Task<IReadOnlyDictionary<int, PeopleCount>> UpdateAsync(int resetMinutes, DateTime? manualResetUtc, CancellationToken cancellationToken = default)
    {
        var period = PeopleCounterMath.PeriodStart(_time.GetUtcNow().UtcDateTime, resetMinutes, manualResetUtc);
        var counters = await _db.PeopleCounters.ToListAsync(cancellationToken);
        if (counters.Count == 0)
            return new Dictionary<int, PeopleCount>();

        var newest = await _db.MetadataEvents.AsNoTracking().OrderByDescending(e => e.Id).Select(e => e.Id).FirstOrDefaultAsync(cancellationToken);
        foreach (var counter in counters.Where(c => c.PeriodStartUtc is null))
        {
            // Um dia antes, para partir de um acumulado conhecido e não perder as primeiras passagens do dia.
            var since = period.AddDays(-1);
            counter.LastEventId = await _db.MetadataEvents.AsNoTracking().Where(e => e.ReceivedAtUtc < since)
                .OrderByDescending(e => e.ReceivedAtUtc).ThenByDescending(e => e.Id).Select(e => e.Id).FirstOrDefaultAsync(cancellationToken);
            counter.LastTotal = null;
            counter.LastResetUtc = null;
            counter.LastCrossingUtc = null;
            _cursor.LastExamined.TryRemove(counter.Id, out _);
            PeopleCounterMath.StartPeriod(counter, period);
        }

        long Examined(PeopleCounter c) => Math.Max(c.LastEventId, _cursor.LastExamined.GetValueOrDefault(c.Id));
        for (var from = counters.Min(Examined); from < newest; from += IdWindow)
            await ProcessAsync(counters, Examined, from, Math.Min(newest, from + IdWindow), resetMinutes, manualResetUtc, cancellationToken);

        foreach (var counter in counters)
            PeopleCounterMath.StartPeriod(counter, period);
        await _db.SaveChangesAsync(cancellationToken);
        foreach (var counter in counters)
            _cursor.LastExamined[counter.Id] = Math.Max(newest, _cursor.LastExamined.GetValueOrDefault(counter.Id));

        return counters.GroupBy(c => c.CameraId).ToDictionary(g => g.Key, Sum);
    }

    /// <summary>Soma as regras de entrada e de saída.</summary>
    public static PeopleCount Sum(IEnumerable<PeopleCounter> counters)
    {
        var list = counters.ToList();
        return new PeopleCount(list.Where(c => c.Direction == CountingDirection.In).Sum(c => c.PeriodCount),
            list.Where(c => c.Direction == CountingDirection.Out).Sum(c => c.PeriodCount));
    }

    private async Task ProcessAsync(List<PeopleCounter> counters, Func<PeopleCounter, long> examined, long from, long to, int resetMinutes, DateTime? manualResetUtc,
        CancellationToken cancellationToken)
    {
        // Filtra só pela chave primária: os índices por cenário e câmera levariam a ler todo o histórico a cada ciclo.
        // Arquivos importados (sem sessão) não são passagens de agora.
        var events = await _db.MetadataEvents.AsNoTracking()
            .Where(e => e.Id > from && e.Id <= to && e.AnalyticsEventType == "" && e.Operation != PropertyOperation.Initialized)
            .OrderBy(e => e.Id)
            .Select(e => new { e.Id, e.CameraId, e.CaptureSessionId, e.AnalyticsDevice, e.ScenarioKey, e.ReceivedAtUtc })
            .ToListAsync(cancellationToken);

        var matches = events.Where(e => e.CaptureSessionId is not null)
            .Select(e => (Event: e, Counter: counters.FirstOrDefault(c =>
                c.CameraId == e.CameraId && c.Device == (e.AnalyticsDevice ?? 1) && c.ScenarioKey == e.ScenarioKey && e.Id > examined(c))))
            .Where(m => m.Counter is not null)
            .ToList();

        foreach (var chunk in matches.Chunk(500))
        {
            var ids = chunk.Select(m => m.Event.Id).ToList();
            var items = (await _db.MetadataEventItems.AsNoTracking()
                    .Where(i => ids.Contains(i.MetadataEventId) && i.Group == MessageItemGroup.Data && !i.IsElementItem)
                    .OrderBy(i => i.Ordinal).Select(i => new { i.MetadataEventId, i.Name, i.Value }).ToListAsync(cancellationToken))
                .ToLookup(i => i.MetadataEventId);
            foreach (var (e, counter) in chunk)
            {
                var data = items[e.Id].GroupBy(i => i.Name).ToDictionary(g => g.Key, g => g.First().Value);
                if (!ScenarioTypes.IsCounting(data.GetValueOrDefault(ScenarioTypes.ItemName)))
                    continue;
                PeopleCounterMath.Apply(counter!, e.ReceivedAtUtc, PeopleCounterMath.PeriodStart(e.ReceivedAtUtc, resetMinutes, manualResetUtc), data);
                counter!.LastEventId = e.Id;
            }
        }
    }
}
