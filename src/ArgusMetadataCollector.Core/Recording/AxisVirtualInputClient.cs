using System.Net;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Text;
using RMTecnologia.ArgusMetadataCollector.Core.Configuration;
using RMTecnologia.ArgusMetadataCollector.Core.Models.Entities;
using RMTecnologia.ArgusMetadataCollector.Core.Security;
using RMTecnologia.ArgusMetadataCollector.Core.Vapix;

namespace RMTecnologia.ArgusMetadataCollector.Core.Recording;

/// <summary>Falha ao acionar a entrada virtual da câmera, com mensagem para o usuário e sem credenciais.</summary>
public sealed class RecordingTriggerException : Exception
{
    public RecordingTriggerException(string message, Exception? inner = null, bool needsAttention = false) : base(message, inner) => NeedsAttention = needsAttention;

    /// <summary>Não se resolve repetindo (credencial, permissão, API ausente): a próxima tentativa espera o máximo.</summary>
    public bool NeedsAttention { get; }
}

/// <summary>
/// Cliente das entradas virtuais da VAPIX (<c>/axis-cgi/virtualinput/activate.cgi</c> e <c>deactivate.cgi</c>, AXIS OS 5.50+).
/// O gravador (ex.: AXIS Camera Station) usa o evento "Virtual input" da câmera como gatilho.
/// </summary>
internal sealed class AxisVirtualInputClient : IDisposable
{
    public const int MinPort = 1;
    public const int MaxPort = 64;

    private readonly Camera _device;
    private readonly CaptureSettings _capture;
    private readonly CertificateValidator _validator;
    private readonly HttpClient _http;

    public AxisVirtualInputClient(Camera device, CameraCredentialValue credential, CaptureSettings capture, TimeSpan timeout)
    {
        _device = device;
        _capture = capture;
        _validator = new CertificateValidator(device);
        _http = VapixConnection.CreateClient(device, credential.UserName, credential.Password, capture, _validator, TimeSpan.FromMinutes(10), timeout);
    }

    /// <summary>Liga a entrada por <paramref name="holdSeconds"/> segundos; ligada de novo antes do fim, o prazo recomeça.</summary>
    public Task ActivateAsync(int port, int holdSeconds, CancellationToken cancellationToken) =>
        SendAsync("ligar a entrada virtual", $"/axis-cgi/virtualinput/activate.cgi?schemaversion=1&port={port}&duration={Math.Max(1, holdSeconds)}", "ActivateSuccess", cancellationToken);

    public Task DeactivateAsync(int port, CancellationToken cancellationToken) =>
        SendAsync("desligar a entrada virtual", $"/axis-cgi/virtualinput/deactivate.cgi?schemaversion=1&port={port}", "DeactivateSuccess", cancellationToken);

    private async Task SendAsync(string operation, string path, string successElement, CancellationToken cancellationToken)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, path);
            using var response = await _http.SendAsync(request, cancellationToken);
            if (!response.IsSuccessStatusCode)
                throw new RecordingTriggerException(response.StatusCode switch
                {
                    HttpStatusCode.Unauthorized => VapixConnection.AuthFailureMessage(response, operation, _validator, _capture),
                    HttpStatusCode.Forbidden => "Sem permissão para acionar a entrada virtual (403). O usuário da câmera precisa do perfil Operador.",
                    HttpStatusCode.NotFound => "Esta câmera ou versão do AXIS OS não tem entradas virtuais (404).",
                    HttpStatusCode.TooManyRequests => "A câmera pediu menos requisições (429).",
                    _ => $"A câmera respondeu HTTP {(int)response.StatusCode} ao {operation}."
                }, needsAttention: response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden or HttpStatusCode.NotFound
                    or HttpStatusCode.TooManyRequests);
            // Não usa o charset do Content-Type: a Axis envia "utf8", que o .NET não reconhece.
            var body = Encoding.UTF8.GetString(await response.Content.ReadAsByteArrayAsync(cancellationToken));
            if (!body.Contains(successElement, StringComparison.Ordinal))
                throw new RecordingTriggerException($"A câmera recusou {operation}: {Describe(body)}", needsAttention: true);
        }
        catch (OperationCanceledException ex) when (!cancellationToken.IsCancellationRequested)
        {
            throw new RecordingTriggerException($"Tempo esgotado ao falar com {_device.Host}:{_device.HttpsPort}.", ex);
        }
        catch (HttpRequestException ex)
        {
            throw new RecordingTriggerException(
                _validator.Rejected ? "Certificado da câmera rejeitado: " + string.Join("; ", _validator.Presented?.ValidationErrors ?? Array.Empty<string>())
                : VapixConnection.FindInner<AuthenticationException>(ex) is { } tls ? "Falha no TLS: " + tls.Message
                : $"Falha de rede em {_device.Host}:{_device.HttpsPort}: {VapixConnection.FindInner<SocketException>(ex)?.Message ?? ex.Message}", ex);
        }
    }

    /// <summary>Texto do erro devolvido pela câmera (ex.: porta inexistente), sem as marcas do XML.</summary>
    private static string Describe(string body)
    {
        var text = System.Text.RegularExpressions.Regex.Replace(body, "<[^>]+>", " ");
        text = System.Text.RegularExpressions.Regex.Replace(text, @"\s+", " ").Trim();
        return text.Length == 0 ? "resposta vazia." : text.Length > 200 ? text[..200] : text;
    }

    public void Dispose() => _http.Dispose();
}
