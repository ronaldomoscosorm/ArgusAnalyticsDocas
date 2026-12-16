using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;
using RMTecnologia.ArgusMetadataCollector.Api.Models;
using RMTecnologia.ArgusMetadataCollector.Api.Security;
using RMTecnologia.ArgusMetadataCollector.Core.Security;
using RMTecnologia.ArgusMetadataCollector.Core.Services;
using Swashbuckle.AspNetCore.Annotations;

namespace RMTecnologia.ArgusMetadataCollector.Api.Controllers;

/// <summary>Cadastro, credenciais e teste de conexão das câmeras.</summary>
[ApiController]
[Route("api/cameras")]
[ApiExplorerSettings(GroupName = "cameras")]
[Authorize(Policy = ConditionalAuthorizationHandler.PolicyName)]
[Tags("Cameras")]
public class CamerasController : BaseApiController
{
    private readonly ICameraService _cameras;
    private readonly ICredentialStore _credentials;
    private readonly ILogger<CamerasController> _logger;

    public CamerasController(ICameraService cameras, ICredentialStore credentials, ILogger<CamerasController> logger)
    {
        _cameras = cameras ?? throw new ArgumentNullException(nameof(cameras));
        _credentials = credentials ?? throw new ArgumentNullException(nameof(credentials));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    [HttpGet]
    [SwaggerOperation(Summary = "Lista as câmeras", OperationId = "ListCameras")]
    [ProducesResponseType(typeof(ApiResponse<IReadOnlyList<CameraDto>>), StatusCodes.Status200OK)]
    public async Task<IActionResult> ListAsync(CancellationToken cancellationToken)
    {
        var cameras = await _cameras.ListAsync(cancellationToken);
        var users = await _credentials.ListUserNamesAsync(cancellationToken);
        var data = cameras.Select(c => CameraDto.From(c, users.GetValueOrDefault(c.Id))).ToList();
        return Ok(Success<IReadOnlyList<CameraDto>>(data, $"{data.Count} câmera(s).", data.Count));
    }

    [HttpGet("{id:int}")]
    [SwaggerOperation(Summary = "Detalha uma câmera", OperationId = "GetCamera")]
    [ProducesResponseType(typeof(ApiResponse<CameraDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetAsync([SwaggerParameter("Id da câmera.", Required = true)] int id, CancellationToken cancellationToken)
    {
        var camera = await _cameras.GetAsync(id, cancellationToken);
        if (camera is null)
            return NotFound(Failure<object>($"Câmera {id} não encontrada."));
        var users = await _credentials.ListUserNamesAsync(cancellationToken);
        return Ok(Success(CameraDto.From(camera, users.GetValueOrDefault(id))));
    }

    [HttpPost]
    [SwaggerOperation(Summary = "Cadastra uma câmera",
        Description = "Portas padrão: RTSP 554, HTTPS 443. A credencial é cadastrada separadamente em `PUT /api/cameras/{id}/credential`.",
        OperationId = "CreateCamera")]
    [ProducesResponseType(typeof(ApiResponse<CameraDto>), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> CreateAsync([FromBody] CreateCameraRequest request, CancellationToken cancellationToken)
    {
        _logger.LogInformation("POST /api/cameras | nome={Name} host={Host} | TraceId={TraceId}", request.Name, request.Host, CurrentTraceId);
        var camera = await _cameras.CreateAsync(request.Name, request.Host, request.RtspPort, request.HttpsPort, request.Kind, cancellationToken);
        return StatusCode(StatusCodes.Status201Created, Success(CameraDto.From(camera, null),
            camera.Kind == Core.Models.DeviceKind.Signal ? "Sinalizador cadastrado." : "Câmera cadastrada."));
    }

    [HttpPut("{id:int}/kind")]
    [SwaggerOperation(Summary = "Muda o tipo do aparelho (câmera ou sinalizador)",
        Description = "Mantém credencial, certificado e configurações. Sinalizador não tem coleta, cenários nem overlay; para virar sinalizador, o aparelho não pode ter coleta em andamento, vínculo de doca vigente nem overlay. Para voltar a câmera, não pode estar em uso na tela Sinalizadores (409).",
        OperationId = "SetCameraKind")]
    [ProducesResponseType(typeof(ApiResponse<CameraDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> SetKindAsync([SwaggerParameter("Id da câmera.", Required = true)] int id,
        [FromBody] SetCameraKindRequest request, CancellationToken cancellationToken)
    {
        _logger.LogInformation("PUT /api/cameras/{CameraId}/kind | tipo={Kind} | TraceId={TraceId}", id, request.Kind, CurrentTraceId);
        var camera = await _cameras.SetKindAsync(id, request.Kind, cancellationToken);
        var users = await _credentials.ListUserNamesAsync(cancellationToken);
        return Ok(Success(CameraDto.From(camera, users.GetValueOrDefault(id)),
            camera.Kind == Core.Models.DeviceKind.Signal ? "Aparelho marcado como sinalizador." : "Aparelho marcado como câmera."));
    }

    [HttpPut("{id:int}/credential")]
    [SwaggerOperation(Summary = "Cadastra ou troca a credencial",
        Description = "A senha é cifrada (DPAPI da máquina) antes de gravar. Nunca é devolvida pela API nem registrada em log.",
        OperationId = "SetCameraCredential")]
    [ProducesResponseType(typeof(ApiResponse<CameraDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> SetCredentialAsync([SwaggerParameter("Id da câmera.", Required = true)] int id,
        [FromBody] SetCredentialRequest request, CancellationToken cancellationToken)
    {
        _logger.LogInformation("PUT /api/cameras/{CameraId}/credential | usuário={UserName} | TraceId={TraceId}", id, request.UserName, CurrentTraceId);
        await _credentials.SetAsync(id, request.UserName, request.Password, cancellationToken);
        var camera = await _cameras.GetAsync(id, cancellationToken);
        return Ok(Success(CameraDto.From(camera!, request.UserName), "Credencial gravada."));
    }

    [HttpPost("{id:int}/test")]
    [SwaggerOperation(Summary = "Testa a conexão RTSP e HTTPS",
        Description = @"Dois testes reais, com etapas separadas:

- **RTSP** (transporte da coleta): rede, autenticação e track de metadados.
- **HTTPS/VAPIX**: rede, certificado, autenticação e suporte à API (`basicdeviceinfo.cgi`, `apidiscovery.cgi`).
  `certificate = Ignored` quando a validação está desativada para esta câmera; o certificado apresentado e os motivos de rejeição vêm em `presentedCertificate`.

Nenhuma etapa é marcada OK sem resposta real da câmera.",
        OperationId = "TestCamera")]
    [ProducesResponseType(typeof(ApiResponse<CameraTestDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> TestAsync([SwaggerParameter("Id da câmera.", Required = true)] int id, CancellationToken cancellationToken)
    {
        _logger.LogInformation("POST /api/cameras/{CameraId}/test | TraceId={TraceId}", id, CurrentTraceId);
        var rtsp = await _cameras.TestRtspAsync(id, cancellationToken);
        var https = await _cameras.TestHttpsAsync(id, cancellationToken);
        var result = CameraTestDto.From(rtsp, https);
        return Ok(Success(result, $"RTSP: {rtsp.Message} HTTPS: {https.Message}"));
    }

    [HttpPut("{id:int}/tls")]
    [SwaggerOperation(Summary = "Define as opções TLS da câmera",
        Description = @"Validação HTTPS é sempre ativa por padrão. Opções, somente para esta câmera:

- `trustedCertificatePem`: novo certificado (vazio mantém o atual; `removeTrustedCertificate` remove): certificado da própria câmera (aceito mesmo com nome/IP divergente, pois é fixado) ou da autoridade emissora (exige nome/IP correto). Só certificado público; PEM com chave privada é recusado.
- `ignoreCertificateValidation`: desativa a validação para diagnóstico. Fica visível na interface e registrado em log.",
        OperationId = "ConfigureCameraTls")]
    [ProducesResponseType(typeof(ApiResponse<CameraDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> ConfigureTlsAsync([SwaggerParameter("Id da câmera.", Required = true)] int id,
        [FromBody] ConfigureTlsRequest request, CancellationToken cancellationToken)
    {
        _logger.LogInformation("PUT /api/cameras/{CameraId}/tls | certificado={HasPem} ignorar={Ignore} | TraceId={TraceId}",
            id, !string.IsNullOrWhiteSpace(request.TrustedCertificatePem), request.IgnoreCertificateValidation, CurrentTraceId);
        var camera = await _cameras.ConfigureTlsAsync(id, request.TrustedCertificatePem, request.RemoveTrustedCertificate,
            request.IgnoreCertificateValidation, cancellationToken);
        var users = await _credentials.ListUserNamesAsync(cancellationToken);
        var message = request.IgnoreCertificateValidation
            ? "Opções TLS gravadas. Atenção: validação do certificado desativada para esta câmera."
            : "Opções TLS gravadas.";
        return Ok(Success(CameraDto.From(camera, users.GetValueOrDefault(id)), message));
    }
}
