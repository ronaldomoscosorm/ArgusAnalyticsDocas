using System.Reflection;
using System.Text;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.Tokens;
using Microsoft.OpenApi.Models;
using RMTecnologia.ArgusMetadataCollector.Api.Configuration;
using RMTecnologia.ArgusMetadataCollector.Api.Middleware;
using RMTecnologia.ArgusMetadataCollector.Api.Models;
using RMTecnologia.ArgusMetadataCollector.Api.Security;

namespace RMTecnologia.ArgusMetadataCollector.Api;

/// <summary>Registro e pipeline da API local.</summary>
public static class CollectorApiExtensions
{
    private static readonly (string Name, string Title)[] Groups =
    {
        ("diagnostics", "Diagnóstico"),
        ("cameras", "Câmeras"),
        ("sessions", "Sessões de coleta"),
        ("events", "Eventos"),
        ("analytics", "Analíticos"),
        ("imports", "Importação"),
        ("dock-mappings", "Mapeamento de docas"),
        ("dock-stays", "Permanência por doca"),
        ("notifications", "Alertas por e-mail"),
        ("replication", "Réplica no Supabase"),
        ("overlays", "Overlay nas câmeras"),
        ("signals", "Sinalizadores das docas"),
        ("plates", "Placas (License Plate Verifier)"),
        ("quality", "Qualidade da detecção"),
        ("shifts", "Turnos e turmas"),
        ("recording", "Sinal de gravação"),
        ("photos", "Fotos das permanências")
    };

    /// <summary>Controllers, Swagger, autenticação condicional e CORS. Requer <c>AddCollectorCore</c>.</summary>
    public static IServiceCollection AddCollectorApi(this IServiceCollection services, IConfiguration configuration)
    {
        services.Configure<AuthenticationSettings>(configuration.GetSection("Authentication"));
        var auth = configuration.GetSection("Authentication").Get<AuthenticationSettings>() ?? new AuthenticationSettings();

        services.AddHttpContextAccessor();
        services.AddControllers()
            .AddApplicationPart(typeof(CollectorApiExtensions).Assembly)
            .AddJsonOptions(o => o.JsonSerializerOptions.Converters.Add(new JsonStringEnumConverter()))
            .ConfigureApiBehaviorOptions(o => o.InvalidModelStateResponseFactory = context =>
            {
                var errors = context.ModelState
                    .Where(x => x.Value?.Errors.Count > 0)
                    .Select(x => $"{x.Key}: {string.Join("; ", x.Value!.Errors.Select(e => string.IsNullOrEmpty(e.ErrorMessage) ? "valor inválido" : e.ErrorMessage))}");
                return new BadRequestObjectResult(new ApiResponse<object>
                {
                    Success = false,
                    Message = "Requisição inválida. " + string.Join(" | ", errors),
                    TraceId = context.HttpContext.TraceIdentifier
                });
            });

        services.AddEndpointsApiExplorer();
        services.AddSwaggerGen(options =>
        {
            options.EnableAnnotations();
            foreach (var (name, title) in Groups)
                options.SwaggerDoc(name, new OpenApiInfo { Title = $"Argus Metadata Collector — {title}", Version = "v1" });
            options.DocInclusionPredicate((doc, api) => api.GroupName == doc);
            options.AddSecurityDefinition("Bearer", new OpenApiSecurityScheme
            {
                Type = SecuritySchemeType.Http,
                Scheme = "bearer",
                BearerFormat = "JWT",
                Description = "Necessário somente com Authentication:Enabled = true."
            });
            options.AddSecurityRequirement(new OpenApiSecurityRequirement
            {
                [new OpenApiSecurityScheme { Reference = new OpenApiReference { Type = ReferenceType.SecurityScheme, Id = "Bearer" } }] = Array.Empty<string>()
            });

            var xml = Path.Combine(AppContext.BaseDirectory, $"{Assembly.GetExecutingAssembly().GetName().Name}.xml");
            if (File.Exists(xml))
                options.IncludeXmlComments(xml);
        });

        services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme).AddJwtBearer(o =>
        {
            o.TokenValidationParameters = new TokenValidationParameters
            {
                ValidateIssuer = true,
                ValidIssuer = auth.JwtIssuer,
                ValidateAudience = true,
                ValidAudience = auth.JwtAudience,
                ValidateLifetime = true,
                ValidateIssuerSigningKey = true,
                IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(
                    string.IsNullOrEmpty(auth.JwtSecret) ? Guid.NewGuid().ToString("N") + Guid.NewGuid().ToString("N") : auth.JwtSecret))
            };
        });
        services.AddSingleton<IAuthorizationHandler, ConditionalAuthorizationHandler>();
        services.AddAuthorization(o => o.AddPolicy(ConditionalAuthorizationHandler.PolicyName,
            p => p.AddRequirements(new ConditionalAuthorizationRequirement())));

        services.AddCors(o => o.AddPolicy("AllowAll", p => p.AllowAnyOrigin().AllowAnyMethod().AllowAnyHeader()));
        return services;
    }

    /// <summary>Pipeline de middlewares da API. Serve também a interface web de <c>wwwroot</c>, quando presente.</summary>
    public static WebApplication UseCollectorApi(this WebApplication app)
    {
        var auth = app.Configuration.GetSection("Authentication").Get<AuthenticationSettings>() ?? new AuthenticationSettings();
        if (auth.Enabled && auth.JwtSecret.Length < 32)
            throw new InvalidOperationException("Authentication:Enabled exige Authentication:JwtSecret com pelo menos 32 caracteres.");

        app.UseMiddleware<RequestLoggingMiddleware>();
        app.UseMiddleware<ExceptionHandlingMiddleware>();
        app.UseSwagger();
        app.UseSwaggerUI(o =>
        {
            foreach (var (name, title) in Groups)
                o.SwaggerEndpoint($"/swagger/{name}/swagger.json", title);
        });
        app.UseCors("AllowAll");
        app.UseDefaultFiles();
        app.UseStaticFiles();
        app.UseMiddleware<ConditionalAuthenticationMiddleware>();
        app.UseAuthentication();
        app.UseAuthorization();
        app.MapControllers();

        // Rotas do React (ex.: /sessoes/3) devolvem index.html; caminhos /api desconhecidos continuam 404 no envelope padrão.
        if (File.Exists(Path.Combine(app.Environment.WebRootPath ?? string.Empty, "index.html")))
        {
            app.MapFallback("api/{**path}", context =>
            {
                context.Response.StatusCode = StatusCodes.Status404NotFound;
                return context.Response.WriteAsJsonAsync(new ApiResponse<object>
                {
                    Success = false,
                    Message = "Recurso não encontrado.",
                    TraceId = context.TraceIdentifier
                });
            });
            app.MapFallbackToFile("index.html");
        }
        return app;
    }
}
