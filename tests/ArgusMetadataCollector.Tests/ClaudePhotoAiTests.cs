using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using RMTecnologia.ArgusMetadataCollector.Core.Configuration;
using RMTecnologia.ArgusMetadataCollector.Core.Photos;
using RMTecnologia.ArgusMetadataCollector.Tests.Fakes;
using SkiaSharp;
using Xunit;

namespace RMTecnologia.ArgusMetadataCollector.Tests;

/// <summary>Cliente do Claude contra uma API simulada em 127.0.0.1: nada sai da máquina.</summary>
public class ClaudePhotoAiTests
{
    private static readonly byte[] Photo = FakeAxisHttpsCamera.Snapshot(new SKColor(240, 240, 240));

    private sealed class FakeApi : IAsyncDisposable
    {
        private WebApplication _app = null!;
        public int Status { get; set; } = 200;
        public string StopReason { get; set; } = "end_turn";
        public string Reply { get; set; } = """{"reason":"Mesma cabine.","verdict":"same_truck","confidence":"high"}""";
        public JsonDocument? Request { get; private set; }
        public string? Key { get; private set; }

        public static async Task<FakeApi> StartAsync()
        {
            var api = new FakeApi();
            var builder = WebApplication.CreateSlimBuilder();
            builder.Logging.ClearProviders();
            builder.WebHost.ConfigureKestrel(k => k.Listen(IPAddress.Loopback, 0));
            api._app = builder.Build();
            api._app.MapPost("/v1/messages", async (HttpContext context) =>
            {
                api.Key = context.Request.Headers.Authorization;
                api.Request = await JsonDocument.ParseAsync(context.Request.Body);
                if (api.Status != 200)
                    return Results.Json(new { type = "error", error = new { type = "error", message = "recusado" } }, statusCode: api.Status);
                return Results.Json(new
                {
                    id = "msg_1", type = "message", role = "assistant", model = "claude-opus-5-6", stop_reason = api.StopReason, stop_sequence = (string?)null,
                    content = new object[] { new { type = "thinking", thinking = "", signature = "x" }, new { type = "text", text = api.Reply } },
                    usage = new { input_tokens = 900, output_tokens = 60 },
                });
            });
            api._app.MapGet("/v1/models/{id}", (string id) => api.Status != 200
                ? Results.Json(new { type = "error", error = new { type = "error", message = "recusado" } }, statusCode: api.Status)
                : Results.Json(new { id, type = "model", display_name = id, created_at = "2026-12-01T00:00:00Z" }));
            await api._app.StartAsync();
            return api;
        }

        public ClaudePhotoAi Client(int timeout = 20) =>
            new(Options.Create(new StayPhotoSettings { AiTimeoutSeconds = timeout }), NullLogger<ClaudePhotoAi>.Instance) { BaseUrl = _app.Urls.First() };

        public ValueTask DisposeAsync() => _app.DisposeAsync();
    }

    [Fact]
    public async Task Sends_only_the_bay_crop_and_reads_the_answer()
    {
        await using var api = await FakeApi.StartAsync();
        var region = new PhotoRegion(0.5, 0.2, 0.25, 0.7);
        var answer = await api.Client().CompareAsync("chave", Photo, Photo, region);
        Assert.Equal(new PhotoAiAnswer(PhotoAiVerdict.SameTruck, "Mesma cabine."), answer);
        Assert.Equal("Bearer chave", api.Key);

        var root = api.Request!.RootElement;
        Assert.Equal("claude-opus-5-6", root.GetProperty("model").GetString());
        Assert.Equal("json_schema", root.GetProperty("output_config").GetProperty("format").GetProperty("type").GetString());
        Assert.False(root.TryGetProperty("temperature", out _));
        var images = root.GetProperty("messages")[0].GetProperty("content").EnumerateArray().Where(c => c.GetProperty("type").GetString() == "image").ToList();
        Assert.Equal(2, images.Count);
        using var full = SKBitmap.Decode(Photo);
        using var sent = SKBitmap.Decode(images[0].GetProperty("source").GetProperty("data").GetBytesFromBase64());
        Assert.InRange(sent.Width, (int)(full.Width * 0.33), (int)(full.Width * 0.36));
    }

    [Theory]
    [InlineData("""{"reason":"r","verdict":"same_truck","confidence":"low"}""", PhotoAiVerdict.Uncertain)]
    [InlineData("""{"reason":"r","verdict":"empty_bay","confidence":"high"}""", PhotoAiVerdict.EmptyBay)]
    [InlineData("""{"reason":"r","verdict":"different_truck","confidence":"high"}""", PhotoAiVerdict.DifferentTruck)]
    [InlineData("texto solto", PhotoAiVerdict.Uncertain)]
    [InlineData("""{"verdict":"same_truck"}""", PhotoAiVerdict.Uncertain)]
    public void Only_a_confident_answer_counts(string json, PhotoAiVerdict expected) => Assert.Equal(expected, ClaudePhotoAi.Read(json).Verdict);

    [Fact]
    public async Task Asks_about_a_single_photo_whether_a_truck_is_in_the_bay()
    {
        await using var api = await FakeApi.StartAsync();
        api.Reply = """{"reason":"Só uma empilhadeira na vaga.","verdict":"empty_bay","confidence":"high"}""";
        var answer = await api.Client().CheckBayAsync("chave", Photo, new PhotoRegion(0.5, 0.2, 0.25, 0.7));
        Assert.Equal(new PhotoAiAnswer(PhotoAiVerdict.EmptyBay, "Só uma empilhadeira na vaga."), answer);
        var root = api.Request!.RootElement;
        Assert.Single(root.GetProperty("messages")[0].GetProperty("content").EnumerateArray().Where(c => c.GetProperty("type").GetString() == "image"));
        var verdicts = root.GetProperty("output_config").GetProperty("format").GetProperty("schema").GetProperty("properties").GetProperty("verdict")
            .GetProperty("enum").EnumerateArray().Select(v => v.GetString());
        Assert.Equal(new[] { "truck", "empty_bay", "uncertain" }, verdicts);
        Assert.Contains("Empilhadeiras", root.GetProperty("system").ToString());
        Assert.NotNull((await api.Client().CheckBayAsync("chave", new byte[] { 1, 2, 3 }, PhotoRegion.Default)).Error);
    }

    [Theory]
    [InlineData("""{"reason":"r","verdict":"truck","confidence":"high"}""", PhotoAiVerdict.TruckInBay)]
    [InlineData("""{"reason":"r","verdict":"empty_bay","confidence":"high"}""", PhotoAiVerdict.EmptyBay)]
    [InlineData("""{"reason":"r","verdict":"empty_bay","confidence":"low"}""", PhotoAiVerdict.Uncertain)]
    [InlineData("""{"reason":"r","verdict":"same_truck","confidence":"high"}""", PhotoAiVerdict.Uncertain)]
    public void Only_a_confident_answer_about_the_bay_counts(string json, PhotoAiVerdict expected) => Assert.Equal(expected, ClaudePhotoAi.ReadBay(json).Verdict);

    [Theory]
    [InlineData(401, "recusada")]
    [InlineData(429, "Limite de uso")]
    [InlineData(500, "HTTP 500")]
    public async Task Failures_become_uncertain_with_a_clear_message(int status, string expected)
    {
        await using var api = await FakeApi.StartAsync();
        api.Status = status;
        var answer = await api.Client().CompareAsync("chave-secreta", Photo, Photo, PhotoRegion.Default);
        Assert.Equal(PhotoAiVerdict.Uncertain, answer.Verdict);
        Assert.Contains(expected, answer.Error);
        Assert.DoesNotContain("chave-secreta", answer.Error);
    }

    [Fact]
    public async Task Refusals_bad_photos_and_the_key_check()
    {
        await using var api = await FakeApi.StartAsync();
        Assert.Null(await api.Client().CheckKeyAsync("chave"));
        api.StopReason = "refusal";
        Assert.Contains("refusal", (await api.Client().CompareAsync("chave", Photo, Photo, PhotoRegion.Default)).Error);
        Assert.NotNull((await api.Client().CompareAsync("chave", new byte[] { 1, 2, 3 }, Photo, PhotoRegion.Default)).Error);
        api.Status = 401;
        Assert.Contains("recusada", await api.Client().CheckKeyAsync("chave"));
    }
}
