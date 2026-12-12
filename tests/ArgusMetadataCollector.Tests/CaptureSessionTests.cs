using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using RMTecnologia.ArgusMetadataCollector.Core.Capture;
using RMTecnologia.ArgusMetadataCollector.Core.Data;
using RMTecnologia.ArgusMetadataCollector.Core.Models;
using RMTecnologia.ArgusMetadataCollector.Core.Models.Entities;
using RMTecnologia.ArgusMetadataCollector.Core.Security;
using RMTecnologia.ArgusMetadataCollector.Core.Services;
using RMTecnologia.ArgusMetadataCollector.Tests.Fakes;
using Xunit;

namespace RMTecnologia.ArgusMetadataCollector.Tests;

public class CaptureSessionTests
{
    private static readonly Dictionary<string, string?> FastCapture = new()
    {
        ["Capture:InitialReconnectDelayMs"] = "100",
        ["Capture:MaxReconnectDelayMs"] = "300",
        ["Capture:CounterFlushMs"] = "100",
        ["Capture:SupervisorPollMs"] = "100",
        ["Capture:KeepAliveSeconds"] = "1",
        ["Capture:ConnectTimeoutSeconds"] = "2",
        ["Capture:ResponseTimeoutSeconds"] = "2"
    };

    private static byte[] Doc(string topic, string operation, string data) =>
        Encoding.UTF8.GetBytes(Samples.Stream(Samples.Notification(topic,
            $"UtcTime=\"2026-12-07T21:04:53Z\"{(operation.Length > 0 ? $" PropertyOperation=\"{operation}\"" : "")}",
            $"<tt:Source/><tt:Data>{data}</tt:Data>")));

    private static readonly byte[] InitializedDoc = Doc("tnsaxis:CameraApplicationPlatform/ObjectAnalytics/Device1Scenario2Threshold",
        "Initialized", "<tt:SimpleItem Name=\"triggerTime\" Value=\"\"/><tt:SimpleItem Name=\"active\" Value=\"0\"/>");

    private static readonly byte[] XInternalDoc = Doc(CaptureOptions.XInternalDataTopic, "",
        $"<tt:SimpleItem Name=\"svgframe\" Value=\"{new string('s', 3000)}\"/>");

    private static readonly byte[] ChangedDoc = Doc("tnsaxis:CameraApplicationPlatform/ObjectAnalytics/Device1Scenario2Threshold",
        "Changed", "<tt:SimpleItem Name=\"active\" Value=\"1\"/>");

    private static async Task<int> CreateCameraAsync(IServiceProvider sp, int port, string password = "s3cret")
    {
        var camera = await sp.GetRequiredService<ICameraService>().CreateAsync("Doca", "127.0.0.1", port, 443);
        await sp.GetRequiredService<ICredentialStore>().SetAsync(camera.Id, "root", password);
        return camera.Id;
    }

    private static async Task<CaptureSession> RunToEndAsync(TestDatabase database, int sessionId, Action<CaptureRunner>? whileRunning = null, int timeoutMs = 15000)
    {
        var runner = database.Provider.GetRequiredService<ICaptureRunnerFactory>().Create(sessionId);
        using var shutdown = new CancellationTokenSource(timeoutMs);
        var task = runner.RunAsync(shutdown.Token);
        whileRunning?.Invoke(runner);
        await task;

        await using var scope = database.Scope();
        return await scope.ServiceProvider.GetRequiredService<CollectorDbContext>().CaptureSessions.AsNoTracking().SingleAsync(x => x.Id == sessionId);
    }

    [Fact]
    public async Task Credentials_are_not_stored_in_plain_text()
    {
        await using var database = await TestDatabase.CreateAsync();
        await using var scope = database.Scope();
        var id = await CreateCameraAsync(scope.ServiceProvider, 554, "minhaSenha");
        var db = scope.ServiceProvider.GetRequiredService<CollectorDbContext>();

        var stored = await db.CameraCredentials.AsNoTracking().SingleAsync();
        var value = await scope.ServiceProvider.GetRequiredService<ICredentialStore>().GetAsync(id);

        Assert.DoesNotContain("minhaSenha", Encoding.UTF8.GetString(stored.ProtectedSecret));
        Assert.Equal("minhaSenha", value!.Password);
        Assert.DoesNotContain("minhaSenha", value.ToString());
    }

    [Fact]
    public async Task Start_sets_absolute_deadline_and_blocks_second_session_on_same_camera()
    {
        await using var database = await TestDatabase.CreateAsync();
        await using var scope = database.Scope();
        var cameraId = await CreateCameraAsync(scope.ServiceProvider, 554);
        var sessions = scope.ServiceProvider.GetRequiredService<ICaptureSessionService>();

        var before = DateTime.UtcNow;
        var session = await sessions.StartAsync(new StartCaptureRequest
        {
            CameraId = cameraId, DurationMode = CaptureDurationMode.Duration, Duration = TimeSpan.FromMinutes(10), RetentionDays = 30
        });

        Assert.Equal(CaptureSessionState.Running, session.State);
        Assert.InRange(session.EndsAtUtc!.Value - session.StartedAtUtc!.Value, TimeSpan.FromMinutes(10), TimeSpan.FromMinutes(10));
        Assert.True(session.StartedAtUtc >= before.AddSeconds(-1));
        await Assert.ThrowsAsync<Core.BusinessRuleException>(() => sessions.StartAsync(new StartCaptureRequest
        {
            CameraId = cameraId, DurationMode = CaptureDurationMode.Continuous
        }));
        await Assert.ThrowsAsync<ArgumentException>(() => sessions.StartAsync(new StartCaptureRequest
        {
            CameraId = cameraId, DurationMode = CaptureDurationMode.UntilTime, UntilUtc = DateTime.UtcNow.AddMinutes(-1)
        }));
    }

    [Fact]
    public async Task Restart_after_deadline_marks_interrupted_and_records_gap()
    {
        await using var database = await TestDatabase.CreateAsync();
        await using var scope = database.Scope();
        var cameraId = await CreateCameraAsync(scope.ServiceProvider, 554);
        var db = scope.ServiceProvider.GetRequiredService<CollectorDbContext>();
        var now = DateTime.UtcNow;

        var expired = new CaptureSession
        {
            CameraId = cameraId, Profile = "Operacional", DurationMode = CaptureDurationMode.Duration, State = CaptureSessionState.Running,
            CreatedAtUtc = now.AddHours(-2), StartedAtUtc = now.AddHours(-2), EndsAtUtc = now.AddHours(-1)
        };
        var camera2 = await scope.ServiceProvider.GetRequiredService<ICameraService>().CreateAsync("Doca2", "127.0.0.1", 554, 443);
        var ongoing = new CaptureSession
        {
            CameraId = camera2.Id, Profile = "Operacional", DurationMode = CaptureDurationMode.Duration, State = CaptureSessionState.Running,
            CreatedAtUtc = now.AddMinutes(-5), StartedAtUtc = now.AddMinutes(-5), EndsAtUtc = now.AddHours(1)
        };
        db.CaptureSessions.AddRange(expired, ongoing);
        await db.SaveChangesAsync();
        db.ConnectionSegments.Add(new ConnectionSegment { CaptureSessionId = expired.Id, ConnectedAtUtc = now.AddHours(-2), LastVerifiedAtUtc = now.AddMinutes(-90) });
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();

        var interrupted = await scope.ServiceProvider.GetRequiredService<ICaptureSessionService>().RecoverAfterRestartAsync();

        Assert.Equal(1, interrupted);
        var e = await db.CaptureSessions.AsNoTracking().SingleAsync(x => x.Id == expired.Id);
        Assert.Equal(CaptureSessionState.Interrupted, e.State);
        Assert.Equal(CaptureSessionState.Running, (await db.CaptureSessions.AsNoTracking().SingleAsync(x => x.Id == ongoing.Id)).State);
        var segment = await db.ConnectionSegments.AsNoTracking().SingleAsync();
        Assert.Equal(now.AddMinutes(-90), segment.DisconnectedAtUtc!.Value, TimeSpan.FromMilliseconds(1));
        var gap = await db.CaptureIncidents.AsNoTracking().SingleAsync(x => x.CaptureSessionId == expired.Id);
        Assert.Equal(CaptureIncidentType.ServiceRestart, gap.Type);
        Assert.Equal(now.AddMinutes(-90), gap.StartedAtUtc, TimeSpan.FromMilliseconds(1));
    }

    [Fact]
    public async Task Runner_reconnects_without_extending_deadline_and_completes()
    {
        await using var server = new FakeRtspServer
        {
            DocumentsFor = _ => new[] { InitializedDoc, XInternalDoc, ChangedDoc },
            DropFirstConnections = 1
        };
        await using var database = await TestDatabase.CreateAsync(FastCapture);
        int sessionId;
        DateTime endsAt;
        await using (var scope = database.Scope())
        {
            var cameraId = await CreateCameraAsync(scope.ServiceProvider, server.Port);
            var session = await scope.ServiceProvider.GetRequiredService<ICaptureSessionService>().StartAsync(new StartCaptureRequest
            {
                CameraId = cameraId, DurationMode = CaptureDurationMode.Duration, Duration = TimeSpan.FromSeconds(3), RetentionDays = 30
            });
            sessionId = session.Id;
            endsAt = session.EndsAtUtc!.Value;
        }

        var final = await RunToEndAsync(database, sessionId);

        await using var check = database.Scope();
        var db = check.ServiceProvider.GetRequiredService<CollectorDbContext>();
        Assert.Equal(CaptureSessionState.Completed, final.State);
        Assert.Equal(endsAt, final.EndsAtUtc);
        Assert.True(final.FinishedAtUtc >= endsAt);
        Assert.Equal(1, final.Reconnections);
        Assert.Equal(6, final.MessagesReceived);
        Assert.Equal(4, final.MessagesPersisted);
        Assert.Equal(2, final.MessagesExcluded);
        Assert.Equal(0, final.MessagesLost);
        Assert.Equal(CaptureHealth.Healthy, final.Health);

        var segments = await db.ConnectionSegments.AsNoTracking().Where(x => x.CaptureSessionId == sessionId).OrderBy(x => x.Id).ToListAsync();
        Assert.Equal(2, segments.Count);
        Assert.All(segments, s => Assert.NotNull(s.DisconnectedAtUtc));
        Assert.Equal("Prazo final atingido.", segments[1].DisconnectReason);

        var initialized = await db.MetadataEvents.AsNoTracking()
            .Where(x => x.CaptureSessionId == sessionId && x.Operation == PropertyOperation.Initialized)
            .Select(x => x.RawMessage!.ConnectionSegmentId).ToListAsync();
        Assert.Equal(segments.Select(s => (long?)s.Id), initialized.OrderBy(x => x));

        Assert.Equal(0, await db.MetadataEvents.CountAsync(x => x.Topic == CaptureOptions.XInternalDataTopic));
        var raws = await db.RawMessages.AsNoTracking().Where(x => x.CaptureSessionId == sessionId).ToListAsync();
        Assert.All(raws, r => Assert.True(r.CaptureTimeKnown && r.Origin == MessageOrigin.Capture && r.ParseStatus == ParseStatus.Parsed));
        Assert.Contains(raws, r => r.Payload.SequenceEqual(ChangedDoc));

        var incident = await db.CaptureIncidents.AsNoTracking().SingleAsync(x => x.CaptureSessionId == sessionId);
        Assert.Equal(CaptureIncidentType.NetworkFailure, incident.Type);
        Assert.NotNull(incident.EndedAtUtc);
    }

    [Fact]
    public async Task XInternal_data_is_kept_when_selected()
    {
        await using var server = new FakeRtspServer { DocumentsFor = _ => new[] { XInternalDoc } };
        await using var database = await TestDatabase.CreateAsync(FastCapture);
        int sessionId;
        await using (var scope = database.Scope())
        {
            var cameraId = await CreateCameraAsync(scope.ServiceProvider, server.Port);
            sessionId = (await scope.ServiceProvider.GetRequiredService<ICaptureSessionService>().StartAsync(new StartCaptureRequest
            {
                CameraId = cameraId, DurationMode = CaptureDurationMode.Duration, Duration = TimeSpan.FromSeconds(1),
                Options = new CaptureOptions { IncludeXInternalData = true }
            })).Id;
        }

        var final = await RunToEndAsync(database, sessionId);

        Assert.Equal(1, final.MessagesPersisted);
        Assert.Equal(0, final.MessagesExcluded);
    }

    [Fact]
    public async Task Manual_stop_drains_and_keeps_data()
    {
        await using var server = new FakeRtspServer { DocumentsFor = _ => new[] { InitializedDoc, ChangedDoc } };
        await using var database = await TestDatabase.CreateAsync(FastCapture);
        int sessionId;
        await using (var scope = database.Scope())
        {
            var cameraId = await CreateCameraAsync(scope.ServiceProvider, server.Port);
            sessionId = (await scope.ServiceProvider.GetRequiredService<ICaptureSessionService>().StartAsync(new StartCaptureRequest
            {
                CameraId = cameraId, DurationMode = CaptureDurationMode.Continuous
            })).Id;
        }

        var final = await RunToEndAsync(database, sessionId, runner => _ = Task.Run(async () =>
        {
            while (server.DocumentsSent < 2) await Task.Delay(20);
            await Task.Delay(300);
            runner.RequestStop();
        }));

        Assert.Equal(CaptureSessionState.Stopped, final.State);
        Assert.Equal(2, final.MessagesPersisted);
        Assert.Null(final.EndsAtUtc);
        Assert.Equal(1, server.Teardowns);
    }

    [Fact]
    public async Task Authentication_failure_is_recorded_without_false_healthy_connection()
    {
        await using var server = new FakeRtspServer();
        await using var database = await TestDatabase.CreateAsync(FastCapture);
        int sessionId;
        await using (var scope = database.Scope())
        {
            var cameraId = await CreateCameraAsync(scope.ServiceProvider, server.Port, password: "errada");
            sessionId = (await scope.ServiceProvider.GetRequiredService<ICaptureSessionService>().StartAsync(new StartCaptureRequest
            {
                CameraId = cameraId, DurationMode = CaptureDurationMode.Duration, Duration = TimeSpan.FromSeconds(1)
            })).Id;
        }

        var final = await RunToEndAsync(database, sessionId);

        await using var check = database.Scope();
        var db = check.ServiceProvider.GetRequiredService<CollectorDbContext>();
        Assert.Equal(CaptureSessionState.Completed, final.State);
        Assert.Equal(0, await db.ConnectionSegments.CountAsync());
        var incident = await db.CaptureIncidents.AsNoTracking().SingleAsync();
        Assert.Equal(CaptureIncidentType.AuthenticationFailure, incident.Type);
        Assert.DoesNotContain("errada", incident.Reason);
        Assert.True(server.Connections >= 2);
    }

    [Fact]
    public async Task Runner_for_session_past_deadline_marks_interrupted()
    {
        await using var database = await TestDatabase.CreateAsync(FastCapture);
        int sessionId;
        await using (var scope = database.Scope())
        {
            var cameraId = await CreateCameraAsync(scope.ServiceProvider, 554);
            var db = scope.ServiceProvider.GetRequiredService<CollectorDbContext>();
            var session = new CaptureSession
            {
                CameraId = cameraId, Profile = "Operacional", DurationMode = CaptureDurationMode.Duration, State = CaptureSessionState.Running,
                CreatedAtUtc = DateTime.UtcNow.AddMinutes(-20), StartedAtUtc = DateTime.UtcNow.AddMinutes(-20), EndsAtUtc = DateTime.UtcNow.AddMinutes(-10)
            };
            db.CaptureSessions.Add(session);
            await db.SaveChangesAsync();
            sessionId = session.Id;
        }

        var final = await RunToEndAsync(database, sessionId);

        Assert.Equal(CaptureSessionState.Interrupted, final.State);
    }

    [Fact]
    public async Task Supervisor_starts_runner_from_database_and_applies_stop_request()
    {
        await using var server = new FakeRtspServer { DocumentsFor = _ => new[] { InitializedDoc } };
        await using var database = await TestDatabase.CreateAsync(FastCapture);
        int sessionId;
        await using (var scope = database.Scope())
        {
            var cameraId = await CreateCameraAsync(scope.ServiceProvider, server.Port);
            sessionId = (await scope.ServiceProvider.GetRequiredService<ICaptureSessionService>().StartAsync(new StartCaptureRequest
            {
                CameraId = cameraId, DurationMode = CaptureDurationMode.Continuous
            })).Id;
        }

        var supervisor = ActivatorUtilities.CreateInstance<CaptureSupervisor>(database.Provider);
        await supervisor.StartAsync(default);
        var monitor = database.Provider.GetRequiredService<ICaptureMonitor>();
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (monitor.Get(sessionId)?.LastDocumentAtUtc is null && DateTime.UtcNow < deadline)
            await Task.Delay(50);
        Assert.True(monitor.Get(sessionId)?.Connected);

        await using (var scope = database.Scope())
            await scope.ServiceProvider.GetRequiredService<ICaptureSessionService>().RequestStopAsync(sessionId);

        CaptureSession? final = null;
        while (DateTime.UtcNow < deadline)
        {
            await using var scope = database.Scope();
            final = await scope.ServiceProvider.GetRequiredService<CollectorDbContext>().CaptureSessions.AsNoTracking().SingleAsync(x => x.Id == sessionId);
            if (final.State != CaptureSessionState.Running) break;
            await Task.Delay(50);
        }
        await supervisor.StopAsync(default);

        Assert.Equal(CaptureSessionState.Stopped, final!.State);
        Assert.Equal(1, final.MessagesPersisted);
        Assert.Null(monitor.Get(sessionId));
    }

    [Fact]
    public void Rtsp_uri_has_no_credentials_and_encodes_topics()
    {
        var camera = new Camera { Host = "172.16.0.222", RtspPort = 554 };

        var plain = RtspUriBuilder.Build(camera, new CaptureOptions());
        var filtered = RtspUriBuilder.Build(camera, new CaptureOptions
        {
            IncludeAnalyticsPolygon = true,
            EventTopicFilters = new[] { "axis:CameraApplicationPlatform/ObjectAnalytics//." }
        });

        Assert.Equal("rtsp://172.16.0.222:554/axis-media/media.amp?camera=1&video=0&audio=0&event=on", plain.ToString());
        Assert.Contains("&analytics=polygon&eventtopic=axis%3ACameraApplicationPlatform%2FObjectAnalytics%2F%2F.", filtered.AbsoluteUri);
        Assert.Empty(plain.UserInfo);
    }
}
