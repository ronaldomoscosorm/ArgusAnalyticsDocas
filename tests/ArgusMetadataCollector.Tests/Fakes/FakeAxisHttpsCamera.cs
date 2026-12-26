using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace RMTecnologia.ArgusMetadataCollector.Tests.Fakes;

/// <summary>Certificados gerados para os testes TLS.</summary>
internal static class TestCertificates
{
    public static X509Certificate2 CreateAuthority(string name = "Argus Test CA")
    {
        using var key = RSA.Create(2048);
        var request = new CertificateRequest($"CN={name}", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign | X509KeyUsageFlags.CrlSign, true));
        using var ca = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-3), DateTimeOffset.UtcNow.AddYears(1));
        return Reload(ca);
    }

    /// <summary>Certificado de servidor; autoassinado quando <paramref name="issuer"/> é nulo.</summary>
    public static X509Certificate2 CreateServer(X509Certificate2? issuer = null, IPAddress? ip = null, string? dns = null,
        DateTimeOffset? notAfter = null)
    {
        using var key = RSA.Create(2048);
        var request = new CertificateRequest("CN=axis-test-camera", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        var san = new SubjectAlternativeNameBuilder();
        if (ip is not null) san.AddIpAddress(ip);
        if (dns is not null) san.AddDnsName(dns);
        request.CertificateExtensions.Add(san.Build());
        request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(new OidCollection { new("1.3.6.1.5.5.7.3.1") }, false));
        var notBefore = DateTimeOffset.UtcNow.AddDays(-2);
        var end = notAfter ?? DateTimeOffset.UtcNow.AddMonths(6);

        if (issuer is null)
        {
            using var self = request.CreateSelfSigned(notBefore, end);
            return Reload(self);
        }

        var serial = RandomNumberGenerator.GetBytes(12);
        using var signed = request.Create(issuer, notBefore, end, serial);
        using var withKey = signed.CopyWithPrivateKey(key);
        return Reload(withKey);
    }

    // Recarrega via PFX para que o SslStream do servidor consiga usar a chave em todas as plataformas.
    private static X509Certificate2 Reload(X509Certificate2 certificate) =>
        new(certificate.Export(X509ContentType.Pfx), (string?)null, X509KeyStorageFlags.Exportable);
}

/// <summary>Câmera Axis simulada em HTTPS: basicdeviceinfo sem autenticação; apidiscovery e /vapix/services com Digest (MD5, qop=auth) ou só Basic.</summary>
/// <remarks>Usada só para testar o cliente; não substitui a validação com a câmera real.</remarks>
internal sealed class FakeAxisHttpsCamera : IAsyncDisposable
{
    public const string UserName = "root";
    public const string Password = "senha-de-teste";
    private const string Realm = "AXIS_ACCC8E000000";


    private readonly WebApplication _app;

    private FakeAxisHttpsCamera(WebApplication app, int port)
    {
        _app = app;
        Port = port;
    }

    public int Port { get; }
    public int DigestAttempts { get; private set; }
    public int BasicAttempts { get; private set; }

    /// <summary>Resposta de GetEventInstances; nula = 404 em /vapix/services.</summary>
    public string? EventInstancesXml { get; set; }

    /// <summary>Content-Type recebido na última chamada a /vapix/services.</summary>
    public string? LastSoapContentType { get; private set; }

    /// <summary>Quando verdadeiro, apidiscovery responde sem pedir autenticação.</summary>
    public bool AnonymousApiDiscovery { get; set; }

    /// <summary>Textos no vídeo, por identificador.</summary>
    public SortedDictionary<int, string> Overlays { get; } = new();

    /// <summary>Valores dos slots #D1 a #D16.</summary>
    public Dictionary<int, string> Slots { get; } = new();

    /// <summary>Chamadas aceitas às APIs de overlay: método ou <c>settext:slot</c>.</summary>
    public List<string> OverlayCalls { get; } = new();

    /// <summary>Último corpo de addText/setText.</summary>
    public JsonElement LastOverlayParameters { get; private set; }

    /// <summary>Status HTTP forçado nas APIs de overlay.</summary>
    public int? OverlayFailure { get; set; }

    /// <summary>Corpo de settext com HTTP 200.</summary>
    public string SetTextResponse { get; set; } = "OK";

    /// <summary>Perfis de sirene e luz cadastrados (D4200-VE).</summary>
    public List<string> SirenProfiles { get; } = new() { "Verde fixo", "Amarelo fixo", "Laranja fixo", "Vermelho fixo", "Roxo fixo" };

    /// <summary>Perfis em execução.</summary>
    public HashSet<string> ActiveProfiles { get; } = new();

    /// <summary>Chamadas aceitas à API de sirene e luz: <c>método</c> ou <c>método:perfil</c>.</summary>
    public List<string> SirenCalls { get; } = new();

    /// <summary>Métodos recusados por falta de permissão do usuário, com HTTP 200 (como o D4200-VE com o perfil Operador).</summary>
    public HashSet<string> SirenUnauthorized { get; } = new();

    /// <summary>Entradas virtuais ligadas: entrada → prazo pedido em segundos (0 = sem prazo).</summary>
    public Dictionary<int, int> VirtualInputs { get; } = new();

    /// <summary>Chamadas aceitas às entradas virtuais: <c>activate:porta:prazo</c> ou <c>deactivate:porta</c>.</summary>
    public List<string> VirtualInputCalls { get; } = new();

    /// <summary>Status HTTP forçado nas entradas virtuais.</summary>
    public int? VirtualInputFailure { get; set; }

    /// <summary>Maior entrada virtual que a câmera tem; acima dela, responde com erro.</summary>
    public int VirtualInputCount { get; set; } = 64;

    /// <summary>Consultas aceitas à foto JPEG (<c>jpg/image.cgi</c>), com a query string.</summary>
    public List<string> SnapshotCalls { get; } = new();

    /// <summary>Status HTTP forçado na foto JPEG.</summary>
    public int? SnapshotFailure { get; set; }

    /// <summary>Cor do "caminhão" desenhado na vaga da foto (região padrão da D05); muda para simular outro caminhão.</summary>
    public SkiaSharp.SKColor SnapshotTruckColor { get; set; } = new(240, 240, 240);

    /// <summary>Quanto do caminhão já saiu da vaga, de 0 (parado) a 1 (vaga vazia): a parte de trás some primeiro.</summary>
    public float SnapshotTruckShift { get; set; }

    /// <summary>Texto devolvido com HTTP 200 no lugar da imagem (como a Axis faz com resolução inválida).</summary>
    public string? SnapshotTextError { get; set; }

    /// <summary>Status HTTP forçado na API de sirene e luz.</summary>
    public int? SirenFailure { get; set; }

    private string Siren(JsonElement request)
    {
        var method = request.GetProperty("method").GetString()!;
        var profile = request.TryGetProperty("params", out var p) && p.TryGetProperty("profile", out var n) ? n.GetString() : null;
        SirenCalls.Add(profile is null ? method : $"{method}:{profile}");
        string Error(int code, string message) => JsonSerializer.Serialize(new { apiVersion = "1.0", method, error = new { code, message } });
        string Ok(object data) => JsonSerializer.Serialize(new { apiVersion = "1.0", context = "argus", method, data });
        if (SirenUnauthorized.Contains(method))
            return Error(4, $"Caller 'wwwov' is not authorized to perform action 'com.axis.sirenandlightservice.{method.ToLowerInvariant()}extended': Authorization check failed: No rule exists that grants requested access");
        switch (method)
        {
            case "getProfiles":
                // Formato da resposta real do D4200-VE.
                return Ok(new { profiles = SirenProfiles.Select(x => new { name = x, light = new { pattern = "Steady", intensity = 5, priority = 1, speed = 1, colors = new[] { "green" } } }) });
            case "start" when profile is not null && SirenProfiles.Contains(profile):
                ActiveProfiles.Add(profile);
                return Ok(new { });
            case "stop" when profile is not null && ActiveProfiles.Remove(profile):
                return Ok(new { });
            case "start" or "stop":
                return Error(2104, "Profile not found or not running");
            default:
                return Error(1003, "Method not supported");
        }
    }

    /// <summary>Lista os textos já com os valores no lugar dos slots.</summary>
    public bool ListsRenderedText { get; set; }

    /// <summary>Reinício: os textos ganham os menores identificadores livres e os slots ficam vazios.</summary>
    public void RebootOverlays(params int[] order)
    {
        var texts = order.Select(i => Overlays[i]).ToList();
        Overlays.Clear();
        Slots.Clear();
        for (var i = 0; i < texts.Count; i++)
            Overlays[i] = texts[i];
    }

    private string Overlay(JsonElement request)
    {
        var method = request.GetProperty("method").GetString()!;
        var parameters = request.TryGetProperty("params", out var p) ? p.Clone() : default;
        OverlayCalls.Add(method);
        string Error(int code, string message) => JsonSerializer.Serialize(new { apiVersion = "1.0", error = new { code, message } });
        string Ok(object data) => JsonSerializer.Serialize(new { apiVersion = "1.0", context = "argus", method, data });
        switch (method)
        {
            case "list":
                return Ok(new { imageOverlays = Array.Empty<object>(), textOverlays = Overlays.Select(o => new { camera = 1, identity = o.Key,
                    text = ListsRenderedText ? System.Text.RegularExpressions.Regex.Replace(o.Value, @"#D(\d+)", m => Slots.GetValueOrDefault(int.Parse(m.Groups[1].Value), "")) : o.Value }) });
            case "addText":
                LastOverlayParameters = parameters;
                var identity = Enumerable.Range(0, 100).First(i => !Overlays.ContainsKey(i));
                Overlays[identity] = parameters.GetProperty("text").GetString()!;
                return Ok(new { camera = 1, identity });
            case "setText":
                LastOverlayParameters = parameters;
                if (parameters.TryGetProperty("camera", out _) || !Overlays.ContainsKey(parameters.GetProperty("identity").GetInt32()))
                    return Error(302, "Invalid identity");
                Overlays[parameters.GetProperty("identity").GetInt32()] = parameters.GetProperty("text").GetString()!;
                return Ok(new { });
            case "remove":
                return Overlays.Remove(parameters.GetProperty("identity").GetInt32()) ? Ok(new { }) : Error(302, "Invalid identity");
            default:
                return Error(102, "Method not supported");
        }
    }

    public static async Task<FakeAxisHttpsCamera> StartAsync(X509Certificate2 certificate, bool apiDiscoverySupported = true, bool digest = true)
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(k => k.Listen(IPAddress.Loopback, 0, l => l.UseHttps(certificate)));
        var app = builder.Build();
        FakeAxisHttpsCamera? self = null;

        app.MapPost("/axis-cgi/basicdeviceinfo.cgi", () => new AxisJsonResult(
            """{"apiVersion":"1.3","data":{"propertyList":{"ProdFullName":"AXIS P3285-LVE Dome Camera","ProdNbr":"P3285-LVE","Version":"11.11.73"}}}"""));

        app.MapPost("/axis-cgi/apidiscovery.cgi", (HttpContext context) =>
        {
            if (!apiDiscoverySupported)
                return Results.NotFound();
            if (!self!.AnonymousApiDiscovery && !Authorized(context))
                return Results.StatusCode(401);
            return new AxisJsonResult(
                """{"apiVersion":"1.0","data":{"apiList":[{"id":"event-streaming-over-websocket","version":"1.0"},{"id":"basic-device-info","version":"1.3"},{"id":"object-analytics","version":"1.6"}]}}""");
        });

        app.MapPost("/vapix/services", (HttpContext context) =>
        {
            if (self!.EventInstancesXml is null)
                return Results.NotFound();
            if (!Authorized(context))
                return Results.StatusCode(401);
            self.LastSoapContentType = context.Request.ContentType;
            return Results.Text(self.EventInstancesXml, "application/soap+xml; charset=utf-8");
        });

        app.MapPost("/axis-cgi/dynamicoverlay/dynamicoverlay.cgi", async (HttpContext context) =>
        {
            if (self!.OverlayFailure is { } status)
                return Results.StatusCode(status);
            if (!Authorized(context))
                return Results.StatusCode(401);
            using var body = await JsonDocument.ParseAsync(context.Request.Body);
            return new AxisJsonResult(self.Overlay(body.RootElement));
        });

        app.MapGet("/axis-cgi/dynamicoverlay.cgi", (HttpContext context) =>
        {
            if (self!.OverlayFailure is { } status)
                return Results.StatusCode(status);
            if (!Authorized(context))
                return Results.StatusCode(401);
            var slot = int.Parse(context.Request.Query["text_index"]!);
            self.OverlayCalls.Add($"settext:{slot}");
            self.Slots[slot] = context.Request.Query["text"]!;
            return Results.Text(self.SetTextResponse);
        });

        app.MapPost("/axis-cgi/siren_and_light.cgi", async (HttpContext context) =>
        {
            if (self!.SirenFailure is { } status)
                return Results.StatusCode(status);
            if (!Authorized(context))
                return Results.StatusCode(401);
            using var body = await JsonDocument.ParseAsync(context.Request.Body);
            return new AxisJsonResult(self.Siren(body.RootElement));
        });

        IResult VirtualInput(HttpContext context, bool activate)
        {
            if (self!.VirtualInputFailure is { } status)
                return Results.StatusCode(status);
            if (!Authorized(context))
                return Results.StatusCode(401);
            var port = int.Parse(context.Request.Query["port"]!);
            const string Head = """<?xml version="1.0" encoding="utf-8"?><VirtualInputResponse xmlns="http://www.axis.com/vapix/http_cgi/virtualinput1" SchemaVersion="1.1">""";
            if (port < 1 || port > self.VirtualInputCount)
                return Results.Text($"{Head}<GeneralError><ErrorCode>20</ErrorCode><ErrorDescription>Invalid port number</ErrorDescription></GeneralError></VirtualInputResponse>", "text/xml");
            if (activate)
            {
                var duration = int.TryParse(context.Request.Query["duration"], out var d) ? d : 0;
                self.VirtualInputCalls.Add($"activate:{port}:{duration}");
                var changed = !self.VirtualInputs.ContainsKey(port);
                self.VirtualInputs[port] = duration;
                return Results.Text($"{Head}<Success><ActivateSuccess><StateChanged>{(changed ? "true" : "false")}</StateChanged></ActivateSuccess></Success></VirtualInputResponse>", "text/xml");
            }
            self.VirtualInputCalls.Add($"deactivate:{port}");
            var removed = self.VirtualInputs.Remove(port);
            return Results.Text($"{Head}<Success><DeactivateSuccess><StateChanged>{(removed ? "true" : "false")}</StateChanged></DeactivateSuccess></Success></VirtualInputResponse>", "text/xml");
        }
        app.MapGet("/axis-cgi/virtualinput/activate.cgi", (HttpContext context) => VirtualInput(context, true));
        app.MapGet("/axis-cgi/virtualinput/deactivate.cgi", (HttpContext context) => VirtualInput(context, false));
        app.MapGet("/axis-cgi/jpg/image.cgi", (HttpContext context) =>
        {
            if (self!.SnapshotFailure is { } status)
                return Results.StatusCode(status);
            if (!Authorized(context))
                return Results.StatusCode(401);
            if (self.SnapshotTextError is { } text)
                return Results.Text(text, "text/plain");
            self.SnapshotCalls.Add(context.Request.QueryString.Value ?? string.Empty);
            return Results.Bytes(Snapshot(self.SnapshotTruckColor, self.SnapshotTruckShift), "image/jpeg");
        });

        bool Authorized(HttpContext context)
        {
            var header = context.Request.Headers.Authorization.ToString();
            if (digest && header.StartsWith("Digest ", StringComparison.OrdinalIgnoreCase))
            {
                self!.DigestAttempts++;
                if (ValidDigest(header, context.Request.Method))
                    return true;
            }
            else if (!digest && header.StartsWith("Basic ", StringComparison.OrdinalIgnoreCase))
            {
                self!.BasicAttempts++;
                if (Encoding.UTF8.GetString(Convert.FromBase64String(header[6..])) == $"{UserName}:{Password}")
                    return true;
            }
            context.Response.Headers.WWWAuthenticate = digest
                ? $"Digest realm=\"{Realm}\", nonce=\"{Guid.NewGuid():N}\", algorithm=MD5, qop=\"auth\""
                : $"Basic realm=\"{Realm}\"";
            return false;
        }

        await app.StartAsync();
        var port = new Uri(app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First()).Port;
        self = new FakeAxisHttpsCamera(app, port);
        return self;
    }

    /// <summary>Foto 320x180: piso cinza e um retângulo da cor do caminhão dentro da região padrão da vaga.</summary>
    public static byte[] Snapshot(SkiaSharp.SKColor truck, float shift = 0)
    {
        var top = 180 * (0.22f + 0.66f * Math.Clamp(shift, 0f, 1f));
        using var bitmap = new SkiaSharp.SKBitmap(320, 180);
        using (var canvas = new SkiaSharp.SKCanvas(bitmap))
        {
            canvas.Clear(new SkiaSharp.SKColor(120, 120, 125));
            using var paint = new SkiaSharp.SKPaint { Color = truck };
            if (shift < 1)
                canvas.DrawRect(new SkiaSharp.SKRect(320 * 0.50f, top, 320 * 0.73f, 180 * 0.88f), paint);
            using var stripe = new SkiaSharp.SKPaint { Color = new SkiaSharp.SKColor(30, 60, 160) };
            if (top < 180 * 0.70f)
                canvas.DrawRect(new SkiaSharp.SKRect(320 * 0.50f, 180 * 0.70f, 320 * 0.73f, 180 * 0.76f), stripe);
        }
        using var image = SkiaSharp.SKImage.FromBitmap(bitmap);
        using var data = image.Encode(SkiaSharp.SKEncodedImageFormat.Jpeg, 85);
        return data.ToArray();
    }

    private static bool ValidDigest(string header, string method)
    {
        var p = header["Digest ".Length..].Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .Select(x => x.Split('=', 2))
            .ToDictionary(x => x[0], x => x[1].Trim('"'), StringComparer.OrdinalIgnoreCase);
        static string Md5(string s) => Convert.ToHexString(MD5.HashData(Encoding.UTF8.GetBytes(s))).ToLowerInvariant();
        var ha1 = Md5($"{p["username"]}:{Realm}:{Password}");
        var ha2 = Md5($"{method}:{p["uri"]}");
        var expected = Md5($"{ha1}:{p["nonce"]}:{p["nc"]}:{p["cnonce"]}:{p["qop"]}:{ha2}");
        return p["username"] == UserName && string.Equals(expected, p["response"], StringComparison.OrdinalIgnoreCase);
    }

    public async ValueTask DisposeAsync()
    {
        await _app.StopAsync();
        await _app.DisposeAsync();
    }
}

/// <summary>JSON com o Content-Type exato da P3285: <c>charset=utf8</c> sem hífen, nome que o .NET não reconhece.</summary>
internal sealed class AxisJsonResult(string json) : IResult
{
    public Task ExecuteAsync(HttpContext httpContext)
    {
        httpContext.Response.Headers.ContentType = "application/json; charset=utf8";
        return httpContext.Response.Body.WriteAsync(Encoding.UTF8.GetBytes(json)).AsTask();
    }
}
