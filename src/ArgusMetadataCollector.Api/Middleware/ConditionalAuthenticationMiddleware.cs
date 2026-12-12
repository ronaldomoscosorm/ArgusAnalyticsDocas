using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Options;
using RMTecnologia.ArgusMetadataCollector.Api.Configuration;
using RMTecnologia.ArgusMetadataCollector.Api.Security;

namespace RMTecnologia.ArgusMetadataCollector.Api.Middleware;

/// <summary>Marca a requisição para dispensar token quando <see cref="AuthenticationSettings.Enabled"/> é falso.</summary>
public class ConditionalAuthenticationMiddleware
{
    private readonly RequestDelegate _next;
    private readonly IOptionsMonitor<AuthenticationSettings> _settings;

    public ConditionalAuthenticationMiddleware(RequestDelegate next, IOptionsMonitor<AuthenticationSettings> settings)
    {
        _next = next ?? throw new ArgumentNullException(nameof(next));
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
    }

    public Task InvokeAsync(HttpContext context)
    {
        if (!_settings.CurrentValue.Enabled)
            context.Items[ConditionalAuthorizationHandler.AuthDisabledKey] = true;
        return _next(context);
    }
}
