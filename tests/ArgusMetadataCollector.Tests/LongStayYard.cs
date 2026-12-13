using System.Text;
using Microsoft.Extensions.DependencyInjection;
using RMTecnologia.ArgusMetadataCollector.Core.Data;
using RMTecnologia.ArgusMetadataCollector.Core.Docks;
using RMTecnologia.ArgusMetadataCollector.Core.Models;
using RMTecnologia.ArgusMetadataCollector.Core.Models.Entities;
using RMTecnologia.ArgusMetadataCollector.Core.Services;

namespace RMTecnologia.ArgusMetadataCollector.Tests;

/// <summary>Pátio com permanências mais longas que a janela de 12 h: D01 com quedas curtas a cada 45 min e D02 sem nenhuma mudança até a saída.</summary>
internal sealed class LongStayYard : IAsyncDisposable
{
    public static readonly string[] Expected = { "D01 57600 Closed 21", "D01 1800 Closed 0", "D02 50400 Closed 0" };

    public sealed class ManualTime : TimeProvider
    {
        public DateTime Now { get; set; }
        public override DateTimeOffset GetUtcNow() => new(Now, TimeSpan.Zero);
    }

    private LongStayYard(TestDatabase db, ManualTime time) => (Db, Time) = (db, time);

    public TestDatabase Db { get; }
    public ManualTime Time { get; }
    public DateTime T0 { get; } = new(2026, 12, 11, 6, 0, 0, DateTimeKind.Utc);
    public int CameraId { get; private set; }

    public static async Task<LongStayYard> CreateAsync()
    {
        var time = new ManualTime();
        var db = await TestDatabase.CreateAsync(configure: s => s.AddSingleton<TimeProvider>(time));
        var yard = new LongStayYard(db, time);
        time.Now = yard.T0;
        await using var scope = db.Scope();
        var sp = scope.ServiceProvider;
        yard.CameraId = (await sp.GetRequiredService<ICameraService>().CreateAsync("Pátio", "127.0.0.1", 554, 443)).Id;
        await sp.GetRequiredService<IDockMappingService>().CreateAsync(yard.CameraId, "1", "D01", yard.T0.AddHours(-1), null);
        await sp.GetRequiredService<IDockMappingService>().CreateAsync(yard.CameraId, "2", "D02", yard.T0.AddHours(-1), null);

        var ctx = sp.GetRequiredService<CollectorDbContext>();
        void Add(double seconds, string scenario, string? total)
        {
            var at = yard.T0.AddSeconds(seconds);
            var e = new MetadataEvent
            {
                CameraId = yard.CameraId, ReceivedAtUtc = at, CameraTimeUtc = at, ScenarioKey = scenario,
                AnalyticsEventType = total is null ? "EventInterval" : "",
                RawMessage = new RawMessage
                {
                    CameraId = yard.CameraId, ReceivedAtUtc = at, Format = "xml", Payload = Encoding.UTF8.GetBytes("<x/>"),
                    PayloadSha256 = Guid.NewGuid().ToString("N"), ParseStatus = ParseStatus.Parsed
                }
            };
            if (total is not null)
                e.Items.Add(new MetadataEventItem { Group = MessageItemGroup.Data, Name = "total", Value = total });
            ctx.MetadataEvents.Add(e);
        }

        for (var minute = 0; minute <= 30 * 60; minute++)
        {
            Add(minute * 60, "1", null);
            Add(minute * 60, "2", null);
        }
        Add(1, "1", "0");
        Add(1, "2", "0");
        Add(600, "1", "1");
        for (var drop = 1; drop <= 21; drop++)
        {
            Add(600 + drop * 2700, "1", "0");
            Add(600 + drop * 2700 + 10, "1", "1");
        }
        Add(600 + 16 * 3600, "1", "0");
        Add(20 * 3600, "1", "1");
        Add(20 * 3600 + 1800, "1", "0");
        Add(600, "2", "1");
        Add(600 + 14 * 3600, "2", "0");
        await ctx.SaveChangesAsync();
        return yard;
    }

    public ValueTask DisposeAsync() => Db.DisposeAsync();
}
