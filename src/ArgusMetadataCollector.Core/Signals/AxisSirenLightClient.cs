using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Text;
using System.Text.Json;
using RMTecnologia.ArgusMetadataCollector.Core.Configuration;
using RMTecnologia.ArgusMetadataCollector.Core.Models.Entities;
using RMTecnologia.ArgusMetadataCollector.Core.Security;
using RMTecnologia.ArgusMetadataCollector.Core.Vapix;

namespace RMTecnologia.ArgusMetadataCollector.Core.Signals;

/// <summary>Falha ao falar com o sinalizador, com mensagem para o usuário e sem credenciais.</summary>
public sealed class SignalException : Exception
{
    public SignalException(string message, Exception? inner = null, bool needsAttention = false, bool rejectedByDevice = false) : base(message, inner)
    {
        NeedsAttention = needsAttention;
        RejectedByDevice = rejectedByDevice;
    }

    /// <summary>Não se resolve repetindo (credencial, permissão, API ausente): a próxima tentativa espera o máximo.</summary>
    public bool NeedsAttention { get; }

    /// <summary>O aparelho respondeu, mas recusou o comando (ex.: parar um perfil que não está ativo).</summary>
    public bool RejectedByDevice { get; }
}

/// <summary>Cliente da API de sirene e luz da VAPIX (<c>/axis-cgi/siren_and_light.cgi</c>), usada pelo D4200-VE. Reutiliza as conexões.</summary>
/// <remarks>Os perfis são criados no próprio aparelho; o coletor só os inicia e para pelo nome.</remarks>
internal sealed class AxisSirenLightClient : IDisposable
{
    private const string ApiPath = "/axis-cgi/siren_and_light.cgi";

    private readonly Camera _device;
    private readonly CaptureSettings _capture;
    private readonly CertificateValidator _validator;
    private readonly HttpClient _http;

    public AxisSirenLightClient(Camera device, CameraCredentialValue credential, CaptureSettings capture, TimeSpan timeout)
    {
        _device = device;
        _capture = capture;
        _validator = new CertificateValidator(device);
        _http = VapixConnection.CreateClient(device, credential.UserName, credential.Password, capture, _validator, TimeSpan.FromMinutes(10), timeout);
    }

    /// <summary>Nomes dos perfis cadastrados no aparelho.</summary>
    public async Task<IReadOnlyList<string>> GetProfilesAsync(CancellationToken cancellationToken)
    {
        var data = await CallAsync("getProfiles", null, cancellationToken);
        if (data.ValueKind != JsonValueKind.Object || !data.TryGetProperty("profiles", out var list) || list.ValueKind != JsonValueKind.Array)
            return Array.Empty<string>();
        // O aparelho responde com "name" (D4200-VE, AXIS OS 12); o arquivo exportado pela página usa "profile".
        return list.EnumerateArray()
            .Select(p => p.TryGetProperty("name", out var name) || p.TryGetProperty("profile", out name) ? name.GetString() : null)
            .Where(n => !string.IsNullOrEmpty(n))
            .Select(n => n!)
            .ToList();
    }

    public Task StartAsync(string profile, CancellationToken cancellationToken) =>
        CallAsync("start", new Dictionary<string, object> { ["profile"] = profile }, cancellationToken);

    public Task StopAsync(string profile, CancellationToken cancellationToken) =>
        CallAsync("stop", new Dictionary<string, object> { ["profile"] = profile }, cancellationToken);

    private async Task<JsonElement> CallAsync(string method, Dictionary<string, object>? parameters, CancellationToken cancellationToken)
    {
        var request = new Dictionary<string, object> { ["apiVersion"] = "1.0", ["context"] = "argus", ["method"] = method };
        if (parameters is not null)
            request["params"] = parameters;
        var json = JsonSerializer.Serialize(request);
        var body = await SendAsync(method, () =>
        {
            var content = new StringContent(json, Encoding.UTF8);
            content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
            return new HttpRequestMessage(HttpMethod.Post, ApiPath) { Content = content };
        }, cancellationToken);
        try
        {
            using var document = JsonDocument.Parse(body);
            var root = document.RootElement;
            if (root.TryGetProperty("error", out var error))
            {
                var code = error.TryGetProperty("code", out var c) ? c.ToString() : "?";
                var message = error.TryGetProperty("message", out var m) ? m.ToString() : string.Empty;
                // Erro de autorização vem com HTTP 200 (ex.: "Caller 'wwwov' is not authorized to perform action ...").
                if (message.Contains("not authorized", StringComparison.OrdinalIgnoreCase))
                    throw new SignalException($"O usuário cadastrado no aparelho não tem permissão para {method}. Cadastre em Câmeras (botão Credencial) "
                        + "um usuário com permissão para a API de sirene e luz; no D4200-VE, o perfil Operador pode não bastar. "
                        + $"Resposta do aparelho: {Shorten(message)}", needsAttention: true);
                throw new SignalException($"O sinalizador recusou {method} (erro {code}): {Shorten(message)}", rejectedByDevice: true);
            }
            return root.TryGetProperty("data", out var data) ? data.Clone() : default;
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
            throw new SignalException($"Resposta inválida do sinalizador em {method}.", ex);
        }
    }

    private async Task<string> SendAsync(string operation, Func<HttpRequestMessage> create, CancellationToken cancellationToken)
    {
        try
        {
            using var request = create();
            using var response = await _http.SendAsync(request, cancellationToken);
            if (!response.IsSuccessStatusCode)
                throw new SignalException(response.StatusCode switch
                {
                    HttpStatusCode.Unauthorized => VapixConnection.AuthFailureMessage(response, operation, _validator, _capture),
                    HttpStatusCode.Forbidden => "Sem permissão para acionar o sinalizador (403). O usuário do aparelho precisa do perfil Operador.",
                    HttpStatusCode.NotFound => "Este aparelho ou versão do AXIS OS não tem a API de sirene e luz (404).",
                    HttpStatusCode.TooManyRequests => "O aparelho pediu menos requisições (429).",
                    _ => $"O aparelho respondeu HTTP {(int)response.StatusCode} em {operation}."
                }, needsAttention: response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden or HttpStatusCode.NotFound
                    or HttpStatusCode.TooManyRequests);
            // Não usa o charset do Content-Type: a Axis envia "utf8", que o .NET não reconhece.
            return Encoding.UTF8.GetString(await response.Content.ReadAsByteArrayAsync(cancellationToken));
        }
        catch (OperationCanceledException ex) when (!cancellationToken.IsCancellationRequested)
        {
            throw new SignalException($"Tempo esgotado ao falar com {_device.Host}:{_device.HttpsPort}.", ex);
        }
        catch (HttpRequestException ex)
        {
            throw new SignalException(
                _validator.Rejected ? "Certificado do aparelho rejeitado: " + string.Join("; ", _validator.Presented?.ValidationErrors ?? Array.Empty<string>())
                : VapixConnection.FindInner<AuthenticationException>(ex) is { } tls ? "Falha no TLS: " + tls.Message
                : $"Falha de rede em {_device.Host}:{_device.HttpsPort}: {VapixConnection.FindInner<SocketException>(ex)?.Message ?? ex.Message}", ex);
        }
    }

    private static string Shorten(string text) => text.Trim() is var t && t.Length > 200 ? t[..200] : t;

    public void Dispose() => _http.Dispose();
}
