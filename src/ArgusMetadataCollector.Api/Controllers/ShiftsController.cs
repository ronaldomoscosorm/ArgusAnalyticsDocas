using System.Globalization;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;
using RMTecnologia.ArgusMetadataCollector.Api.Models;
using RMTecnologia.ArgusMetadataCollector.Api.Security;
using RMTecnologia.ArgusMetadataCollector.Core.Shifts;
using Swashbuckle.AspNetCore.Annotations;

namespace RMTecnologia.ArgusMetadataCollector.Api.Controllers;

/// <summary>Turnos e turmas. A configuração fica no Supabase; este coletor só a lê e grava.</summary>
[ApiController]
[Route("api/shifts")]
[ApiExplorerSettings(GroupName = "shifts")]
[Authorize(Policy = ConditionalAuthorizationHandler.PolicyName)]
[Tags("Shifts")]
public class ShiftsController : BaseApiController
{
    private readonly IShiftConfigService _shifts;
    private readonly ILogger<ShiftsController> _logger;

    public ShiftsController(IShiftConfigService shifts, ILogger<ShiftsController> logger)
    {
        _shifts = shifts ?? throw new ArgumentNullException(nameof(shifts));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    [HttpGet]
    [SwaggerOperation(Summary = "Configuração de turnos e turmas",
        Description = @"Lê do Supabase as versões da configuração, os ajustes por dia, o histórico de alterações e a escala (`preview`) de `days` dias
a partir de `from` (yyyy-MM-dd; padrão hoje em Brasília, 14 dias, até 62). `available: false` com `reason` quando o Supabase não está
configurado, não tem as tabelas de turnos ou não respondeu; a coleta não depende disso.",
        OperationId = "GetShifts")]
    [ProducesResponseType(typeof(ApiResponse<ShiftConfigView>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> GetAsync([FromQuery] string? from, [FromQuery] int days, CancellationToken cancellationToken)
    {
        DateOnly? start = null;
        if (!string.IsNullOrWhiteSpace(from))
        {
            if (!TryParseDate(from, out var parsed))
                return BadRequest(Failure<object>($"'from' inválido: {from}. Use yyyy-MM-dd."));
            start = parsed;
        }
        var view = await _shifts.GetAsync(start, days, cancellationToken);
        return Ok(Success(view, view.Available ? "Configuração de turnos lida do Supabase." : view.Reason ?? "Configuração indisponível."));
    }

    [HttpPut("versions/{validFrom}")]
    [SwaggerOperation(Summary = "Grava a configuração que vale a partir de uma data",
        Description = @"Cria ou substitui a versão com início de validade em `validFrom` (yyyy-MM-dd). Permanências anteriores a essa data
continuam classificadas pela versão que valia. Cada turno: `code`, `name`, `start` (HH:mm, Brasília), `teams` e `mode`:
`alternate` (revezamento a cada `daysPerTeam` dias; em `referenceDate` trabalhou a primeira turma da lista), `together` (todas as turmas
todos os dias) ou `manual` (turma informada dia a dia). O turno vai até o início do próximo.",
        OperationId = "SaveShiftVersion")]
    [ProducesResponseType(typeof(ApiResponse<ShiftConfigVersion>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status409Conflict)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status502BadGateway)]
    public Task<IActionResult> SaveVersionAsync(string validFrom, [FromBody] SaveShiftVersionRequest request, CancellationToken cancellationToken) =>
        RunAsync(validFrom, async date =>
        {
            _logger.LogInformation("PUT /api/shifts/versions/{ValidFrom} | turnos={Shifts} | TraceId={TraceId}", date, request.Shifts?.Count ?? 0, CurrentTraceId);
            var shifts = (request.Shifts ?? new List<ShiftDefinitionRequest>()).Select(s => new ShiftDefinition(s.Code ?? "", s.Name ?? "", s.Start ?? "",
                s.Teams ?? new List<string>(), s.Mode, TryParseDate(s.ReferenceDate, out var reference) ? reference : null, s.DaysPerTeam)).ToList();
            if (request.Shifts?.FirstOrDefault(s => !string.IsNullOrWhiteSpace(s.ReferenceDate) && !TryParseDate(s.ReferenceDate, out _)) is { } bad)
                return BadRequest(Failure<object>($"Data de referência inválida no turno {bad.Code}: use yyyy-MM-dd."));
            var saved = await _shifts.SaveVersionAsync(date, new ShiftConfig(shifts), cancellationToken);
            return Ok(Success(saved, $"Configuração gravada, válida a partir de {date:dd/MM/yyyy}."));
        });

    [HttpDelete("versions/{validFrom}")]
    [SwaggerOperation(Summary = "Exclui a configuração de uma data",
        Description = "A partir dessa data volta a valer a versão anterior; sem versão anterior, o período fica sem turno.", OperationId = "DeleteShiftVersion")]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status404NotFound)]
    public Task<IActionResult> DeleteVersionAsync(string validFrom, CancellationToken cancellationToken) =>
        RunAsync(validFrom, async date =>
        {
            _logger.LogInformation("DELETE /api/shifts/versions/{ValidFrom} | TraceId={TraceId}", date, CurrentTraceId);
            return await _shifts.DeleteVersionAsync(date, cancellationToken)
                ? Ok(Success<object>(new { validFrom = date }, "Configuração excluída."))
                : NotFound(Failure<object>($"Não há configuração com início em {date:dd/MM/yyyy}."));
        });

    [HttpPut("overrides/{shiftDate}/{shiftCode}")]
    [SwaggerOperation(Summary = "Ajusta a turma de um dia",
        Description = "Informa a turma que de fato trabalhou em um turno de uma data (troca ou folga). Vale sobre o revezamento.",
        OperationId = "SaveShiftOverride")]
    [ProducesResponseType(typeof(ApiResponse<ShiftOverride>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status400BadRequest)]
    public Task<IActionResult> SaveOverrideAsync(string shiftDate, string shiftCode, [FromBody] SaveShiftOverrideRequest request,
        CancellationToken cancellationToken) =>
        RunAsync(shiftDate, async date =>
        {
            _logger.LogInformation("PUT /api/shifts/overrides/{Date}/{Shift} | TraceId={TraceId}", date, shiftCode, CurrentTraceId);
            var saved = await _shifts.SaveOverrideAsync(date, shiftCode, request.Teams ?? new List<string>(), request.Note, cancellationToken);
            return Ok(Success(saved, $"Ajuste gravado para {date:dd/MM/yyyy}."));
        });

    [HttpDelete("overrides/{shiftDate}/{shiftCode}")]
    [SwaggerOperation(Summary = "Remove o ajuste de um dia", Description = "O turno volta a seguir a escala configurada.", OperationId = "DeleteShiftOverride")]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status404NotFound)]
    public Task<IActionResult> DeleteOverrideAsync(string shiftDate, string shiftCode, CancellationToken cancellationToken) =>
        RunAsync(shiftDate, async date =>
        {
            _logger.LogInformation("DELETE /api/shifts/overrides/{Date}/{Shift} | TraceId={TraceId}", date, shiftCode, CurrentTraceId);
            return await _shifts.DeleteOverrideAsync(date, shiftCode, cancellationToken)
                ? Ok(Success<object>(new { shiftDate = date, shiftCode }, "Ajuste removido."))
                : NotFound(Failure<object>("Não há ajuste nesse dia e turno."));
        });

    /// <summary>Confere a data da rota e devolve 502 quando o Supabase não responde.</summary>
    private async Task<IActionResult> RunAsync(string date, Func<DateOnly, Task<IActionResult>> action)
    {
        if (!TryParseDate(date, out var parsed))
            return BadRequest(Failure<object>($"Data inválida: {date}. Use yyyy-MM-dd."));
        try
        {
            return await action(parsed);
        }
        catch (ShiftStoreUnavailableException ex)
        {
            return StatusCode(StatusCodes.Status502BadGateway, Failure<object>(ex.Message));
        }
    }

    private static bool TryParseDate(string? value, out DateOnly date) =>
        DateOnly.TryParseExact((value ?? "").Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out date);
}
