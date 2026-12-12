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

namespace RMTecnologia.ArgusMetadataCollector.Core.Overlay;

/// <summary>Falha ao falar com a câmera, com mensagem para o usuário e sem credenciais.</summary>
public sealed class OverlayException : Exception
{
    public OverlayException(string message, Exception? inner = null, bool needsAttention = false) : base(message, inner) =>
        NeedsAttention = needsAttention;

    /// <summary>Não se resolve repetindo (credencial, permissão, API ausente, conflito): a próxima tentativa espera o máximo.</summary>
    public bool NeedsAttention { get; }
}

/// <summary>Texto existente na câmera.</summary>
public sealed record AxisTextOverlay(int Identity, string Text);

/// <summary>Cliente das APIs de overlay da VAPIX para uma câmera (perfil Operator). Reutiliza as conexões.</summary>
/// <remarks>
/// <c>/axis-cgi/dynamicoverlay/dynamicoverlay.cgi</c> cria e configura os textos;
/// <c>/axis-cgi/dynamicoverlay.cgi</c> troca o valor dos slots #D1 a #D16.
/// </remarks>
internal sealed class AxisOverlayClient : IDisposable
{
    private const string OverlayPath = "/axis-cgi/dynamicoverlay/dynamicoverlay.cgi";
    private const string TextPath = "/axis-cgi/dynamicoverlay.cgi";

    private readonly Camera _camera;
    private readonly CaptureSettings _capture;
    private readonly CertificateValidator _validator;
    private readonly HttpClient _http;

    public AxisOverlayClient(Camera camera, CameraCredentialValue credential, CaptureSettings capture, TimeSpan timeout)
    {
        _camera = camera;
        _capture = capture;
        _validator = new CertificateValidator(camera);
        _http = VapixConnection.CreateClient(camera, credential.UserName, credential.Password, capture, _validator, TimeSpan.FromMinutes(10), timeout);
    }

    public async Task<IReadOnlyList<AxisTextOverlay>> ListAsync(CancellationToken cancellationToken)
    {
        var data = await CallAsync("list", new Dictionary<string, object>(), cancellationToken);
        if (data.ValueKind != JsonValueKind.Object || !data.TryGetProperty("textOverlays", out var list) || list.ValueKind != JsonValueKind.Array)
            return Array.Empty<AxisTextOverlay>();
        return list.EnumerateArray()
            .Where(o => o.TryGetProperty("identity", out _))
            .Select(o => new AxisTextOverlay(o.GetProperty("identity").GetInt32(), o.TryGetProperty("text", out var t) ? t.GetString() ?? string.Empty : string.Empty))
            .ToList();
    }

    public async Task<int> AddTextAsync(OverlayLayout layout, CancellationToken cancellationToken)
    {
        var parameters = Parameters(layout);
        parameters["camera"] = 1;
        var data = await CallAsync("addText", parameters, cancellationToken);
        return data.ValueKind == JsonValueKind.Object && data.TryGetProperty("identity", out var identity)
            ? identity.GetInt32()
            : throw new OverlayException("A câmera não informou o identificador do overlay criado.");
    }

    public Task SetTextAsync(int identity, OverlayLayout layout, CancellationToken cancellationToken)
    {
        var parameters = Parameters(layout);
        parameters["identity"] = identity;
        return CallAsync("setText", parameters, cancellationToken);
    }

    public Task RemoveAsync(int identity, CancellationToken cancellationToken) =>
        CallAsync("remove", new Dictionary<string, object> { ["identity"] = identity }, cancellationToken);

    /// <summary>Troca o valor de um slot de texto dinâmico.</summary>
    public async Task SetSlotAsync(int slot, string value, CancellationToken cancellationToken)
    {
        var body = await SendAsync("settext", () => new HttpRequestMessage(HttpMethod.Get,
            $"{TextPath}?action=settext&text_index={slot}&text={Uri.EscapeDataString(value)}"), cancellationToken);
        // O corpo de sucesso não é documentado; um erro pode vir com HTTP 200.
        if (body.Contains("error", StringComparison.OrdinalIgnoreCase))
            throw new OverlayException($"A câmera recusou o texto do slot {slot}: {Shorten(body)}");
    }

    private static Dictionary<string, object> Parameters(OverlayLayout layout)
    {
        var parameters = new Dictionary<string, object>
        {
            ["text"] = layout.Text,
            ["position"] = layout.Position,
            ["textColor"] = layout.TextColor,
            ["textBGColor"] = layout.BackgroundColor
        };
        if (layout.FontSize is { } size)
            parameters["fontSize"] = size;
        return parameters;
    }

    private async Task<JsonElement> CallAsync(string method, Dictionary<string, object> parameters, CancellationToken cancellationToken)
    {
        var json = JsonSerializer.Serialize(new Dictionary<string, object>
        {
            ["apiVersion"] = "1.0", ["context"] = "argus", ["method"] = method, ["params"] = parameters
        });
        var body = await SendAsync(method, () =>
        {
            var content = new StringContent(json, Encoding.UTF8);
            content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
            return new HttpRequestMessage(HttpMethod.Post, OverlayPath) { Content = content };
        }, cancellationToken);
        try
        {
            using var document = JsonDocument.Parse(body);
            var root = document.RootElement;
            if (root.TryGetProperty("error", out var error))
                throw new OverlayException(ErrorMessage(method, error));
            return root.TryGetProperty("data", out var data) ? data.Clone() : default;
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
            throw new OverlayException($"Resposta inválida da câmera em {method}.", ex);
        }
    }

    private async Task<string> SendAsync(string operation, Func<HttpRequestMessage> create, CancellationToken cancellationToken)
    {
        try
        {
            using var request = create();
            using var response = await _http.SendAsync(request, cancellationToken);
            if (!response.IsSuccessStatusCode)
                throw new OverlayException(response.StatusCode switch
                {
                    HttpStatusCode.Unauthorized => VapixConnection.AuthFailureMessage(response, operation, _validator, _capture),
                    HttpStatusCode.Forbidden => "Sem permissão para alterar o overlay (403). O usuário da câmera precisa do perfil Operador.",
                    HttpStatusCode.NotFound => "Esta câmera ou versão do AXIS OS não tem a API de overlay (404).",
                    HttpStatusCode.TooManyRequests => "A câmera pediu menos requisições (429).",
                    _ => $"A câmera respondeu HTTP {(int)response.StatusCode} em {operation}."
                }, needsAttention: response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden or HttpStatusCode.NotFound
                    or HttpStatusCode.TooManyRequests);
            // Não usa o charset do Content-Type: a Axis envia "utf8", que o .NET não reconhece.
            return Encoding.UTF8.GetString(await response.Content.ReadAsByteArrayAsync(cancellationToken));
        }
        catch (OperationCanceledException ex) when (!cancellationToken.IsCancellationRequested)
        {
            throw new OverlayException($"Tempo esgotado ao falar com {_camera.Host}:{_camera.HttpsPort}.", ex);
        }
        catch (HttpRequestException ex)
        {
            throw new OverlayException(
                _validator.Rejected ? "Certificado da câmera rejeitado: " + string.Join("; ", _validator.Presented?.ValidationErrors ?? Array.Empty<string>())
                : VapixConnection.FindInner<AuthenticationException>(ex) is { } tls ? "Falha no TLS: " + tls.Message
                : $"Falha de rede em {_camera.Host}:{_camera.HttpsPort}: {VapixConnection.FindInner<SocketException>(ex)?.Message ?? ex.Message}", ex);
        }
    }

    private static string ErrorMessage(string method, JsonElement error)
    {
        var code = error.TryGetProperty("code", out var c) ? c.ToString() : "?";
        return code == "300"
            ? "A câmera atingiu o limite de overlays. Remova um texto que não seja usado."
            : $"A câmera recusou {method} (erro {code}): {Shorten(error.TryGetProperty("message", out var m) ? m.ToString() : string.Empty)}";
    }

    private static string Shorten(string text) => text.Trim() is var t && t.Length > 200 ? t[..200] : t;

    public void Dispose() => _http.Dispose();
}
