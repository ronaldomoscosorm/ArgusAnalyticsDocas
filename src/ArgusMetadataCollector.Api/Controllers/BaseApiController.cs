using RMTecnologia.ArgusMetadataCollector.Api.Models;
using Microsoft.AspNetCore.Mvc;

namespace RMTecnologia.ArgusMetadataCollector.Api.Controllers;

/// <summary>Base de todos os controllers da API.</summary>
/// <remarks>
/// Sem <c>[Consumes("application/json")]</c> na base: com a interface web servida pelo mesmo host, a restrição faz o
/// roteamento preferir o fallback do React em GETs sem Content-Type. Corpos JSON continuam sendo o padrão.
/// </remarks>
[ApiController]
[Produces("application/json")]
public abstract class BaseApiController : ControllerBase
{
    /// <summary>Identificador de rastreamento da requisição atual.</summary>
    protected string CurrentTraceId => HttpContext?.TraceIdentifier ?? Guid.NewGuid().ToString();

    /// <summary>Resposta de sucesso com TraceId.</summary>
    protected ApiResponse<T> Success<T>(T data, string message = "", int? count = null)
    {
        var response = ApiResponse<T>.Ok(data, message, count);
        response.TraceId = CurrentTraceId;
        return response;
    }

    /// <summary>Resposta de falha com TraceId.</summary>
    protected ApiResponse<T> Failure<T>(string message, T? data = default)
    {
        var response = ApiResponse<T>.Fail(message, data);
        response.TraceId = CurrentTraceId;
        return response;
    }
}
