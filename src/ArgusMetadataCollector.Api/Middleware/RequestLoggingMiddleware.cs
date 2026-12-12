using System.Diagnostics;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace RMTecnologia.ArgusMetadataCollector.Api.Middleware;

/// <summary>Registra início, fim, duração e status de cada requisição, com TraceId.</summary>
/// <remarks>
/// Corpo da requisição nunca é logado: pode conter a senha da câmera.
/// Respostas 2xx/3xx ficam em Debug porque a interface consulta o estado das sessões a cada poucos segundos.
/// </remarks>
public class RequestLoggingMiddleware
{
    private readonly RequestDelegate _next;
    private readonly ILogger<RequestLoggingMiddleware> _logger;

    public RequestLoggingMiddleware(RequestDelegate next, ILogger<RequestLoggingMiddleware> logger)
    {
        _next = next ?? throw new ArgumentNullException(nameof(next));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    public async Task InvokeAsync(HttpContext context)
    {
        var stopwatch = Stopwatch.StartNew();
        _logger.LogDebug("→ {Method} {Path}{Query} | TraceId={TraceId} | ClientIP={ClientIP}",
            context.Request.Method, context.Request.Path, context.Request.QueryString, context.TraceIdentifier,
            context.Connection.RemoteIpAddress?.ToString() ?? "desconhecido");

        try
        {
            await _next(context);
        }
        finally
        {
            stopwatch.Stop();
            var level = context.Response.StatusCode >= 500 ? LogLevel.Error
                : context.Response.StatusCode >= 400 ? LogLevel.Warning
                : LogLevel.Debug;
            _logger.Log(level, "← {Method} {Path} | StatusCode={StatusCode} | Duração={ElapsedMs}ms | TraceId={TraceId}",
                context.Request.Method, context.Request.Path, context.Response.StatusCode, stopwatch.ElapsedMilliseconds, context.TraceIdentifier);
        }
    }
}
