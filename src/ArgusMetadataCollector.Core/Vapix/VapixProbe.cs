using System.Net;
using System.Net.Http.Headers;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using RMTecnologia.ArgusMetadataCollector.Core.Configuration;
using RMTecnologia.ArgusMetadataCollector.Core.Models.Entities;
using RMTecnologia.ArgusMetadataCollector.Core.Services;

namespace RMTecnologia.ArgusMetadataCollector.Core.Vapix;

/// <inheritdoc />
/// <remarks>
/// Validação TLS por câmera, nunca global:
/// <list type="bullet">
/// <item>Padrão: cadeia confiável pelo sistema e nome do host conferido.</item>
/// <item>Com certificado cadastrado: aceito se for exatamente o certificado apresentado (fixação) ou se a cadeia
/// fechar na autoridade cadastrada com o nome do host correto.</item>
/// <item>Com "ignorar validação": a conexão segue, o resultado fica <see cref="TestStepStatus.Ignored"/> e os erros
/// que a validação teria apontado continuam no resultado.</item>
/// </list>
/// </remarks>
public class VapixProbe : IVapixProbe
{
    private const string DeviceInfoPath = "/axis-cgi/basicdeviceinfo.cgi";
    private const string ApiDiscoveryPath = "/axis-cgi/apidiscovery.cgi";

    private readonly CaptureSettings _settings;
    private readonly ILogger<VapixProbe> _logger;

    public VapixProbe(IOptions<CaptureSettings> settings, ILogger<VapixProbe> logger)
    {
        _settings = settings?.Value ?? throw new ArgumentNullException(nameof(settings));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <inheritdoc />
    public async Task<HttpsTestResult> ProbeAsync(Camera camera, string? userName, string? password, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(camera);
        var baseUri = VapixConnection.BaseUri(camera);
        var url = baseUri.ToString().TrimEnd('/');
        var validator = new CertificateValidator(camera);
        using var http = VapixConnection.CreateClient(camera, userName, password, _settings, validator);
        _logger.LogInformation("Testando HTTPS da câmera {CameraId} em {Url} (ignorar validação TLS: {Ignore}, certificado cadastrado: {Trusted})",
            camera.Id, url, camera.IgnoreCertificateValidation, !string.IsNullOrWhiteSpace(camera.TrustedCertificatePem));

        string? model = null, firmware = null;
        try
        {
            // Sem credencial: confirma rede e TLS e identifica o modelo.
            using (var info = await PostJsonAsync(http, DeviceInfoPath, "getAllUnrestrictedProperties", cancellationToken))
            {
                if (info.IsSuccessStatusCode)
                    (model, firmware) = ReadDeviceInfo(await ReadJsonTextAsync(info, cancellationToken));
            }

            var certificate = validator.Status;
            if (string.IsNullOrEmpty(userName))
                return Result(TestStepStatus.Ok, certificate, TestStepStatus.NotTested, TestStepStatus.NotTested,
                    "Rede e TLS OK. Sem credencial cadastrada: autenticação e API não testadas.");

            using var discovery = await PostJsonAsync(http, ApiDiscoveryPath, "getApiList", cancellationToken);
            switch (discovery.StatusCode)
            {
                case HttpStatusCode.OK:
                    var apis = ReadApiList(await ReadJsonTextAsync(discovery, cancellationToken));
                    if (discovery.RequestMessage?.Headers.Authorization is null)
                        return Result(TestStepStatus.Ok, certificate, TestStepStatus.NotTested, TestStepStatus.Ok,
                            $"API respondeu sem pedir autenticação ({apis.Count} API(s) VAPIX): a credencial não foi verificada aqui. A consulta de eventos confirma a credencial.", apis);
                    return Result(TestStepStatus.Ok, certificate, TestStepStatus.Ok, TestStepStatus.Ok,
                        $"HTTPS OK: autenticado, {apis.Count} API(s) VAPIX informadas pela câmera.", apis);
                case HttpStatusCode.Unauthorized:
                    return Result(TestStepStatus.Ok, certificate, TestStepStatus.Failed, TestStepStatus.NotTested,
                        VapixConnection.AuthFailureMessage(discovery, "getApiList", validator, _settings));
                case HttpStatusCode.Forbidden:
                    return Result(TestStepStatus.Ok, certificate, TestStepStatus.Failed, TestStepStatus.NotTested,
                        "Credencial aceita, mas sem permissão para a API (403). Verifique o perfil do usuário na câmera.");
                case HttpStatusCode.NotFound:
                    return Result(TestStepStatus.Ok, certificate, TestStepStatus.NotTested, TestStepStatus.Failed,
                        "API não suportada: apidiscovery.cgi não existe nesta câmera/firmware.");
                default:
                    return Result(TestStepStatus.Ok, certificate, TestStepStatus.NotTested, TestStepStatus.Failed,
                        $"Resposta inesperada da API: HTTP {(int)discovery.StatusCode}.");
            }
        }
        catch (HttpRequestException ex) when (validator.Rejected || FindInner<AuthenticationException>(ex) is not null)
        {
            var reason = validator.Rejected
                ? "Certificado rejeitado: " + string.Join("; ", validator.Presented?.ValidationErrors ?? Array.Empty<string>())
                : "Falha no handshake TLS: " + FindInner<AuthenticationException>(ex)!.Message;
            _logger.LogWarning("Teste HTTPS da câmera {CameraId}: {Reason}", camera.Id, reason);
            return Result(TestStepStatus.Ok, TestStepStatus.Failed, TestStepStatus.NotTested, TestStepStatus.NotTested, reason);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && !cancellationToken.IsCancellationRequested)
        {
            var reason = ex is TaskCanceledException
                ? $"Tempo esgotado ao conectar em {camera.Host}:{camera.HttpsPort}."
                : $"Falha de rede em {camera.Host}:{camera.HttpsPort}: {FindInner<SocketException>(ex)?.Message ?? ex.Message}";
            // Conectou e o TLS passou, mas a resposta não veio: rede OK até o certificado.
            var network = validator.Status == TestStepStatus.NotTested ? TestStepStatus.Failed : TestStepStatus.Ok;
            _logger.LogWarning("Teste HTTPS da câmera {CameraId}: {Reason}", camera.Id, reason);
            return Result(network, validator.Status, TestStepStatus.NotTested, TestStepStatus.NotTested, reason);
        }

        HttpsTestResult Result(TestStepStatus network, TestStepStatus certificate, TestStepStatus auth, TestStepStatus api,
            string message, IReadOnlyList<string>? apis = null)
        {
            if (certificate == TestStepStatus.Ignored)
                message += " Validação do certificado IGNORADA para esta câmera.";
            return new HttpsTestResult(url, network, certificate, auth, api, message, validator.Presented, model, firmware,
                apis ?? Array.Empty<string>());
        }
    }

    /// <remarks>
    /// JSON é sempre UTF-8 (RFC 8259). Não usa o charset do Content-Type: a Axis envia <c>charset=utf8</c>,
    /// nome que o .NET não reconhece.
    /// </remarks>
    private static async Task<string> ReadJsonTextAsync(HttpResponseMessage response, CancellationToken cancellationToken) =>
        Encoding.UTF8.GetString(await response.Content.ReadAsByteArrayAsync(cancellationToken));

    private static Task<HttpResponseMessage> PostJsonAsync(HttpClient http, string path, string method, CancellationToken cancellationToken)
    {
        var body = JsonSerializer.Serialize(new { apiVersion = "1.0", method });
        return http.PostAsync(path, new StringContent(body, Encoding.UTF8, "application/json"), cancellationToken);
    }


    private static (string? Model, string? Firmware) ReadDeviceInfo(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("data", out var data) || !data.TryGetProperty("propertyList", out var props))
                return (null, null);
            string? Get(string name) => props.TryGetProperty(name, out var v) ? v.GetString() : null;
            return (Get("ProdFullName") ?? Get("ProdNbr"), Get("Version"));
        }
        catch (JsonException)
        {
            return (null, null);
        }
    }

    private static IReadOnlyList<string> ReadApiList(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("data", out var data) || !data.TryGetProperty("apiList", out var list))
                return Array.Empty<string>();
            return list.EnumerateArray()
                .Select(a => $"{a.GetProperty("id").GetString()} {(a.TryGetProperty("version", out var v) ? v.GetString() : "")}".Trim())
                .OrderBy(x => x, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or KeyNotFoundException)
        {
            return Array.Empty<string>();
        }
    }

    private static T? FindInner<T>(Exception? ex) where T : Exception => VapixConnection.FindInner<T>(ex);
}
