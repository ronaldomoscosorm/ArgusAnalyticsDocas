using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using RMTecnologia.ArgusMetadataCollector.Core.Data;
using RMTecnologia.ArgusMetadataCollector.Core.Models;
using RMTecnologia.ArgusMetadataCollector.Core.Models.Entities;
using RMTecnologia.ArgusMetadataCollector.Core.Parsing;

namespace RMTecnologia.ArgusMetadataCollector.Core.Services;

/// <inheritdoc />
public class MessageProcessingService : IMessageProcessingService
{
    private readonly CollectorDbContext _db;
    private readonly IOnvifMetadataParser _parser;
    private readonly ILogger<MessageProcessingService> _logger;

    public MessageProcessingService(CollectorDbContext db, IOnvifMetadataParser parser, ILogger<MessageProcessingService> logger)
    {
        _db = db ?? throw new ArgumentNullException(nameof(db));
        _parser = parser ?? throw new ArgumentNullException(nameof(parser));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <inheritdoc />
    public async Task<int> ProcessAsync(long rawMessageId, ParsedMetadataDocument? preParsed = null, CancellationToken cancellationToken = default)
    {
        var raw = await _db.RawMessages.SingleOrDefaultAsync(x => x.Id == rawMessageId, cancellationToken)
            ?? throw new KeyNotFoundException($"Mensagem {rawMessageId} não encontrada.");

        ParsedMetadataDocument? parsed = preParsed;
        string? error = null;
        try
        {
            parsed ??= _parser.Parse(raw.Payload);
        }
        catch (MetadataParseException ex)
        {
            error = ex.Message;
            _logger.LogWarning(ex, "Falha ao interpretar mensagem {RawMessageId}; payload preservado", rawMessageId);
        }

        await using var transaction = await _db.Database.BeginTransactionAsync(cancellationToken);

        await _db.MetadataEvents.Where(x => x.RawMessageId == rawMessageId).ExecuteDeleteAsync(cancellationToken);

        var events = parsed?.Records.Select(r => ToEntity(raw, r)).ToList() ?? new List<MetadataEvent>();
        _db.MetadataEvents.AddRange(events);

        raw.ParseStatus = parsed is null ? ParseStatus.Failed : ParseStatus.Parsed;
        raw.ParseError = error;
        raw.ParsedAtUtc = DateTime.UtcNow;
        raw.ParserVersion = _parser.Version;

        await _db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        _db.ChangeTracker.Clear();

        _logger.LogDebug("Mensagem {RawMessageId} processada: {EventCount} registros, status {Status}",
            rawMessageId, events.Count, raw.ParseStatus);

        return events.Count;
    }

    private static MetadataEvent ToEntity(RawMessage raw, ParsedRecord record) => new()
    {
        RawMessageId = raw.Id,
        NotificationIndex = record.Index,
        Kind = record.Kind,
        CameraId = raw.CameraId,
        CaptureSessionId = raw.CaptureSessionId,
        ReceivedAtUtc = raw.ReceivedAtUtc,
        CameraTimeRaw = record.CameraTimeRaw,
        CameraTimeUtc = record.CameraTimeUtc,
        TopicRaw = record.TopicRaw,
        Topic = record.Topic,
        TopicDialect = record.TopicDialect,
        ProducerReference = record.ProducerReference,
        OperationRaw = record.OperationRaw,
        Operation = record.Operation,
        AnalyticsDevice = record.AnalyticsDevice,
        ScenarioKey = record.ScenarioKey,
        AnalyticsEventType = record.AnalyticsEventType,
        Items = record.Items.Select(i => new MetadataEventItem
        {
            Group = i.Group,
            Ordinal = i.Ordinal,
            Name = i.Name,
            Value = i.Value,
            IsElementItem = i.IsElementItem
        }).ToList()
    };
}
