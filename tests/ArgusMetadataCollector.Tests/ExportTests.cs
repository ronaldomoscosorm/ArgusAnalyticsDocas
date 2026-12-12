using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using RMTecnologia.ArgusMetadataCollector.Core.Export;
using Xunit;

namespace RMTecnologia.ArgusMetadataCollector.Tests;

public class ExportTests
{
    private static async Task<(ApiHost Host, byte[] Original)> StartWithImportAsync()
    {
        var host = await ApiHost.StartAsync();
        var original = Samples.Read("eventsAxis2.xml");
        using var form = new MultipartFormDataContent();
        var file = new ByteArrayContent(original);
        file.Headers.ContentType = new MediaTypeHeaderValue("application/xml");
        form.Add(file, "file", "eventsAxis2.xml");
        Assert.Equal(HttpStatusCode.OK, (await host.Client.PostAsync("/api/imports/xml", form)).StatusCode);
        return (host, original);
    }

    [Theory]
    [InlineData("=1+1", "'=1+1")]
    [InlineData("+55", "'+55")]
    [InlineData("-3", "'-3")]
    [InlineData("@SUM(A1)", "'@SUM(A1)")]
    [InlineData("a;b", "\"a;b\"")]
    [InlineData("diz \"oi\"", "\"diz \"\"oi\"\"\"")]
    [InlineData("tns1:RuleEngine/x", "tns1:RuleEngine/x")]
    [InlineData(null, "")]
    public void Csv_fields_are_quoted_and_formulas_neutralized(string? value, string expected) =>
        Assert.Equal(expected, ExportService.CsvField(value));

    [Fact]
    public async Task Jsonl_has_one_line_per_event_with_original_values()
    {
        var (host, _) = await StartWithImportAsync();
        await using var _h = host;

        var response = await host.Client.GetAsync("/api/events/export/jsonl?topic=EventInterval");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("5", response.Headers.GetValues("X-Export-Records").Single());
        Assert.StartsWith("attachment; filename=\"eventos-", response.Content.Headers.ContentDisposition!.ToString());

        var lines = (await response.Content.ReadAsStringAsync()).Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(5, lines.Length);
        using var first = JsonDocument.Parse(lines[0]);
        var root = first.RootElement;
        Assert.Equal("Absent", root.GetProperty("operation").GetString());
        Assert.Equal(JsonValueKind.Null, root.GetProperty("operationRaw").ValueKind);
        Assert.Matches(@"^2026-12-07T21:05:00\.06787\dZ$", root.GetProperty("cameraTimeRaw").GetString());
        var data = root.GetProperty("data").EnumerateArray().ToDictionary(x => x.GetProperty("name").GetString()!, x => x.GetProperty("value").GetString());
        Assert.Equal("2026-12-07T18:04:00.000-0300", data["start"]);
        Assert.Equal("1", data["maxTruck"]);
    }

    [Fact]
    public async Task Full_jsonl_and_csv_counts_match_summary()
    {
        var (host, _) = await StartWithImportAsync();
        await using var _h = host;

        var summary = JsonDocument.Parse(await host.Client.GetStringAsync("/api/events/export/summary")).RootElement.GetProperty("data");
        Assert.Equal(505, summary.GetProperty("events").GetInt64());
        Assert.Equal(1, summary.GetProperty("rawMessages").GetInt64());
        Assert.False(summary.GetProperty("rawSelectedByEvents").GetBoolean());

        var jsonl = await host.Client.GetStringAsync("/api/events/export/jsonl");
        Assert.Equal(505, jsonl.Split('\n', StringSplitOptions.RemoveEmptyEntries).Length);

        var csvBytes = await host.Client.GetByteArrayAsync("/api/events/export/csv");
        Assert.Equal(new byte[] { 0xEF, 0xBB, 0xBF }, csvBytes[..3]);
        var csv = Encoding.UTF8.GetString(csvBytes, 3, csvBytes.Length - 3);
        var rows = csv.Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
        Assert.StartsWith("event_id;raw_message_id;", rows[0]);
        Assert.Equal(506, rows.Length);
    }

    [Fact]
    public async Task Raw_zip_contains_byte_identical_message_and_manifest()
    {
        var (host, original) = await StartWithImportAsync();
        await using var _h = host;

        var response = await host.Client.GetAsync("/api/events/export/raw-zip?topic=EventInterval");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("1", response.Headers.GetValues("X-Export-Records").Single());

        using var zip = new ZipArchive(new MemoryStream(await response.Content.ReadAsByteArrayAsync()));
        var message = zip.Entries.Single(e => e.FullName.StartsWith("messages/"));
        using var buffer = new MemoryStream();
        await using (var s = message.Open())
            await s.CopyToAsync(buffer);
        Assert.Equal(original, buffer.ToArray());

        await using var manifestStream = zip.GetEntry("manifest.json")!.Open();
        using var manifest = await JsonDocument.ParseAsync(manifestStream);
        var entry = manifest.RootElement.GetProperty("entries")[0];
        Assert.Equal(Convert.ToHexString(SHA256.HashData(original)).ToLowerInvariant(), entry.GetProperty("sha256").GetString()!.ToLowerInvariant());
        Assert.Equal(505, entry.GetProperty("eventsInMessage").GetInt32());
        Assert.Equal(5, entry.GetProperty("matchingEvents").GetInt32());
    }

    [Fact]
    public async Task Invalid_format_or_filter_returns_400()
    {
        await using var host = await ApiHost.StartAsync();
        Assert.Equal(HttpStatusCode.BadRequest, (await host.Client.GetAsync("/api/events/export/xlsx")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await host.Client.GetAsync("/api/events/export/csv?from=31/02/2026")).StatusCode);
        var empty = await host.Client.GetAsync("/api/events/export/csv");
        Assert.Equal("0", empty.Headers.GetValues("X-Export-Records").Single());
    }
}
