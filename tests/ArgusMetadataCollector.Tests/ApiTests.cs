using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using RMTecnologia.ArgusMetadataCollector.Api;
using RMTecnologia.ArgusMetadataCollector.Core;
using RMTecnologia.ArgusMetadataCollector.Core.Data;
using RMTecnologia.ArgusMetadataCollector.Core.Models;
using RMTecnologia.ArgusMetadataCollector.Core.Models.Entities;
using Xunit;

namespace RMTecnologia.ArgusMetadataCollector.Tests;

/// <summary>API local em Kestrel numa porta livre de 127.0.0.1, com banco SQLite real e migrações.</summary>
internal sealed class ApiHost : IAsyncDisposable
{
    private readonly string _directory;

    private ApiHost(string directory, WebApplication app)
    {
        _directory = directory;
        App = app;
        var address = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First();
        Client = new HttpClient { BaseAddress = new Uri(address) };
    }

    public WebApplication App { get; }
    public HttpClient Client { get; }

    public static async Task<ApiHost> StartAsync(IDictionary<string, string?>? settings = null, bool withWebUi = false)
    {
        var directory = Path.Combine(Path.GetTempPath(), "argus-api-tests-" + Guid.NewGuid().ToString("N"));
        var webRoot = Path.Combine(directory, "wwwroot");
        Directory.CreateDirectory(Path.Combine(webRoot, "assets"));
        if (withWebUi)
        {
            File.WriteAllText(Path.Combine(webRoot, "index.html"), "<!doctype html><div id=root></div>");
            File.WriteAllText(Path.Combine(webRoot, "assets", "app.js"), "console.log(1)");
        }
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Testing", ContentRootPath = directory, WebRootPath = webRoot });
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Logging.ClearProviders();
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?> { ["Storage:DatabasePath"] = "collector.db" });
        if (settings is not null)
            builder.Configuration.AddInMemoryCollection(settings);

        builder.Services.AddCollectorCore(builder.Configuration, directory);
        builder.Services.AddSingleton<Core.Security.ISecretProtector, XorSecretProtector>();
        builder.Services.AddCollectorApi(builder.Configuration);

        var app = builder.Build();
        await using (var scope = app.Services.CreateAsyncScope())
            await CollectorDatabase.InitializeAsync(scope.ServiceProvider.GetRequiredService<CollectorDbContext>());
        app.UseCollectorApi();
        await app.StartAsync();
        return new ApiHost(directory, app);
    }

    public async ValueTask DisposeAsync()
    {
        Client.Dispose();
        await App.StopAsync();
        await App.DisposeAsync();
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        try { Directory.Delete(_directory, recursive: true); } catch (IOException) { }
    }
}

public class ApiTests
{
    private static async Task<JsonElement> ReadAsync(HttpResponseMessage response) =>
        JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;

    private static async Task<int> CreateCameraAsync(HttpClient client)
    {
        var response = await client.PostAsJsonAsync("/api/cameras", new { name = "Doca P3285", host = "172.16.0.222" });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await ReadAsync(response)).GetProperty("data").GetProperty("id").GetInt32();
    }

    [Fact]
    public async Task Camera_credential_is_never_returned()
    {
        await using var host = await ApiHost.StartAsync();
        var id = await CreateCameraAsync(host.Client);

        var put = await host.Client.PutAsJsonAsync($"/api/cameras/{id}/credential", new { userName = "root", password = "Sup3r-Secreta!" });
        var list = await host.Client.GetAsync("/api/cameras");
        var putBody = await put.Content.ReadAsStringAsync();
        var listBody = await list.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.OK, put.StatusCode);
        Assert.DoesNotContain("Sup3r-Secreta!", putBody);
        Assert.DoesNotContain("Sup3r-Secreta!", listBody);
        var camera = JsonDocument.Parse(listBody).RootElement.GetProperty("data")[0];
        Assert.Equal("root", camera.GetProperty("credentialUserName").GetString());
        Assert.Equal(554, camera.GetProperty("rtspPort").GetInt32());
        Assert.False(camera.GetProperty("ignoreCertificateValidation").GetBoolean());
    }

    [Fact]
    public async Task Invalid_camera_returns_api_response_with_400()
    {
        await using var host = await ApiHost.StartAsync();
        var response = await host.Client.PostAsJsonAsync("/api/cameras", new { name = "", host = "x", rtspPort = 0 });
        var body = await ReadAsync(response);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.False(body.GetProperty("success").GetBoolean());
        Assert.False(string.IsNullOrEmpty(body.GetProperty("traceId").GetString()));
    }

    [Fact]
    public async Task Session_start_requires_explicit_retention_and_blocks_second_session()
    {
        await using var host = await ApiHost.StartAsync();
        var cameraId = await CreateCameraAsync(host.Client);

        var noRetention = await host.Client.PostAsJsonAsync("/api/sessions", new { cameraId, durationMode = "Duration", durationMinutes = 10 });
        Assert.Equal(HttpStatusCode.BadRequest, noRetention.StatusCode);

        var before = DateTime.UtcNow;
        var started = await host.Client.PostAsJsonAsync("/api/sessions",
            new { cameraId, durationMode = "Duration", durationMinutes = 10, retentionDays = 30, eventTopics = new[] { "tnsaxis:CameraApplicationPlatform/ObjectAnalytics//." } });
        Assert.Equal(HttpStatusCode.Created, started.StatusCode);
        var session = (await ReadAsync(started)).GetProperty("data");
        Assert.Equal("Running", session.GetProperty("state").GetString());
        Assert.Equal(30, session.GetProperty("retentionDays").GetInt32());
        Assert.False(session.GetProperty("options").GetProperty("allTopics").GetBoolean());
        Assert.False(session.GetProperty("options").GetProperty("includeXInternalData").GetBoolean());
        var endsAt = session.GetProperty("endsAtUtc").GetDateTime().ToUniversalTime();
        Assert.InRange(endsAt, before.AddMinutes(10).AddSeconds(-1), DateTime.UtcNow.AddMinutes(10).AddSeconds(1));
        Assert.InRange(session.GetProperty("remainingSeconds").GetInt64(), 590, 600);

        var second = await host.Client.PostAsJsonAsync("/api/sessions", new { cameraId, durationMode = "Continuous", noAutomaticDeletion = true });
        Assert.Equal(HttpStatusCode.Conflict, second.StatusCode);
        Assert.False((await ReadAsync(second)).GetProperty("success").GetBoolean());

        var id = session.GetProperty("id").GetInt32();
        var stop = await host.Client.PostAsync($"/api/sessions/{id}/stop", null);
        Assert.Equal(HttpStatusCode.Accepted, stop.StatusCode);
        Assert.NotEqual(JsonValueKind.Null, (await ReadAsync(stop)).GetProperty("data").GetProperty("stopRequestedAtUtc").ValueKind);

        var unknown = await host.Client.GetAsync("/api/sessions/999/incidents");
        Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
    }

    [Fact]
    public async Task Until_time_without_offset_is_brasilia_time()
    {
        await using var host = await ApiHost.StartAsync();
        var cameraId = await CreateCameraAsync(host.Client);
        var localTomorrow = TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow.AddDays(1), Core.Helpers.BrazilTime.SaoPaulo);
        var text = localTomorrow.ToString("dd/MM/yyyy HH:mm", System.Globalization.CultureInfo.InvariantCulture);

        var response = await host.Client.PostAsJsonAsync("/api/sessions", new { cameraId, durationMode = "UntilTime", until = text, noAutomaticDeletion = true });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var endsAt = (await ReadAsync(response)).GetProperty("data").GetProperty("endsAtUtc").GetDateTime().ToUniversalTime();
        var expected = TimeZoneInfo.ConvertTimeToUtc(new DateTime(localTomorrow.Year, localTomorrow.Month, localTomorrow.Day, localTomorrow.Hour, localTomorrow.Minute, 0), Core.Helpers.BrazilTime.SaoPaulo);
        Assert.Equal(expected, endsAt);
    }

    [Fact]
    public async Task Reducing_retention_returns_409_with_preview_until_confirmed()
    {
        await using var host = await ApiHost.StartAsync();
        var cameraId = await CreateCameraAsync(host.Client);
        var started = await host.Client.PostAsJsonAsync("/api/sessions", new { cameraId, durationMode = "Continuous", retentionDays = 30 });
        var sessionId = (await ReadAsync(started)).GetProperty("data").GetProperty("id").GetInt32();

        await using (var scope = host.App.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CollectorDbContext>();
            db.RawMessages.Add(new RawMessage
            {
                Origin = MessageOrigin.Capture, CameraId = cameraId, CaptureSessionId = sessionId, ReceivedAtUtc = DateTime.UtcNow.AddDays(-20),
                CaptureTimeKnown = true, Format = "onvif-metadata-xml", Payload = new byte[] { 1 }, PayloadSize = 1, PayloadSha256 = "x"
            });
            await db.SaveChangesAsync();
        }

        var preview = await host.Client.GetAsync($"/api/sessions/{sessionId}/retention-preview?retentionDays=7");
        var previewData = (await ReadAsync(preview)).GetProperty("data");
        Assert.True(previewData.GetProperty("isReduction").GetBoolean());
        Assert.Equal(1, previewData.GetProperty("affectedMessages").GetInt64());

        var unconfirmed = await host.Client.PutAsJsonAsync($"/api/sessions/{sessionId}/retention", new { retentionDays = 7 });
        Assert.Equal(HttpStatusCode.Conflict, unconfirmed.StatusCode);
        Assert.Equal(1, (await ReadAsync(unconfirmed)).GetProperty("data").GetProperty("affectedMessages").GetInt64());

        var confirmed = await host.Client.PutAsJsonAsync($"/api/sessions/{sessionId}/retention", new { retentionDays = 7, confirmedAffectedMessages = 1 });
        Assert.Equal(HttpStatusCode.OK, confirmed.StatusCode);
        var session = await ReadAsync(await host.Client.GetAsync($"/api/sessions/{sessionId}"));
        Assert.Equal(7, session.GetProperty("data").GetProperty("retentionDays").GetInt32());
    }

    [Fact]
    public async Task Imported_xml_can_be_queried_and_original_is_byte_identical()
    {
        await using var host = await ApiHost.StartAsync();
        var original = Samples.Read("eventsAxis2.xml");
        using var form = new MultipartFormDataContent();
        var file = new ByteArrayContent(original);
        file.Headers.ContentType = new MediaTypeHeaderValue("application/xml");
        form.Add(file, "file", "eventsAxis2.xml");

        var import = await host.Client.PostAsync("/api/imports/xml", form);
        Assert.Equal(HttpStatusCode.OK, import.StatusCode);
        var imported = (await ReadAsync(import)).GetProperty("data");
        Assert.Equal(505, imported.GetProperty("notifications").GetInt32());

        var intervals = await ReadAsync(await host.Client.GetAsync("/api/events?topic=EventInterval&pageSize=10"));
        var page = intervals.GetProperty("data");
        Assert.Equal(5, page.GetProperty("total").GetInt64());
        var items = page.GetProperty("items")[0].GetProperty("items").EnumerateArray()
            .ToDictionary(x => x.GetProperty("name").GetString()!, x => x.GetProperty("value").GetString());
        Assert.Equal("0", items["minTruck"]);
        Assert.Equal("1", items["maxTruck"]);
        Assert.Equal("1", items["averageTruck"]);

        var initialized = await ReadAsync(await host.Client.GetAsync("/api/events?operation=Initialized&pageSize=1"));
        Assert.Equal(136, initialized.GetProperty("data").GetProperty("total").GetInt64());

        var raw = await host.Client.GetAsync($"/api/events/raw/{imported.GetProperty("rawMessageId").GetInt64()}");
        Assert.Equal(HttpStatusCode.OK, raw.StatusCode);
        Assert.Equal(original, await raw.Content.ReadAsByteArrayAsync());

        var badDate = await host.Client.GetAsync("/api/events?from=31/02/2026");
        Assert.Equal(HttpStatusCode.BadRequest, badDate.StatusCode);
    }

    [Fact]
    public async Task Diagnostics_and_swagger_are_available()
    {
        await using var host = await ApiHost.StartAsync();

        var health = await host.Client.GetAsync("/api/diagnostics/health");
        Assert.Equal(HttpStatusCode.OK, health.StatusCode);
        Assert.True((await ReadAsync(health)).GetProperty("data").GetProperty("databaseOk").GetBoolean());

        var storage = await ReadAsync(await host.Client.GetAsync("/api/diagnostics/storage"));
        Assert.True(storage.GetProperty("data").GetProperty("databaseBytes").GetInt64() > 0);

        foreach (var group in new[] { "diagnostics", "cameras", "sessions", "events", "imports" })
        {
            var doc = await host.Client.GetAsync($"/swagger/{group}/swagger.json");
            Assert.True(doc.StatusCode == HttpStatusCode.OK, $"swagger {group}: {(int)doc.StatusCode}");
        }
    }

    [Fact]
    public async Task Enabled_authentication_requires_token_except_diagnostics()
    {
        await using var host = await ApiHost.StartAsync(new Dictionary<string, string?>
        {
            ["Authentication:Enabled"] = "true",
            ["Authentication:JwtSecret"] = new string('k', 48)
        });

        Assert.Equal(HttpStatusCode.Unauthorized, (await host.Client.GetAsync("/api/cameras")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await host.Client.GetAsync("/api/diagnostics/health")).StatusCode);
    }

    [Fact]
    public async Task Web_ui_is_served_without_hiding_api_routes()
    {
        await using var host = await ApiHost.StartAsync(withWebUi: true);

        Assert.Equal(HttpStatusCode.OK, (await host.Client.GetAsync("/api/cameras")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await host.Client.GetAsync("/api/diagnostics/health")).StatusCode);
        var missing = await host.Client.GetAsync("/api/naoexiste");
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        Assert.False((await ReadAsync(missing)).GetProperty("success").GetBoolean());

        var js = await host.Client.GetAsync("/assets/app.js");
        Assert.Equal(HttpStatusCode.OK, js.StatusCode);
        Assert.Equal("text/javascript", js.Content.Headers.ContentType?.MediaType);

        foreach (var route in new[] { "/", "/sessoes/3", "/eventos" })
        {
            var page = await host.Client.GetAsync(route);
            Assert.Equal(HttpStatusCode.OK, page.StatusCode);
            Assert.Contains("id=root", await page.Content.ReadAsStringAsync());
        }
    }

    [Fact]
    public async Task Tls_options_accept_only_public_certificates_and_show_fingerprint()
    {
        await using var host = await ApiHost.StartAsync();
        var id = await CreateCameraAsync(host.Client);
        using var cert = Fakes.TestCertificates.CreateServer(ip: IPAddress.Loopback);

        var withKey = await host.Client.PutAsJsonAsync($"/api/cameras/{id}/tls", new
        {
            trustedCertificatePem = cert.ExportCertificatePem() + "\n" + System.Security.Cryptography.X509Certificates.RSACertificateExtensions.GetRSAPrivateKey(cert)!.ExportPkcs8PrivateKeyPem()
        });
        Assert.Equal(HttpStatusCode.BadRequest, withKey.StatusCode);

        var garbage = await host.Client.PutAsJsonAsync($"/api/cameras/{id}/tls", new { trustedCertificatePem = "não é PEM" });
        Assert.Equal(HttpStatusCode.BadRequest, garbage.StatusCode);

        var ok = await host.Client.PutAsJsonAsync($"/api/cameras/{id}/tls", new { trustedCertificatePem = cert.ExportCertificatePem(), ignoreCertificateValidation = true });
        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        var data = (await ReadAsync(ok)).GetProperty("data");
        Assert.True(data.GetProperty("hasTrustedCertificate").GetBoolean());
        Assert.True(data.GetProperty("ignoreCertificateValidation").GetBoolean());
        Assert.Equal(Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(cert.RawData)), data.GetProperty("trustedCertificateFingerprint").GetString());

        var kept = (await ReadAsync(await host.Client.PutAsJsonAsync($"/api/cameras/{id}/tls", new { ignoreCertificateValidation = false }))).GetProperty("data");
        Assert.True(kept.GetProperty("hasTrustedCertificate").GetBoolean());
        Assert.False(kept.GetProperty("ignoreCertificateValidation").GetBoolean());

        var cleared = (await ReadAsync(await host.Client.PutAsJsonAsync($"/api/cameras/{id}/tls", new { removeTrustedCertificate = true }))).GetProperty("data");
        Assert.False(cleared.GetProperty("hasTrustedCertificate").GetBoolean());
        Assert.False(cleared.GetProperty("ignoreCertificateValidation").GetBoolean());
    }

    [Fact]
    public async Task Session_topic_filters_are_normalized_or_rejected()
    {
        await using var host = await ApiHost.StartAsync();
        var cameraId = await CreateCameraAsync(host.Client);

        var invalid = await host.Client.PostAsJsonAsync("/api/sessions",
            new { cameraId, durationMode = "Duration", durationMinutes = 10, retentionDays = 30, eventTopics = new[] { "Device/IO" } });
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);

        var ok = await host.Client.PostAsJsonAsync("/api/sessions",
            new { cameraId, durationMode = "Duration", durationMinutes = 10, retentionDays = 30, eventTopics = new[] { "tnsaxis:CameraApplicationPlatform/ObjectAnalytics//." } });
        Assert.Equal(HttpStatusCode.Created, ok.StatusCode);
        var topics = (await ReadAsync(ok)).GetProperty("data").GetProperty("options").GetProperty("eventTopics");
        Assert.Equal("axis:CameraApplicationPlatform/ObjectAnalytics//.", topics[0].GetString());

        var check = await host.Client.PostAsJsonAsync($"/api/cameras/{cameraId}/event-topics/check", new { filters = new[] { "tns1:Device//." } });
        var data = (await ReadAsync(check)).GetProperty("data");
        Assert.Equal(System.Text.Json.JsonValueKind.Null, data.GetProperty("snapshotId").ValueKind);
        Assert.Equal("onvif:Device//.", data.GetProperty("filters")[0].GetProperty("normalized").GetString());
        Assert.Equal(HttpStatusCode.NotFound, (await host.Client.GetAsync($"/api/cameras/{cameraId}/event-declarations")).StatusCode);
    }
}
