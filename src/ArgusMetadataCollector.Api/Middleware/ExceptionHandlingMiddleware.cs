using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using RMTecnologia.ArgusMetadataCollector.Api.Models;
using RMTecnologia.ArgusMetadataCollector.Core;

namespace RMTecnologia.ArgusMetadataCollector.Api.Middleware;

/// <summary>Converte exceções não tratadas em <see cref="ApiResponse{T}"/> com o status adequado.</summary>
/// <remarks>
/// Somente <see cref="BusinessRuleException"/> vira 409 com a mensagem original; outras <see cref="InvalidOperationException"/>
/// são falhas internas e recebem 500 com mensagem genérica. Detalhes técnicos só aparecem em Development.
/// </remarks>
public class ExceptionHandlingMiddleware
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private readonly RequestDelegate _next;
    private readonly ILogger<ExceptionHandlingMiddleware> _logger;
    private readonly IHostEnvironment _environment;

    public ExceptionHandlingMiddleware(RequestDelegate next, ILogger<ExceptionHandlingMiddleware> logger, IHostEnvironment environment)
    {
        _next = next ?? throw new ArgumentNullException(nameof(next));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _environment = environment ?? throw new ArgumentNullException(nameof(environment));
    }

    public async Task InvokeAsync(HttpContext context)
    {
        try
        {
            await _next(context);
        }
        catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested)
        {
            _logger.LogInformation("Requisição cancelada pelo cliente | TraceId={TraceId}", context.TraceIdentifier);
        }
        catch (Exception ex)
        {
            await HandleAsync(context, ex);
        }
    }

    private async Task HandleAsync(HttpContext context, Exception exception)
    {
        var (status, message) = Classify(exception);
        if (status == HttpStatusCode.InternalServerError)
            _logger.LogError(exception, "Exceção não tratada: {ExceptionType} | TraceId={TraceId}", exception.GetType().Name, context.TraceIdentifier);
        else
            _logger.LogWarning("Requisição recusada: {ExceptionType} {Message} | StatusCode={StatusCode} | TraceId={TraceId}",
                exception.GetType().Name, exception.Message, (int)status, context.TraceIdentifier);

        if (context.Response.HasStarted)
            return;

        context.Response.Clear();
        context.Response.ContentType = "application/json";
        context.Response.StatusCode = (int)status;

        var response = new ApiResponse<object>
        {
            Success = false,
            Message = message,
            Data = _environment.IsDevelopment() && status == HttpStatusCode.InternalServerError
                ? new { exceptionType = exception.GetType().Name, detail = exception.Message }
                : null,
            TraceId = context.TraceIdentifier
        };
        await context.Response.WriteAsync(JsonSerializer.Serialize(response, Json));
    }

    private static (HttpStatusCode, string) Classify(Exception exception) => exception switch
    {
        KeyNotFoundException => (HttpStatusCode.NotFound, exception.Message),
        ArgumentException or FormatException => (HttpStatusCode.BadRequest, exception.Message),
        BusinessRuleException => (HttpStatusCode.Conflict, exception.Message),
        UnauthorizedAccessException => (HttpStatusCode.Unauthorized, "Acesso não autorizado."),
        TimeoutException => (HttpStatusCode.GatewayTimeout, "Tempo limite excedido ao processar a requisição."),
        _ => (HttpStatusCode.InternalServerError, "Ocorreu um erro inesperado ao processar a requisição.")
    };
}
