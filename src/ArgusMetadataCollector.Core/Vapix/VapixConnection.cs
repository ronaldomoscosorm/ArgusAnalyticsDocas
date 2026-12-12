using System.Net;
using System.Net.Security;
using RMTecnologia.ArgusMetadataCollector.Core.Configuration;
using RMTecnologia.ArgusMetadataCollector.Core.Models.Entities;

namespace RMTecnologia.ArgusMetadataCollector.Core.Vapix;

/// <summary>Cliente HTTPS para a VAPIX com a validação TLS da câmera e autenticação Digest ou Basic.</summary>
/// <remarks>
/// Basic é enviado quando o certificado apresentado na conexão foi validado (confiável pelo sistema ou pelo
/// certificado/autoridade cadastrado), mesmo que a câmera tenha "ignorar validação" marcado: a senha segue cifrada
/// até a câmera confirmada. Com certificado não validado, só com <c>Capture:AllowBasicAuthentication</c>.
/// O AXIS OS recente oferece apenas Basic no HTTPS.
/// </remarks>
internal static class VapixConnection
{
    public static Uri BaseUri(Camera camera) => new UriBuilder(Uri.UriSchemeHttps, camera.Host, camera.HttpsPort).Uri;

    public static HttpClient CreateClient(Camera camera, string? userName, string? password, CaptureSettings settings, CertificateValidator validator,
        TimeSpan connectionLifetime = default, TimeSpan? timeout = null)
    {
        var baseUri = BaseUri(camera);
        var handler = new SocketsHttpHandler
        {
            ConnectTimeout = TimeSpan.FromSeconds(settings.ConnectTimeoutSeconds),
            PooledConnectionLifetime = connectionLifetime,
            AllowAutoRedirect = false,
            UseCookies = false,
            SslOptions = new SslClientAuthenticationOptions { RemoteCertificateValidationCallback = validator.Validate }
        };
        if (!string.IsNullOrEmpty(userName))
        {
            handler.Credentials = new GuardedCredentials(new NetworkCredential(userName, password), validator, settings.AllowBasicAuthentication);
        }
        return new HttpClient(handler) { BaseAddress = baseUri, Timeout = timeout ?? TimeSpan.FromSeconds(settings.ResponseTimeoutSeconds) };
    }

    /// <summary>Explica um 401 sem expor a credencial: esquemas oferecidos e causas prováveis.</summary>
    public static string AuthFailureMessage(HttpResponseMessage response, string operation, CertificateValidator validator, CaptureSettings settings)
    {
        var challenges = response.Headers.WwwAuthenticate
            .Select(h => h.Scheme + (TryAlgorithm(h.Parameter) is { } alg ? $" ({alg})" : string.Empty))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        var offered = challenges.Count == 0 ? "nenhum" : string.Join(", ", challenges);
        var schemes = response.Headers.WwwAuthenticate.Select(h => h.Scheme).ToList();
        var usable = schemes.Any(s => s.Equals("Digest", StringComparison.OrdinalIgnoreCase))
            || (schemes.Any(s => s.Equals("Basic", StringComparison.OrdinalIgnoreCase))
                && (validator.Status == Services.TestStepStatus.Ok || settings.AllowBasicAuthentication));
        if (usable)
            return $"Credencial recusada pela câmera (401) em {operation}. Esquemas oferecidos: {offered}. Confira usuário e senha e se o usuário tem permissão para esta API (a Axis responde 401 também para falta de permissão).";
        return schemes.Any(s => s.Equals("Basic", StringComparison.OrdinalIgnoreCase))
            ? $"Credencial não enviada em {operation}: a câmera aceita apenas Basic e o certificado apresentado não foi validado; a senha seria exposta. Cadastre o certificado da câmera (botão Certificado) ou habilite Capture:AllowBasicAuthentication."
            : $"Credencial não enviada em {operation}: a câmera oferece {offered}, sem Digest nem Basic.";
    }

    private static string? TryAlgorithm(string? parameter)
    {
        if (string.IsNullOrEmpty(parameter))
            return null;
        var i = parameter.IndexOf("algorithm=", StringComparison.OrdinalIgnoreCase);
        if (i < 0)
            return null;
        var value = parameter[(i + 10)..].TrimStart('"');
        var end = value.IndexOfAny(new[] { '"', ',', ' ' });
        return end < 0 ? value : value[..end];
    }

    public static T? FindInner<T>(Exception? ex) where T : Exception
    {
        for (; ex is not null; ex = ex.InnerException)
            if (ex is T match)
                return match;
        return null;
    }
}

/// <summary>Entrega Digest sempre e Basic só com o certificado da conexão validado (ou com Basic liberado na configuração).</summary>
internal sealed class GuardedCredentials(NetworkCredential credential, CertificateValidator validator, bool allowUnvalidatedBasic) : ICredentials
{
    public NetworkCredential? GetCredential(Uri uri, string authType)
    {
        if (authType.Equals("Digest", StringComparison.OrdinalIgnoreCase))
            return credential;
        if (!authType.Equals("Basic", StringComparison.OrdinalIgnoreCase))
            return null;
        if (allowUnvalidatedBasic)
            return credential;
        if (validator.Status != Services.TestStepStatus.Ok)
            return null;
        validator.RequireValidated = true;
        return credential;
    }
}
