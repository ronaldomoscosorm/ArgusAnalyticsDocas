using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;
using RMTecnologia.ArgusMetadataCollector.Api.Models;
using RMTecnologia.ArgusMetadataCollector.Api.Security;
using RMTecnologia.ArgusMetadataCollector.Core.Replication;
using Swashbuckle.AspNetCore.Annotations;

namespace RMTecnologia.ArgusMetadataCollector.Api.Controllers;

/// <summary>Réplica dos dados no Postgres do Supabase.</summary>
[ApiController]
[Route("api/replication")]
[ApiExplorerSettings(GroupName = "replication")]
[Authorize(Policy = ConditionalAuthorizationHandler.PolicyName)]
[Tags("Replication")]
public class ReplicationController : BaseApiController
{
    private readonly IReplicationService _replication;
    private readonly ILogger<ReplicationController> _logger;

    public ReplicationController(IReplicationService replication, ILogger<ReplicationController> logger)
    {
        _replication = replication ?? throw new ArgumentNullException(nameof(replication));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    [HttpGet]
    [SwaggerOperation(Summary = "Situação da réplica", Description = "A connection string nunca é devolvida; `target` mostra servidor, banco e usuário.",
        OperationId = "GetReplicationStatus")]
    [ProducesResponseType(typeof(ApiResponse<ReplicationStatusView>), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetAsync(CancellationToken cancellationToken) =>
        Ok(Success(await _replication.GetStatusAsync(cancellationToken), "Situação da réplica."));

    [HttpPut]
    [SwaggerOperation(Summary = "Atualiza a configuração da réplica",
        Description = "A connection string é gravada cifrada (DPAPI); vazia mantém a atual. Fora de localhost, a conexão exige TLS com certificado validado.",
        OperationId = "UpdateReplication")]
    [ProducesResponseType(typeof(ApiResponse<ReplicationStatusView>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> UpdateAsync([FromBody] UpdateReplicationRequest request, CancellationToken cancellationToken)
    {
        _logger.LogInformation("PUT /api/replication | ativo={Enabled} nova connection string={HasSecret} certificado={HasRoot} | TraceId={TraceId}",
            request.Enabled, !string.IsNullOrWhiteSpace(request.ConnectionString), request.RootCertificatePem is { Length: > 0 }, CurrentTraceId);
        var view = await _replication.UpdateAsync(request.Enabled, request.ConnectionString, request.RootCertificatePem, request.RemoveConnectionString,
            cancellationToken);
        return Ok(Success(view, view.Enabled ? "Réplica ativada." : "Configuração salva; réplica desativada."));
    }

    [HttpPost("test")]
    [SwaggerOperation(Summary = "Testa a conexão e cria a estrutura",
        Description = "Conecta com a configuração gravada e cria/confere as tabelas no esquema `argus`. 502 quando o banco recusa ou não responde.",
        OperationId = "TestReplication")]
    [ProducesResponseType(typeof(ApiResponse<ReplicationTestResult>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status409Conflict)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status502BadGateway)]
    public async Task<IActionResult> TestAsync(CancellationToken cancellationToken)
    {
        _logger.LogInformation("POST /api/replication/test | TraceId={TraceId}", CurrentTraceId);
        var result = await _replication.TestAsync(cancellationToken);
        return result.Success
            ? Ok(Success(result, result.Message))
            : StatusCode(StatusCodes.Status502BadGateway, Failure<object>(result.Message));
    }

    [HttpPost("run")]
    [SwaggerOperation(Summary = "Envia agora", Description = "Executa um ciclo de envio sem esperar o intervalo.", OperationId = "RunReplication")]
    [ProducesResponseType(typeof(ApiResponse<ReplicationStatusView>), StatusCodes.Status200OK)]
    public async Task<IActionResult> RunAsync(CancellationToken cancellationToken)
    {
        _logger.LogInformation("POST /api/replication/run | TraceId={TraceId}", CurrentTraceId);
        var result = await _replication.RunOnceAsync(cancellationToken);
        var status = await _replication.GetStatusAsync(cancellationToken);
        return Ok(Success(status, result is null
            ? status.LastError is null ? "Réplica desativada ou em andamento." : $"Envio falhou: {status.LastError}"
            : $"{result.Events} evento(s) enviados{(result.MoreEventsPending ? "; o restante segue em segundo plano" : "")}."));
    }
}
