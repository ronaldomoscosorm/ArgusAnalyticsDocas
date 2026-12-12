using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using RMTecnologia.ArgusMetadataCollector.Core;
using RMTecnologia.ArgusMetadataCollector.Core.Docks;
using RMTecnologia.ArgusMetadataCollector.Core.Services;
using Xunit;

namespace RMTecnologia.ArgusMetadataCollector.Tests;

public class DockMappingTests
{
    private static readonly DateTime T0 = new(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc);

    private static async Task<(TestDatabase Db, IDockMappingService Docks, AsyncServiceScope Scope, int CameraId)> SetupAsync()
    {
        var db = await TestDatabase.CreateAsync();
        var scope = db.Scope();
        var camera = await scope.ServiceProvider.GetRequiredService<ICameraService>().CreateAsync("Doca", "127.0.0.1", 554, 443);
        return (db, scope.ServiceProvider.GetRequiredService<IDockMappingService>(), scope, camera.Id);
    }

    [Theory]
    [InlineData("ANY")]
    [InlineData("any")]
    [InlineData("0")]
    [InlineData("01")]
    [InlineData("Scenario1")]
    public async Task Aggregate_and_invalid_scenarios_cannot_be_mapped(string scenario)
    {
        var (db, docks, scope, cameraId) = await SetupAsync();
        await using var _db = db;
        await using var _scope = scope;
        await Assert.ThrowsAsync<ArgumentException>(() => docks.CreateAsync(cameraId, scenario, "D01", T0, null));
    }

    [Fact]
    public async Task Overlapping_periods_are_rejected_and_replacement_keeps_history()
    {
        var (db, docks, scope, cameraId) = await SetupAsync();
        await using var _db = db;
        await using var _scope = scope;

        var first = await docks.CreateAsync(cameraId, "1", "D03", T0, null);
        await Assert.ThrowsAsync<BusinessRuleException>(() => docks.CreateAsync(cameraId, "1", "D04", T0.AddDays(5), null));
        await Assert.ThrowsAsync<BusinessRuleException>(() => docks.CreateAsync(cameraId, "1", "D04", T0.AddDays(-5), T0.AddDays(1)));

        await docks.EndAsync(first.Id, T0.AddDays(10));
        await Assert.ThrowsAsync<BusinessRuleException>(() => docks.EndAsync(first.Id, T0.AddDays(11)));
        await docks.CreateAsync(cameraId, "1", "D04", T0.AddDays(10), null);
        await docks.CreateAsync(cameraId, "1", "D02", T0.AddDays(-10), T0);

        var resolver = await docks.CreateResolverAsync(new[] { cameraId });
        Assert.Equal("D02", resolver.Resolve(cameraId, "1", T0.AddSeconds(-1)));
        Assert.Equal("D03", resolver.Resolve(cameraId, "1", T0));
        Assert.Equal("D03", resolver.Resolve(cameraId, "1", T0.AddDays(10).AddTicks(-1)));
        Assert.Equal("D04", resolver.Resolve(cameraId, "1", T0.AddDays(10)));
        Assert.Null(resolver.Resolve(cameraId, "2", T0.AddDays(1)));
        Assert.Null(resolver.Resolve(cameraId, "ANY", T0.AddDays(1)));
        Assert.Null(resolver.Resolve(cameraId, "1", T0.AddDays(-11)));
        Assert.Equal(3, (await docks.ListAsync(cameraId)).Count);
    }

    [Fact]
    public async Task Events_and_exports_show_dock_only_for_mapped_scenario_at_event_time()
    {
        await using var host = await ApiHost.StartAsync();
        var camera = await host.Client.PostAsJsonAsync("/api/cameras", new { name = "Doca P3285", host = "172.16.0.222" });
        var cameraId = (await JsonDocument.ParseAsync(await camera.Content.ReadAsStreamAsync())).RootElement.GetProperty("data").GetProperty("id").GetInt32();

        using var form = new MultipartFormDataContent();
        var file = new ByteArrayContent(Samples.Read("eventsAxis2.xml"));
        file.Headers.ContentType = new MediaTypeHeaderValue("application/xml");
        form.Add(file, "file", "eventsAxis2.xml");
        form.Add(new StringContent(cameraId.ToString()), "cameraId");
        Assert.Equal(HttpStatusCode.OK, (await host.Client.PostAsync("/api/imports/xml", form)).StatusCode);

        var any = await host.Client.PostAsJsonAsync("/api/dock-mappings", new { cameraId, scenarioKey = "ANY", dockCode = "D01", validFrom = "01/12/2026" });
        Assert.Equal(HttpStatusCode.BadRequest, any.StatusCode);
        var created = await host.Client.PostAsJsonAsync("/api/dock-mappings", new { cameraId, scenarioKey = "1", dockCode = "D03", validFrom = "01/12/2026" });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var conflict = await host.Client.PostAsJsonAsync("/api/dock-mappings", new { cameraId, scenarioKey = "1", dockCode = "D05", validFrom = "02/12/2026" });
        Assert.Equal(HttpStatusCode.Conflict, conflict.StatusCode);

        var page = JsonDocument.Parse(await host.Client.GetStringAsync("/api/events?topic=EventInterval&pageSize=10")).RootElement.GetProperty("data").GetProperty("items");
        foreach (var e in page.EnumerateArray())
        {
            var expected = e.GetProperty("scenarioKey").GetString() == "1" ? "D03" : null;
            Assert.Equal(expected, e.GetProperty("dockCode").GetString());
        }

        var jsonl = (await host.Client.GetStringAsync("/api/events/export/jsonl?scenario=1&topic=EventInterval")).Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal("D03", JsonDocument.Parse(jsonl.Single()).RootElement.GetProperty("dockCode").GetString());
        var csv = (await host.Client.GetStringAsync("/api/events/export/csv?scenario=ANY")).Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
        var header = csv[0].TrimStart('﻿').Split(';');
        Assert.Equal(string.Empty, csv[1].Split(';')[Array.IndexOf(header, "dock_code")]);

        var scenarios = JsonDocument.Parse(await host.Client.GetStringAsync($"/api/cameras/{cameraId}/scenarios")).RootElement.GetProperty("data");
        var keys = scenarios.EnumerateArray().Select(s => s.GetProperty("scenarioKey").GetString()).ToList();
        Assert.Equal(new[] { "1", "2", "3", "4", "5", "ANY" }, keys);
        Assert.False(scenarios.EnumerateArray().Last().GetProperty("mappable").GetBoolean());
        Assert.Equal("D03", scenarios[0].GetProperty("currentDockCode").GetString());
    }
}
