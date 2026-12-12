using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;

namespace RMTecnologia.ArgusMetadataCollector.Api.Security;

/// <summary>Requisito da política condicional.</summary>
public sealed class ConditionalAuthorizationRequirement : IAuthorizationRequirement
{
}

/// <summary>
/// Autoriza sem token quando a autenticação está desabilitada; caso contrário exige usuário autenticado.
/// </summary>
public sealed class ConditionalAuthorizationHandler : AuthorizationHandler<ConditionalAuthorizationRequirement>
{
    public const string PolicyName = "ConditionalAuthorization";
    internal const string AuthDisabledKey = "__AuthDisabled__";

    private readonly IHttpContextAccessor _accessor;

    public ConditionalAuthorizationHandler(IHttpContextAccessor accessor)
    {
        _accessor = accessor ?? throw new ArgumentNullException(nameof(accessor));
    }

    protected override Task HandleRequirementAsync(AuthorizationHandlerContext context, ConditionalAuthorizationRequirement requirement)
    {
        var disabled = _accessor.HttpContext?.Items.TryGetValue(AuthDisabledKey, out var flag) == true && flag is true;
        if (disabled || context.User.Identity?.IsAuthenticated == true)
            context.Succeed(requirement);
        return Task.CompletedTask;
    }
}
