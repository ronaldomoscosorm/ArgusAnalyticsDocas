using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using RMTecnologia.ArgusMetadataCollector.Core.Data;
using RMTecnologia.ArgusMetadataCollector.Core.Models;
using RMTecnologia.ArgusMetadataCollector.Core.Models.Entities;

namespace RMTecnologia.ArgusMetadataCollector.Core.Services;

/// <inheritdoc />
public class MetadataImportService : IMetadataImportService
{
    /// <summary>Formato gravado em <see cref="RawMessage.Format"/> para XML ONVIF.</summary>
    public const string OnvifXmlFormat = "onvif-metadata-xml";

    private readonly CollectorDbContext _db;
    private readonly IMessageProcessingService _processing;
    private readonly ILogger<MetadataImportService> _logger;

    public MetadataImportService(CollectorDbContext db, IMessageProcessingService processing, ILogger<MetadataImportService> logger)
    {
        _db = db ?? throw new ArgumentNullException(nameof(db));
        _processing = processing ?? throw new ArgumentNullException(nameof(processing));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <inheritdoc />
    public async Task<XmlImportResult> ImportXmlAsync(string fileName, Stream content, int? cameraId = null, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(fileName);
        ArgumentNullException.ThrowIfNull(content);

        var bytes = await ReadAllAsync(content, cancellationToken);
        var sha = Hashing.Sha256Hex(bytes);
        var safeName = Path.GetFileName(fileName);

        _logger.LogInformation("Importando XML {FileName} ({Size} bytes, SHA-256 {Sha})", safeName, bytes.Length, sha);

        var existing = await _db.ImportedFiles.AsNoTracking().SingleOrDefaultAsync(x => x.Sha256 == sha, cancellationToken);
        if (existing is not null)
        {
            var existingRaw = await _db.RawMessages.AsNoTracking()
                .Where(x => x.ImportedFileId == existing.Id)
                .Select(x => new { x.Id, x.ParseStatus, x.ParseError })
                .SingleAsync(cancellationToken);

            _logger.LogInformation("Arquivo {FileName} já importado como {ImportedFileId}; nada alterado", safeName, existing.Id);
            return await BuildResultAsync(existing.Id, existingRaw.Id, alreadyImported: true, sha,
                existingRaw.ParseStatus, existingRaw.ParseError, cancellationToken);
        }

        if (cameraId is not null && !await _db.Cameras.AnyAsync(x => x.Id == cameraId, cancellationToken))
            throw new KeyNotFoundException($"Câmera {cameraId} não encontrada.");

        var now = DateTime.UtcNow;
        var file = new ImportedFile
        {
            FileName = safeName,
            Sha256 = sha,
            SizeBytes = bytes.Length,
            ImportedAtUtc = now,
            CameraId = cameraId
        };
        var raw = new RawMessage
        {
            Origin = MessageOrigin.Import,
            CameraId = cameraId,
            ImportedFile = file,
            ReceivedAtUtc = now,
            CaptureTimeKnown = false,
            Format = OnvifXmlFormat,
            Payload = bytes,
            PayloadSize = bytes.Length,
            PayloadSha256 = sha,
            ParseStatus = ParseStatus.Pending
        };

        _db.RawMessages.Add(raw);
        await _db.SaveChangesAsync(cancellationToken);
        _db.ChangeTracker.Clear();

        await _processing.ProcessAsync(raw.Id, cancellationToken: cancellationToken);

        var status = await _db.RawMessages.AsNoTracking()
            .Where(x => x.Id == raw.Id)
            .Select(x => new { x.ParseStatus, x.ParseError })
            .SingleAsync(cancellationToken);

        var result = await BuildResultAsync(file.Id, raw.Id, alreadyImported: false, sha, status.ParseStatus, status.ParseError, cancellationToken);

        _logger.LogInformation("XML {FileName} importado: {Notifications} notificações, {Frames} frames, parsing {Status}",
            safeName, result.Notifications, result.SceneFrames, status.ParseStatus);

        return result;
    }

    /// <inheritdoc />
    public async Task<ConfigurationImportResult> ImportConfigurationAsync(string fileName, Stream content, int? cameraId = null, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(fileName);
        ArgumentNullException.ThrowIfNull(content);

        var bytes = await ReadAllAsync(content, cancellationToken);
        var json = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true).GetString(bytes).TrimStart('﻿');
        var sha = Hashing.Sha256Hex(bytes);

        string? apiVersion;
        try
        {
            using var document = JsonDocument.Parse(json);
            apiVersion = document.RootElement.ValueKind == JsonValueKind.Object
                && document.RootElement.TryGetProperty("apiVersion", out var v) && v.ValueKind == JsonValueKind.String
                    ? v.GetString()
                    : null;
        }
        catch (JsonException ex)
        {
            throw new ArgumentException($"O arquivo {Path.GetFileName(fileName)} não contém JSON válido.", nameof(content), ex);
        }

        var latest = await _db.ConfigurationSnapshots.AsNoTracking()
            .Where(x => x.CameraId == cameraId)
            .OrderByDescending(x => x.CapturedAtUtc).ThenByDescending(x => x.Id)
            .FirstOrDefaultAsync(cancellationToken);

        if (latest is not null && latest.Sha256 == sha)
        {
            _logger.LogInformation("Configuração idêntica à versão {SnapshotId}; nenhuma versão criada", latest.Id);
            return new ConfigurationImportResult(latest.Id, IsNewVersion: false, sha, latest.ApiVersion);
        }

        var snapshot = new ConfigurationSnapshot
        {
            CameraId = cameraId,
            ApiVersion = apiVersion,
            Source = $"import:{Path.GetFileName(fileName)}",
            CapturedAtUtc = DateTime.UtcNow,
            Sha256 = sha,
            RawJson = json
        };
        _db.ConfigurationSnapshots.Add(snapshot);
        await _db.SaveChangesAsync(cancellationToken);

        _logger.LogInformation("Configuração importada como versão {SnapshotId} (apiVersion {ApiVersion})", snapshot.Id, apiVersion);
        return new ConfigurationImportResult(snapshot.Id, IsNewVersion: true, sha, apiVersion);
    }

    private async Task<XmlImportResult> BuildResultAsync(int fileId, long rawId, bool alreadyImported, string sha,
        ParseStatus status, string? error, CancellationToken cancellationToken)
    {
        var counts = await _db.MetadataEvents.AsNoTracking()
            .Where(x => x.RawMessageId == rawId)
            .GroupBy(x => x.Kind)
            .Select(g => new { Kind = g.Key, Count = g.Count() })
            .ToListAsync(cancellationToken);

        return new XmlImportResult(fileId, rawId, alreadyImported, sha,
            counts.Where(c => c.Kind == MetadataEventKind.Notification).Sum(c => c.Count),
            counts.Where(c => c.Kind == MetadataEventKind.SceneFrame).Sum(c => c.Count),
            status == ParseStatus.Parsed, error);
    }

    private static async Task<byte[]> ReadAllAsync(Stream content, CancellationToken cancellationToken)
    {
        using var buffer = new MemoryStream();
        await content.CopyToAsync(buffer, cancellationToken);
        return buffer.ToArray();
    }
}
