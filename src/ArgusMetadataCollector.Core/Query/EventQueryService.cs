using Microsoft.EntityFrameworkCore;
using RMTecnologia.ArgusMetadataCollector.Core.Data;
using RMTecnologia.ArgusMetadataCollector.Core.Models.Entities;

namespace RMTecnologia.ArgusMetadataCollector.Core.Query;

/// <inheritdoc />
public class EventQueryService : IEventQueryService
{
    public const int MaxPageSize = 1000;

    private readonly CollectorDbContext _db;

    public EventQueryService(CollectorDbContext db)
    {
        _db = db ?? throw new ArgumentNullException(nameof(db));
    }

    /// <inheritdoc />
    public async Task<PagedResult<MetadataEvent>> QueryAsync(EventQuery query, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        if (query.Page < 1 || query.PageSize is < 1 or > MaxPageSize)
            throw new ArgumentException($"Página deve ser ≥ 1 e tamanho entre 1 e {MaxPageSize}.");

        var events = EventFilter.Apply(_db.MetadataEvents.AsNoTracking(), query);

        var total = await events.LongCountAsync(cancellationToken);
        var ordered = query.TimeBasis == EventTimeBasis.Camera
            ? events.OrderByDescending(x => x.CameraTimeUtc).ThenByDescending(x => x.Id)
            : events.OrderByDescending(x => x.ReceivedAtUtc).ThenByDescending(x => x.Id);

        var items = await ordered
            .Skip((query.Page - 1) * query.PageSize)
            .Take(query.PageSize)
            .Include(x => x.Items.OrderBy(i => i.Group).ThenBy(i => i.Ordinal))
            .AsSplitQuery()
            .ToListAsync(cancellationToken);

        return new PagedResult<MetadataEvent>(items, total, query.Page, query.PageSize);
    }

    /// <inheritdoc />
    public Task<RawMessage?> GetRawMessageAsync(long rawMessageId, CancellationToken cancellationToken = default) =>
        _db.RawMessages.AsNoTracking().Include(x => x.ImportedFile).SingleOrDefaultAsync(x => x.Id == rawMessageId, cancellationToken);
}

/// <summary>Filtros de <see cref="EventQuery"/> compartilhados entre consulta e exportação.</summary>
internal static class EventFilter
{
    public static IQueryable<MetadataEvent> Apply(IQueryable<MetadataEvent> events, EventQuery query)
    {
        if (query.SessionId is { } sessionId)
            events = events.Where(x => x.CaptureSessionId == sessionId);
        if (query.CameraId is { } cameraId)
            events = events.Where(x => x.CameraId == cameraId);
        if (!string.IsNullOrWhiteSpace(query.ScenarioKey))
            events = events.Where(x => x.ScenarioKey == query.ScenarioKey);
        if (!string.IsNullOrWhiteSpace(query.Topic))
            events = events.Where(x => x.Topic != null && x.Topic.Contains(query.Topic));
        if (query.Operation is { } operation)
            events = events.Where(x => x.Operation == operation);

        if (query.TimeBasis == EventTimeBasis.Camera)
        {
            if (query.FromUtc is { } from)
                events = events.Where(x => x.CameraTimeUtc >= from);
            if (query.ToUtc is { } to)
                events = events.Where(x => x.CameraTimeUtc < to);
        }
        else
        {
            if (query.FromUtc is { } from)
                events = events.Where(x => x.ReceivedAtUtc >= from);
            if (query.ToUtc is { } to)
                events = events.Where(x => x.ReceivedAtUtc < to);
        }

        return events;
    }

    /// <summary>Verdadeiro quando algum filtro depende de campos do evento (e não só da mensagem original).</summary>
    public static bool HasEventLevelFilters(EventQuery query) =>
        !string.IsNullOrWhiteSpace(query.ScenarioKey)
        || !string.IsNullOrWhiteSpace(query.Topic)
        || query.Operation is not null
        || (query.TimeBasis == EventTimeBasis.Camera && (query.FromUtc is not null || query.ToUtc is not null));
}
