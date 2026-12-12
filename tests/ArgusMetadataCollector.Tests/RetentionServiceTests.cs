using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using RMTecnologia.ArgusMetadataCollector.Core.Data;
using RMTecnologia.ArgusMetadataCollector.Core.Models;
using RMTecnologia.ArgusMetadataCollector.Core.Models.Entities;
using RMTecnologia.ArgusMetadataCollector.Core.Retention;
using RMTecnologia.ArgusMetadataCollector.Core.Services;
using Xunit;

namespace RMTecnologia.ArgusMetadataCollector.Tests;

public class RetentionServiceTests
{
    private static readonly byte[] Doc = Encoding.UTF8.GetBytes(Samples.Stream(
        Samples.Notification("tnsaxis:CameraApplicationPlatform/ObjectAnalytics/Device1Scenario2Threshold",
            "UtcTime=\"2026-12-07T21:04:53Z\" PropertyOperation=\"Changed\"",
            "<tt:Source/><tt:Data><tt:SimpleItem Name=\"active\" Value=\"1\"/></tt:Data>"),
        Samples.Notification("tnsaxis:CameraApplicationPlatform/ObjectAnalytics/Device1Scenario3Threshold",
            "UtcTime=\"2026-12-07T21:04:54Z\" PropertyOperation=\"Changed\"",
            "<tt:Source/><tt:Data><tt:SimpleItem Name=\"active\" Value=\"0\"/></tt:Data>")));

    private static async Task<int> CreateSessionAsync(CollectorDbContext db, int? retentionDays)
    {
        var camera = await db.Cameras.FirstOrDefaultAsync() ?? db.Cameras.Add(new Camera { Name = "Doca", Host = "127.0.0.1", CreatedAtUtc = DateTime.UtcNow }).Entity;
        var session = new CaptureSession
        {
            Camera = camera,
            Profile = "Operacional",
            DurationMode = CaptureDurationMode.Duration,
            CreatedAtUtc = DateTime.UtcNow.AddDays(-500),
            RetentionDays = retentionDays,
            State = CaptureSessionState.Completed
        };
        db.CaptureSessions.Add(session);
        await db.SaveChangesAsync();
        return session.Id;
    }

    private static async Task<long> AddMessageAsync(IServiceProvider sp, int? sessionId, DateTime receivedAtUtc, MessageOrigin origin = MessageOrigin.Capture)
    {
        var db = sp.GetRequiredService<CollectorDbContext>();
        var message = new RawMessage
        {
            Origin = origin,
            CameraId = sessionId is null ? null : (await db.Cameras.FirstAsync()).Id,
            CaptureSessionId = sessionId,
            ReceivedAtUtc = receivedAtUtc,
            CaptureTimeKnown = origin == MessageOrigin.Capture,
            Format = "onvif-metadata-xml",
            Payload = Doc,
            PayloadSize = Doc.Length,
            PayloadSha256 = Guid.NewGuid().ToString("N")
        };
        db.RawMessages.Add(message);
        await db.SaveChangesAsync();
        await sp.GetRequiredService<IMessageProcessingService>().ProcessAsync(message.Id);
        return message.Id;
    }

    [Fact]
    public async Task Purge_removes_only_expired_messages_of_sessions_with_retention()
    {
        await using var database = await TestDatabase.CreateAsync(new Dictionary<string, string?> { ["Retention:BatchSize"] = "1" });
        await using var scope = database.Scope();
        var sp = scope.ServiceProvider;
        var db = sp.GetRequiredService<CollectorDbContext>();
        var now = DateTime.UtcNow;

        var retained = await CreateSessionAsync(db, 30);
        var forever = await CreateSessionAsync(db, null);
        var expired1 = await AddMessageAsync(sp, retained, now.AddDays(-40));
        var expired2 = await AddMessageAsync(sp, retained, now.AddDays(-31));
        var recent = await AddMessageAsync(sp, retained, now.AddDays(-29));
        var old = await AddMessageAsync(sp, forever, now.AddDays(-400));
        var imported = await AddMessageAsync(sp, null, now.AddDays(-400), MessageOrigin.Import);

        var result = await sp.GetRequiredService<IRetentionService>().PurgeExpiredAsync();

        Assert.Null(result.Error);
        Assert.Equal(2, result.MessagesDeleted);
        Assert.Equal(4, result.EventsDeleted);
        Assert.Equal(2L * Doc.Length, result.BytesDeleted);

        db.ChangeTracker.Clear();
        var remaining = await db.RawMessages.Select(x => x.Id).OrderBy(x => x).ToListAsync();
        Assert.Equal(new[] { recent, old, imported }.Order(), remaining);
        Assert.False(await db.MetadataEvents.AnyAsync(x => x.RawMessageId == expired1 || x.RawMessageId == expired2));
        Assert.Equal(6, await db.MetadataEvents.CountAsync());
        Assert.Equal(6, await db.MetadataEventItems.CountAsync());

        var storage = await sp.GetRequiredService<IRetentionService>().GetStorageStatusAsync();
        Assert.Equal(3, storage.RawMessages);
        Assert.Equal(6, storage.MetadataEvents);
        Assert.True(storage.DatabaseBytes > 0);
        Assert.Same(result, storage.LastRetentionRun);
    }

    [Fact]
    public async Task Reducing_retention_requires_confirmation_matching_the_preview()
    {
        await using var database = await TestDatabase.CreateAsync();
        await using var scope = database.Scope();
        var sp = scope.ServiceProvider;
        var db = sp.GetRequiredService<CollectorDbContext>();
        var retention = sp.GetRequiredService<IRetentionService>();

        var session = await CreateSessionAsync(db, 30);
        await AddMessageAsync(sp, session, DateTime.UtcNow.AddDays(-20));
        await AddMessageAsync(sp, session, DateTime.UtcNow.AddDays(-1));

        var preview = await retention.PreviewAsync(session, 10);
        Assert.True(preview.IsReduction);
        Assert.Equal(1, preview.AffectedMessages);
        Assert.Equal(2, preview.AffectedEvents);

        await Assert.ThrowsAsync<Core.BusinessRuleException>(() => retention.ChangeRetentionAsync(session, 10, null));
        await Assert.ThrowsAsync<Core.BusinessRuleException>(() => retention.ChangeRetentionAsync(session, 10, 0));
        await retention.ChangeRetentionAsync(session, 10, preview.AffectedMessages);

        var extended = await retention.ChangeRetentionAsync(session, 60, null);
        Assert.False(extended.IsReduction);
        var forever = await retention.ChangeRetentionAsync(session, null, null);
        Assert.False(forever.IsReduction);
        Assert.Equal(0, forever.AffectedMessages);

        db.ChangeTracker.Clear();
        Assert.Null((await db.CaptureSessions.SingleAsync(x => x.Id == session)).RetentionDays);
        Assert.Equal(2, await db.RawMessages.CountAsync());
        await Assert.ThrowsAsync<ArgumentException>(() => retention.PreviewAsync(session, 0));
    }
}
