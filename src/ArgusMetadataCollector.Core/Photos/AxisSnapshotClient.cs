using System.Net;
using System.Net.Sockets;
using System.Security.Authentication;
using RMTecnologia.ArgusMetadataCollector.Core.Configuration;
using RMTecnologia.ArgusMetadataCollector.Core.Models.Entities;
using RMTecnologia.ArgusMetadataCollector.Core.Security;
using RMTecnologia.ArgusMetadataCollector.Core.Vapix;

namespace RMTecnologia.ArgusMetadataCollector.Core.Photos;

/// <summary>Falha ao tirar a foto, com mensagem para o usuário e sem credenciais.</summary>
public sealed class StayPhotoException : Exception
{
    public StayPhotoException(string message, Exception? inner = null, bool needsAttention = false) : base(message, inner) => NeedsAttention = needsAttention;

    /// <summary>Não se resolve repetindo (credencial, permissão, API ausente): a próxima tentativa espera o máximo.</summary>
    public bool NeedsAttention { get; }
}

/// <summary>Foto JPEG da câmera pela VAPIX (<c>/axis-cgi/jpg/image.cgi</c>).</summary>
internal sealed class AxisSnapshotClient : IDisposable
{
    private const int MaxBytes = 10 * 1024 * 1024;
    private readonly Camera _device;
    private readonly CaptureSettings _capture;
    private readonly CertificateValidator _validator;
    private readonly HttpClient _http;

    public AxisSnapshotClient(Camera device, CameraCredentialValue credential, CaptureSettings capture, TimeSpan timeout)
    {
        _device = device;
        _capture = capture;
        _validator = new CertificateValidator(device);
        _http = VapixConnection.CreateClient(device, credential.UserName, credential.Password, capture, _validator, TimeSpan.FromMinutes(10), timeout);
    }

    public static string PathFor(string? resolution, int compression)
    {
        var query = new List<string>();
        if (!string.IsNullOrWhiteSpace(resolution))
            query.Add("resolution=" + Uri.EscapeDataString(resolution.Trim()));
        query.Add("compression=" + Math.Clamp(compression, 0, 100));
        return "/axis-cgi/jpg/image.cgi?" + string.Join('&', query);
    }

    public async Task<byte[]> SnapshotAsync(string? resolution, int compression, CancellationToken cancellationToken)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, PathFor(resolution, compression));
            using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            if (!response.IsSuccessStatusCode)
                throw new StayPhotoException(response.StatusCode switch
                {
                    HttpStatusCode.Unauthorized => VapixConnection.AuthFailureMessage(response, "tirar a foto", _validator, _capture),
                    HttpStatusCode.Forbidden => "Sem permissão para tirar a foto (403). O usuário da câmera precisa do perfil Visualizador ou superior.",
                    HttpStatusCode.NotFound => "Esta câmera não tem a API de fotos JPEG (404).",
                    HttpStatusCode.TooManyRequests => "A câmera pediu menos requisições (429).",
                    _ => $"A câmera respondeu HTTP {(int)response.StatusCode} ao tirar a foto."
                }, needsAttention: response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden or HttpStatusCode.NotFound
                    or HttpStatusCode.TooManyRequests);
            if (response.Content.Headers.ContentLength > MaxBytes)
                throw new StayPhotoException("A foto da câmera passou de 10 MB; reduza a resolução em Photos:Resolution.", needsAttention: true);
            var bytes = await response.Content.ReadAsByteArrayAsync(cancellationToken);
            // JPEG começa com FF D8; um erro da câmera (ex.: resolução não suportada) vem como texto com HTTP 200.
            if (bytes.Length < 4 || bytes[0] != 0xFF || bytes[1] != 0xD8)
                throw new StayPhotoException($"A câmera não devolveu uma imagem JPEG: {Describe(bytes)}", needsAttention: true);
            if (bytes.Length > MaxBytes)
                throw new StayPhotoException("A foto da câmera passou de 10 MB; reduza a resolução em Photos:Resolution.", needsAttention: true);
            return bytes;
        }
        catch (OperationCanceledException ex) when (!cancellationToken.IsCancellationRequested)
        {
            throw new StayPhotoException($"Tempo esgotado ao falar com {_device.Host}:{_device.HttpsPort}.", ex);
        }
        catch (HttpRequestException ex)
        {
            throw new StayPhotoException(
                _validator.Rejected ? "Certificado da câmera rejeitado: " + string.Join("; ", _validator.Presented?.ValidationErrors ?? Array.Empty<string>())
                : VapixConnection.FindInner<AuthenticationException>(ex) is { } tls ? "Falha no TLS: " + tls.Message
                : $"Falha de rede em {_device.Host}:{_device.HttpsPort}: {VapixConnection.FindInner<SocketException>(ex)?.Message ?? ex.Message}", ex);
        }
    }

    private static string Describe(byte[] body)
    {
        var text = System.Text.Encoding.UTF8.GetString(body, 0, Math.Min(body.Length, 400));
        text = System.Text.RegularExpressions.Regex.Replace(text, "<[^>]+>", " ");
        text = System.Text.RegularExpressions.Regex.Replace(text, @"\s+", " ").Trim();
        return text.Length == 0 ? "resposta vazia." : text.Length > 200 ? text[..200] : text;
    }

    public void Dispose() => _http.Dispose();
}
