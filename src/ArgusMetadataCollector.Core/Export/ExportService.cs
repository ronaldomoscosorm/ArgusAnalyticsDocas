using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using RMTecnologia.ArgusMetadataCollector.Core.Data;
using RMTecnologia.ArgusMetadataCollector.Core.Docks;
using RMTecnologia.ArgusMetadataCollector.Core.Helpers;
using RMTecnologia.ArgusMetadataCollector.Core.Models;
using RMTecnologia.ArgusMetadataCollector.Core.Models.Entities;
using RMTecnologia.ArgusMetadataCollector.Core.Query;
using RMTecnologia.ArgusMetadataCollector.Core.Services;

namespace RMTecnologia.ArgusMetadataCollector.Core.Export;

/// <inheritdoc />
public class ExportService : IExportService
{
    private const int EventBatchSize = 1000;
    private const int RawBatchSize = 50;

    private static readonly string[] CsvHeader =
    {
        "event_id", "raw_message_id", "notification_index", "kind", "session_id", "camera_id",
        "received_at_utc", "received_at_brt", "camera_time_raw", "camera_time_utc", "camera_time_brt",
        "topic_raw", "topic", "topic_dialect", "producer_reference", "operation_raw", "operation",
        "analytics_device", "scenario_key", "analytics_event_type", "dock_code", "source_items", "key_items", "data_items"
    };

    private readonly CollectorDbContext _db;
    private readonly IDockMappingService _docks;
    private readonly TimeProvider _time;
    private readonly ILogger<ExportService> _logger;

    public ExportService(CollectorDbContext db, IDockMappingService docks, TimeProvider time, ILogger<ExportService> logger)
    {
        _db = db ?? throw new ArgumentNullException(nameof(db));
        _docks = docks ?? throw new ArgumentNullException(nameof(docks));
        _time = time ?? throw new ArgumentNullException(nameof(time));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <inheritdoc />
    public async Task<EventExportPlan> PlanEventsAsync(EventQuery query, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        var maxId = await _db.MetadataEvents.MaxAsync(x => (long?)x.Id, cancellationToken) ?? 0;
        var records = await EventFilter.Apply(_db.MetadataEvents.AsNoTracking(), query).LongCountAsync(x => x.Id <= maxId, cancellationToken);
        return new EventExportPlan(query, maxId, records, _time.GetUtcNow().UtcDateTime);
    }

    /// <inheritdoc />
    public async Task<long> WriteJsonlAsync(EventExportPlan plan, Stream output, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(output);
        var buffer = new MemoryStream();
        long written = 0;

        var docks = await _docks.CreateResolverAsync(await PlanCamerasAsync(plan, cancellationToken), cancellationToken);
        await foreach (var batch in ReadEventBatchesAsync(plan, cancellationToken))
        {
            buffer.SetLength(0);
            foreach (var e in batch)
            {
                using (var json = new Utf8JsonWriter(buffer))
                    WriteJson(json, e, docks.Resolve(e));
                buffer.WriteByte((byte)'\n');
            }
            buffer.Position = 0;
            await buffer.CopyToAsync(output, cancellationToken);
            await output.FlushAsync(cancellationToken);
            written += batch.Count;
        }

        Reconcile("JSONL", plan.Records, written);
        return written;
    }

    /// <inheritdoc />
    public async Task<long> WriteCsvAsync(EventExportPlan plan, Stream output, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(output);
        await using var writer = new StreamWriter(output, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true), 1 << 16, leaveOpen: true) { NewLine = "\r\n" };
        await writer.WriteLineAsync(string.Join(';', CsvHeader));
        long written = 0;
        var docks = await _docks.CreateResolverAsync(await PlanCamerasAsync(plan, cancellationToken), cancellationToken);

        await foreach (var batch in ReadEventBatchesAsync(plan, cancellationToken))
        {
            var sb = new StringBuilder();
            foreach (var e in batch)
            {
                AppendCsvRow(sb, e, docks.Resolve(e));
                sb.Append("\r\n");
            }
            await writer.WriteAsync(sb, cancellationToken);
            await writer.FlushAsync(cancellationToken);
            written += batch.Count;
        }

        Reconcile("CSV", plan.Records, written);
        return written;
    }

    /// <inheritdoc />
    public async Task<RawExportPlan> PlanRawAsync(EventQuery query, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        var maxRaw = await _db.RawMessages.MaxAsync(x => (long?)x.Id, cancellationToken) ?? 0;
        var maxEvent = await _db.MetadataEvents.MaxAsync(x => (long?)x.Id, cancellationToken) ?? 0;
        var byEvents = EventFilter.HasEventLevelFilters(query);
        var plan = new RawExportPlan(query, maxRaw, maxEvent, byEvents, 0, 0, _time.GetUtcNow().UtcDateTime);

        var totals = await RawSet(plan)
            .GroupBy(_ => 1)
            .Select(g => new { Count = g.LongCount(), Bytes = g.Sum(x => x.PayloadSize) })
            .SingleOrDefaultAsync(cancellationToken);
        return plan with { Messages = totals?.Count ?? 0, PayloadBytes = totals?.Bytes ?? 0 };
    }

    /// <inheritdoc />
    public async Task<long> WriteRawZipAsync(RawExportPlan plan, Stream output, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(output);
        var manifest = new List<object>();
        long written = 0, bytes = 0, lastId = 0;

        using (var zip = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true))
        {
            while (true)
            {
                var batch = await RawSet(plan)
                    .Where(x => x.Id > lastId)
                    .OrderBy(x => x.Id)
                    .Take(RawBatchSize)
                    .Include(x => x.ImportedFile)
                    .ToListAsync(cancellationToken);
                if (batch.Count == 0)
                    break;

                var ids = batch.Select(x => x.Id).ToList();
                var allEvents = await _db.MetadataEvents.AsNoTracking()
                    .Where(x => ids.Contains(x.RawMessageId))
                    .GroupBy(x => x.RawMessageId)
                    .Select(g => new { g.Key, Count = g.Count() })
                    .ToDictionaryAsync(x => x.Key, x => x.Count, cancellationToken);
                var matching = plan.SelectedByEvents
                    ? await EventFilter.Apply(_db.MetadataEvents.AsNoTracking(), plan.Query)
                        .Where(x => x.Id <= plan.MaxEventId && ids.Contains(x.RawMessageId))
                        .GroupBy(x => x.RawMessageId)
                        .Select(g => new { g.Key, Count = g.Count() })
                        .ToDictionaryAsync(x => x.Key, x => x.Count, cancellationToken)
                    : null;

                foreach (var raw in batch)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var entryName = $"messages/{raw.Id:D10}{(raw.Format == MetadataImportService.OnvifXmlFormat ? ".xml" : ".bin")}";
                    var entry = zip.CreateEntry(entryName, CompressionLevel.Fastest);
                    // ZIP guarda data sem fuso: grava o horário de Brasília; o UTC exato está no manifesto.
                    entry.LastWriteTime = TimeZoneInfo.ConvertTime(new DateTimeOffset(raw.ReceivedAtUtc, TimeSpan.Zero), BrazilTime.SaoPaulo);
                    await using (var stream = entry.Open())
                        await stream.WriteAsync(raw.Payload, cancellationToken);

                    manifest.Add(new
                    {
                        file = entryName,
                        rawMessageId = raw.Id,
                        origin = raw.Origin.ToString(),
                        cameraId = raw.CameraId,
                        sessionId = raw.CaptureSessionId,
                        connectionSegmentId = raw.ConnectionSegmentId,
                        importedFileName = raw.ImportedFile?.FileName,
                        receivedAtUtc = raw.ReceivedAtUtc,
                        captureTimeKnown = raw.CaptureTimeKnown,
                        format = raw.Format,
                        sizeBytes = raw.PayloadSize,
                        sha256 = raw.PayloadSha256,
                        parseStatus = raw.ParseStatus.ToString(),
                        parseError = raw.ParseError,
                        eventsInMessage = allEvents.GetValueOrDefault(raw.Id),
                        matchingEvents = matching?.GetValueOrDefault(raw.Id)
                    });
                    written++;
                    bytes += raw.PayloadSize;
                }

                lastId = batch[^1].Id;
                await output.FlushAsync(cancellationToken);
            }

            var manifestEntry = zip.CreateEntry("manifest.json", CompressionLevel.Optimal);
            await using var manifestStream = manifestEntry.Open();
            await JsonSerializer.SerializeAsync(manifestStream, new
            {
                generatedAtUtc = plan.CreatedAtUtc,
                filters = Describe(plan.Query),
                selection = plan.SelectedByEvents
                    ? "Mensagens com ao menos um evento que atende aos filtros; cada arquivo é a mensagem inteira."
                    : "Todas as mensagens da sessão/câmera/período de recebimento, inclusive as não interpretadas.",
                messages = written,
                payloadBytes = bytes,
                note = "Cada arquivo contém os bytes exatamente como recebidos (SHA-256 no manifesto). Documentos não foram concatenados.",
                entries = manifest
            }, new JsonSerializerOptions { WriteIndented = true }, cancellationToken);
        }

        Reconcile("ZIP", plan.Messages, written);
        return written;
    }

    private Task<List<int>> PlanCamerasAsync(EventExportPlan plan, CancellationToken cancellationToken) =>
        EventFilter.Apply(_db.MetadataEvents.AsNoTracking(), plan.Query)
            .Where(x => x.Id <= plan.MaxEventId && x.CameraId != null)
            .Select(x => x.CameraId!.Value)
            .Distinct()
            .ToListAsync(cancellationToken);

    private IQueryable<RawMessage> RawSet(RawExportPlan plan)
    {
        var q = plan.Query;
        var raws = _db.RawMessages.AsNoTracking().Where(x => x.Id <= plan.MaxRawMessageId);
        if (plan.SelectedByEvents)
        {
            var ids = EventFilter.Apply(_db.MetadataEvents.AsNoTracking(), q)
                .Where(x => x.Id <= plan.MaxEventId)
                .Select(x => x.RawMessageId);
            return raws.Where(x => ids.Contains(x.Id));
        }

        if (q.SessionId is { } sessionId)
            raws = raws.Where(x => x.CaptureSessionId == sessionId);
        if (q.CameraId is { } cameraId)
            raws = raws.Where(x => x.CameraId == cameraId);
        if (q.FromUtc is { } from)
            raws = raws.Where(x => x.ReceivedAtUtc >= from);
        if (q.ToUtc is { } to)
            raws = raws.Where(x => x.ReceivedAtUtc < to);
        return raws;
    }

    private async IAsyncEnumerable<List<MetadataEvent>> ReadEventBatchesAsync(EventExportPlan plan,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken)
    {
        long lastId = 0;
        while (true)
        {
            var batch = await EventFilter.Apply(_db.MetadataEvents.AsNoTracking(), plan.Query)
                .Where(x => x.Id > lastId && x.Id <= plan.MaxEventId)
                .OrderBy(x => x.Id)
                .Take(EventBatchSize)
                .Include(x => x.Items)
                .AsSplitQuery()
                .ToListAsync(cancellationToken);
            if (batch.Count == 0)
                yield break;

            lastId = batch[^1].Id;
            yield return batch;
        }
    }

    private void Reconcile(string format, long expected, long written)
    {
        if (expected != written)
            _logger.LogWarning("Exportação {Format}: {Written} registro(s) gravado(s), {Expected} previsto(s) — registros excluídos durante a exportação?",
                format, written, expected);
        else
            _logger.LogInformation("Exportação {Format} concluída: {Written} registro(s)", format, written);
    }

    private static IEnumerable<MetadataEventItem> Ordered(MetadataEvent e, MessageItemGroup group) =>
        e.Items.Where(i => i.Group == group).OrderBy(i => i.Ordinal);

    private static void WriteJson(Utf8JsonWriter w, MetadataEvent e, string? dockCode)
    {
        w.WriteStartObject();
        w.WriteNumber("eventId", e.Id);
        w.WriteNumber("rawMessageId", e.RawMessageId);
        w.WriteNumber("notificationIndex", e.NotificationIndex);
        w.WriteString("kind", e.Kind.ToString());
        WriteNullable(w, "sessionId", e.CaptureSessionId);
        WriteNullable(w, "cameraId", e.CameraId);
        w.WriteString("receivedAtUtc", e.ReceivedAtUtc);
        w.WriteString("cameraTimeRaw", e.CameraTimeRaw);
        if (e.CameraTimeUtc is { } cameraTime) w.WriteString("cameraTimeUtc", cameraTime); else w.WriteNull("cameraTimeUtc");
        w.WriteString("topicRaw", e.TopicRaw);
        w.WriteString("topic", e.Topic);
        w.WriteString("topicDialect", e.TopicDialect);
        w.WriteString("producerReference", e.ProducerReference);
        w.WriteString("operationRaw", e.OperationRaw);
        w.WriteString("operation", e.Operation.ToString());
        WriteNullable(w, "analyticsDevice", e.AnalyticsDevice);
        w.WriteString("scenarioKey", e.ScenarioKey);
        w.WriteString("analyticsEventType", e.AnalyticsEventType);
        w.WriteString("dockCode", dockCode);
        foreach (var (name, group) in new[] { ("source", MessageItemGroup.Source), ("key", MessageItemGroup.Key), ("data", MessageItemGroup.Data) })
        {
            w.WriteStartArray(name);
            foreach (var i in Ordered(e, group))
                WriteItem(w, i);
            w.WriteEndArray();
        }
        w.WriteEndObject();
    }

    private static void WriteItem(Utf8JsonWriter w, MetadataEventItem i)
    {
        w.WriteStartObject();
        w.WriteString("name", i.Name);
        w.WriteString("value", i.Value);
        if (i.IsElementItem)
            w.WriteBoolean("element", true);
        w.WriteEndObject();
    }

    private static void WriteNullable(Utf8JsonWriter w, string name, long? value)
    {
        if (value is { } v) w.WriteNumber(name, v); else w.WriteNull(name);
    }

    private static string ItemsJson(MetadataEvent e, MessageItemGroup group)
    {
        var buffer = new MemoryStream();
        using (var w = new Utf8JsonWriter(buffer))
        {
            w.WriteStartArray();
            foreach (var i in Ordered(e, group))
                WriteItem(w, i);
            w.WriteEndArray();
        }
        return Encoding.UTF8.GetString(buffer.ToArray());
    }

    private static void AppendCsvRow(StringBuilder sb, MetadataEvent e, string? dockCode)
    {
        string?[] values =
        {
            Number(e.Id), Number(e.RawMessageId), Number(e.NotificationIndex), e.Kind.ToString(),
            Number(e.CaptureSessionId), Number(e.CameraId),
            Iso(e.ReceivedAtUtc), Local(e.ReceivedAtUtc), e.CameraTimeRaw, Iso(e.CameraTimeUtc), Local(e.CameraTimeUtc),
            e.TopicRaw, e.Topic, e.TopicDialect, e.ProducerReference, e.OperationRaw, e.Operation.ToString(),
            Number(e.AnalyticsDevice), e.ScenarioKey, e.AnalyticsEventType, dockCode,
            ItemsJson(e, MessageItemGroup.Source), ItemsJson(e, MessageItemGroup.Key), ItemsJson(e, MessageItemGroup.Data)
        };
        for (var i = 0; i < values.Length; i++)
        {
            if (i > 0)
                sb.Append(';');
            sb.Append(CsvField(values[i]));
        }
    }

    /// <summary>
    /// Aspas quando necessário e neutralização de fórmulas: valores iniciados por = + - @ TAB ou CR recebem um apóstrofo
    /// na frente para que planilhas não os executem. O valor original continua íntegro no JSONL e no XML.
    /// </summary>
    internal static string CsvField(string? value)
    {
        if (string.IsNullOrEmpty(value))
            return string.Empty;
        if (value[0] is '=' or '+' or '-' or '@' or '\t' or '\r')
            value = "'" + value;
        return value.IndexOfAny(new[] { ';', '"', '\r', '\n', ',' }) >= 0
            ? "\"" + value.Replace("\"", "\"\"") + "\""
            : value;
    }

    private static string? Number(long? value) => value?.ToString(CultureInfo.InvariantCulture);
    private static string? Iso(DateTime? utc) => utc?.ToString("yyyy-MM-ddTHH:mm:ss.fffffffZ", CultureInfo.InvariantCulture);
    private static string? Local(DateTime? utc) => utc is null ? null
        : TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(utc.Value, DateTimeKind.Utc), BrazilTime.SaoPaulo).ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);

    private static object Describe(EventQuery q) => new
    {
        q.SessionId,
        q.CameraId,
        q.ScenarioKey,
        q.Topic,
        operation = q.Operation?.ToString(),
        q.FromUtc,
        q.ToUtc,
        timeBasis = q.TimeBasis.ToString()
    };
}
