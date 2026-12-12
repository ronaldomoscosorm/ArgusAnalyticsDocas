using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;
using RMTecnologia.ArgusMetadataCollector.Api.Models;
using RMTecnologia.ArgusMetadataCollector.Api.Security;
using Microsoft.AspNetCore.Http.Features;
using RMTecnologia.ArgusMetadataCollector.Core.Docks;
using RMTecnologia.ArgusMetadataCollector.Core.Export;
using RMTecnologia.ArgusMetadataCollector.Core.Helpers;
using RMTecnologia.ArgusMetadataCollector.Core.Models;
using RMTecnologia.ArgusMetadataCollector.Core.Query;
using Swashbuckle.AspNetCore.Annotations;

namespace RMTecnologia.ArgusMetadataCollector.Api.Controllers;

/// <summary>Consulta de eventos normalizados e das mensagens originais.</summary>
[ApiController]
[Route("api/events")]
[ApiExplorerSettings(GroupName = "events")]
[Authorize(Policy = ConditionalAuthorizationHandler.PolicyName)]
[Tags("Events")]
public class EventsController : BaseApiController
{
    private readonly IEventQueryService _query;
    private readonly IExportService _export;
    private readonly IDockMappingService _docks;
    private readonly ILogger<EventsController> _logger;

    public EventsController(IEventQueryService query, IExportService export, IDockMappingService docks, ILogger<EventsController> logger)
    {
        _query = query ?? throw new ArgumentNullException(nameof(query));
        _export = export ?? throw new ArgumentNullException(nameof(export));
        _docks = docks ?? throw new ArgumentNullException(nameof(docks));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    [HttpGet]
    [SwaggerOperation(Summary = "Consulta eventos",
        Description = @"Filtros opcionais e combináveis. Mais recentes primeiro.

- `from`/`to`: `dd/MM/yyyy`, `dd/MM/yyyy HH:mm[:ss]` (horário de Brasília) ou ISO 8601 com offset. Intervalo [from, to).
- `timeBasis`: `Received` (recebimento no coletor, padrão) ou `Camera` (UtcTime informado pela câmera; eventos sem UtcTime ficam fora).
- `scenario`: chave exata do cenário (`1`..`n` ou `ANY`). Cenário não é doca.
- `topic`: trecho do tópico normalizado, ex. `ObjectAnalytics/Device1Scenario2`.",
        OperationId = "QueryEvents")]
    [ProducesResponseType(typeof(ApiResponse<PageDto<EventDto>>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> QueryAsync(
        [FromQuery] EventFilterRequest filter,
        [FromQuery, SwaggerParameter("Página, a partir de 1.")] int page = 1,
        [FromQuery, SwaggerParameter("Itens por página, 1 a 1000.")] int pageSize = 100,
        CancellationToken cancellationToken = default)
    {
        if (!TryBuildQuery(filter, out var query, out var error))
            return BadRequest(Failure<object>(error));
        if (page < 1 || pageSize is < 1 or > EventQueryService.MaxPageSize)
            return BadRequest(Failure<object>($"'page' deve ser ≥ 1 e 'pageSize' entre 1 e {EventQueryService.MaxPageSize}."));

        _logger.LogInformation("GET /api/events | {@Filter} página={Page}/{PageSize} | TraceId={TraceId}", filter, page, pageSize, CurrentTraceId);

        var result = await _query.QueryAsync(query with { Page = page, PageSize = pageSize }, cancellationToken);

        var docks = await _docks.CreateResolverAsync(result.Items.Where(e => e.CameraId is not null).Select(e => e.CameraId!.Value), cancellationToken);
        var data = new PageDto<EventDto>(result.Items.Select(e => EventDto.From(e, docks.Resolve(e))).ToList(), result.Total, result.Page, result.PageSize);
        return Ok(Success(data, $"{result.Total} evento(s) encontrado(s).", data.Items.Count));
    }

    [HttpGet("raw/{rawMessageId:long}")]
    [Produces("application/xml", "application/json")]
    [SwaggerOperation(Summary = "Mensagem original",
        Description = "Payload exatamente como recebido da câmera (documento XML remontado) ou o arquivo importado inteiro.",
        OperationId = "GetRawMessage")]
    [ProducesResponseType(typeof(FileContentResult), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetRawAsync([SwaggerParameter("Id da mensagem original.", Required = true)] long rawMessageId, CancellationToken cancellationToken)
    {
        var raw = await _query.GetRawMessageAsync(rawMessageId, cancellationToken);
        if (raw is null)
            return NotFound(Failure<object>($"Mensagem {rawMessageId} não encontrada."));

        Response.Headers["X-Payload-Sha256"] = raw.PayloadSha256;
        Response.Headers["X-Parse-Status"] = raw.ParseStatus.ToString();
        var fileName = raw.ImportedFile?.FileName ?? $"message-{raw.Id}.xml";
        return File(raw.Payload, "application/xml", fileName);
    }

    [HttpGet("export/summary")]
    [SwaggerOperation(Summary = "Resumo da exportação",
        Description = "Quantos eventos (JSONL/CSV) e mensagens originais (ZIP) seriam exportados com os filtros, no momento da consulta. Mesmos filtros de `GET /api/events`.",
        OperationId = "ExportSummary")]
    [ProducesResponseType(typeof(ApiResponse<ExportSummaryDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> ExportSummaryAsync([FromQuery] EventFilterRequest filter, CancellationToken cancellationToken)
    {
        if (!TryBuildQuery(filter, out var query, out var error))
            return BadRequest(Failure<object>(error));

        var events = await _export.PlanEventsAsync(query, cancellationToken);
        var raw = await _export.PlanRawAsync(query, cancellationToken);
        var data = new ExportSummaryDto(events.Records, raw.Messages, raw.PayloadBytes, raw.SelectedByEvents);
        return Ok(Success(data, $"{data.Events} evento(s) e {data.RawMessages} mensagem(ns) original(is)."));
    }

    [HttpGet("export/{format}")]
    [Produces("application/x-ndjson", "text/csv", "application/zip", "application/json")]
    [SwaggerOperation(Summary = "Exporta eventos ou mensagens originais",
        Description = @"Download em fluxo, sem limite de linhas. Mesmos filtros de `GET /api/events`; ordem por Id crescente.

- `jsonl`: um evento por linha com valores originais e itens Source/Key/Data na ordem recebida.
- Em todos os formatos de evento, `dockCode` vem do vínculo cadastrado vigente no horário do evento; nulo sem vínculo.
- `csv`: UTF-8 com BOM, separador `;`. Valores iniciados por `= + - @` recebem apóstrofo para não virarem fórmula; itens em JSON.
- `raw-zip`: um arquivo por mensagem original, bytes idênticos aos recebidos, mais `manifest.json` com SHA-256.

O cabeçalho `X-Export-Records` informa a quantidade fixada no início; registros que chegam durante a exportação ficam de fora.
Exportações não são afetadas pela retenção.",
        OperationId = "ExportEvents")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> ExportAsync(
        [SwaggerParameter("jsonl, csv ou raw-zip.", Required = true)] string format,
        [FromQuery] EventFilterRequest filter,
        CancellationToken cancellationToken)
    {
        format = format.ToLowerInvariant();
        if (format is not ("jsonl" or "csv" or "raw-zip"))
            return BadRequest(Failure<object>("Formato inválido. Use jsonl, csv ou raw-zip."));
        if (!TryBuildQuery(filter, out var query, out var error))
            return BadRequest(Failure<object>(error));

        var stamp = TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, BrazilTime.SaoPaulo).ToString("yyyyMMdd-HHmmss", System.Globalization.CultureInfo.InvariantCulture);
        _logger.LogInformation("Exportação {Format} | {@Filter} | TraceId={TraceId}", format, filter, CurrentTraceId);

        if (format == "raw-zip")
        {
            var plan = await _export.PlanRawAsync(query, cancellationToken);
            PrepareDownload("application/zip", $"mensagens-originais-{stamp}.zip", plan.Messages);
            // ZipArchive grava de forma síncrona; liberado só nesta resposta para manter o download em fluxo.
            HttpContext.Features.Get<IHttpBodyControlFeature>()!.AllowSynchronousIO = true;
            await _export.WriteRawZipAsync(plan, Response.Body, cancellationToken);
        }
        else
        {
            var plan = await _export.PlanEventsAsync(query, cancellationToken);
            if (format == "jsonl")
            {
                PrepareDownload("application/x-ndjson; charset=utf-8", $"eventos-{stamp}.jsonl", plan.Records);
                await _export.WriteJsonlAsync(plan, Response.Body, cancellationToken);
            }
            else
            {
                PrepareDownload("text/csv; charset=utf-8", $"eventos-{stamp}.csv", plan.Records);
                await _export.WriteCsvAsync(plan, Response.Body, cancellationToken);
            }
        }

        return new EmptyResult();
    }

    private void PrepareDownload(string contentType, string fileName, long records)
    {
        Response.StatusCode = StatusCodes.Status200OK;
        Response.ContentType = contentType;
        Response.Headers.ContentDisposition = $"attachment; filename=\"{fileName}\"";
        Response.Headers["X-Export-Records"] = records.ToString(System.Globalization.CultureInfo.InvariantCulture);
        Response.Headers.CacheControl = "no-store";
    }

    private static bool TryBuildQuery(EventFilterRequest filter, out EventQuery query, out string error)
    {
        query = new EventQuery();
        error = string.Empty;
        DateTime? fromUtc = null, toUtc = null;
        if (!string.IsNullOrWhiteSpace(filter.From))
        {
            if (!BrazilTime.TryParseToUtc(filter.From, out var f))
            {
                error = $"'from' inválido: {filter.From}. Use dd/MM/yyyy HH:mm ou ISO 8601.";
                return false;
            }
            fromUtc = f;
        }
        if (!string.IsNullOrWhiteSpace(filter.To))
        {
            if (!BrazilTime.TryParseToUtc(filter.To, out var t))
            {
                error = $"'to' inválido: {filter.To}. Use dd/MM/yyyy HH:mm ou ISO 8601.";
                return false;
            }
            toUtc = t;
        }
        if (fromUtc is not null && toUtc is not null && toUtc <= fromUtc)
        {
            error = "'to' deve ser posterior a 'from'.";
            return false;
        }

        query = new EventQuery
        {
            SessionId = filter.SessionId,
            CameraId = filter.CameraId,
            ScenarioKey = filter.Scenario?.Trim(),
            Topic = filter.Topic?.Trim(),
            Operation = filter.Operation,
            FromUtc = fromUtc,
            ToUtc = toUtc,
            TimeBasis = filter.TimeBasis
        };
        return true;
    }
}
