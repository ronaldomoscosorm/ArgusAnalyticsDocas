using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;
using RMTecnologia.ArgusMetadataCollector.Api.Models;
using RMTecnologia.ArgusMetadataCollector.Api.Security;
using RMTecnologia.ArgusMetadataCollector.Core.Services;
using Swashbuckle.AspNetCore.Annotations;

namespace RMTecnologia.ArgusMetadataCollector.Api.Controllers;

/// <summary>Importação de XMLs do AXIS Metadata Monitor e do JSON de configuração do Object Analytics.</summary>
[ApiController]
[Route("api/imports")]
[ApiExplorerSettings(GroupName = "imports")]
[Authorize(Policy = ConditionalAuthorizationHandler.PolicyName)]
[Tags("Imports")]
public class ImportsController : BaseApiController
{
    private const long MaxUploadBytes = 512L * 1024 * 1024;

    private readonly IMetadataImportService _imports;
    private readonly ILogger<ImportsController> _logger;

    public ImportsController(IMetadataImportService imports, ILogger<ImportsController> logger)
    {
        _imports = imports ?? throw new ArgumentNullException(nameof(imports));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    [HttpPost("xml")]
    [Consumes("multipart/form-data")]
    [RequestSizeLimit(MaxUploadBytes)]
    [RequestFormLimits(MultipartBodyLengthLimit = MaxUploadBytes)]
    [SwaggerOperation(Summary = "Importa um XML do Metadata Monitor",
        Description = "O arquivo é preservado íntegro. O horário de captura original fica marcado como desconhecido. Reenviar o mesmo arquivo (mesmo SHA-256) não duplica registros.",
        OperationId = "ImportXml")]
    [ProducesResponseType(typeof(ApiResponse<XmlImportDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> ImportXmlAsync(
        [SwaggerParameter("Arquivo XML.", Required = true)] IFormFile? file,
        [FromForm, SwaggerParameter("Câmera de origem, se conhecida.")] int? cameraId,
        CancellationToken cancellationToken)
    {
        if (file is null || file.Length == 0)
            return BadRequest(Failure<object>("Envie o arquivo no campo 'file'."));

        _logger.LogInformation("POST /api/imports/xml | arquivo={FileName} tamanho={Size} câmera={CameraId} | TraceId={TraceId}",
            file.FileName, file.Length, cameraId, CurrentTraceId);

        await using var stream = file.OpenReadStream();
        var result = XmlImportDto.From(await _imports.ImportXmlAsync(Path.GetFileName(file.FileName), stream, cameraId, cancellationToken));
        var message = result.AlreadyImported
            ? "Arquivo já importado anteriormente; nada foi duplicado."
            : result.ParseSucceeded
                ? $"{result.Notifications} notificação(ões) e {result.SceneFrames} frame(s) importados."
                : "Arquivo preservado, mas não foi possível interpretá-lo.";
        return Ok(Success(result, message));
    }

    [HttpPost("configuration")]
    [Consumes("multipart/form-data")]
    [RequestSizeLimit(MaxUploadBytes)]
    [RequestFormLimits(MultipartBodyLengthLimit = MaxUploadBytes)]
    [SwaggerOperation(Summary = "Importa o JSON de configuração do Object Analytics",
        Description = "Gera uma nova versão datada; versões anteriores nunca são sobrescritas. Conteúdo idêntico à última versão da câmera não cria versão nova.",
        OperationId = "ImportConfiguration")]
    [ProducesResponseType(typeof(ApiResponse<ConfigurationImportDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> ImportConfigurationAsync(
        [SwaggerParameter("Arquivo JSON.", Required = true)] IFormFile? file,
        [FromForm, SwaggerParameter("Câmera de origem, se conhecida.")] int? cameraId,
        CancellationToken cancellationToken)
    {
        if (file is null || file.Length == 0)
            return BadRequest(Failure<object>("Envie o arquivo no campo 'file'."));

        _logger.LogInformation("POST /api/imports/configuration | arquivo={FileName} tamanho={Size} câmera={CameraId} | TraceId={TraceId}",
            file.FileName, file.Length, cameraId, CurrentTraceId);

        await using var stream = file.OpenReadStream();
        var result = ConfigurationImportDto.From(await _imports.ImportConfigurationAsync(Path.GetFileName(file.FileName), stream, cameraId, cancellationToken));
        return Ok(Success(result, result.IsNewVersion ? "Nova versão da configuração gravada." : "Configuração idêntica à última versão; nenhuma versão criada."));
    }
}
