using System.Net;
using System.Net.Http.Json;
using System.Text;
using Microsoft.Extensions.DependencyInjection;
using RMTecnologia.ArgusMetadataCollector.Core;
using RMTecnologia.ArgusMetadataCollector.Core.Configuration;
using RMTecnologia.ArgusMetadataCollector.Core.Data;
using RMTecnologia.ArgusMetadataCollector.Core.Docks;
using RMTecnologia.ArgusMetadataCollector.Core.Models;
using RMTecnologia.ArgusMetadataCollector.Core.Models.Entities;
using RMTecnologia.ArgusMetadataCollector.Core.Notifications;
using RMTecnologia.ArgusMetadataCollector.Core.Services;
using Xunit;

namespace RMTecnologia.ArgusMetadataCollector.Tests;

public class NotificationTests
{
    private static readonly DateTime T0 = new(2026, 12, 11, 11, 0, 0, DateTimeKind.Utc);
    private const string ConnectionString = "endpoint=https://argus-teste.communication.azure.com/;accesskey=c2VncmVkby1kZS10ZXN0ZQ==";

    private sealed class ManualTime : TimeProvider
    {
        public DateTime Now { get; set; } = T0;
        public override DateTimeOffset GetUtcNow() => new(Now);
    }

    private sealed class FakeSender : IEmailSender
    {
        public List<(string ConnectionString, string Sender, IReadOnlyCollection<string> To, string Subject, string Body)> Sent { get; } = new();
        public Queue<bool> Results { get; } = new();

        public Task<EmailSendResult> SendAsync(string connectionString, string senderAddress, IReadOnlyCollection<string> to, string subject,
            string htmlBody, CancellationToken cancellationToken = default)
        {
            var ok = Results.Count == 0 || Results.Dequeue();
            if (ok)
                Sent.Add((connectionString, senderAddress, to, subject, htmlBody));
            return Task.FromResult(ok ? new EmailSendResult(true, MessageId: "op-1") : new EmailSendResult(false, "Serviço indisponível"));
        }
    }

    private sealed record Setup(TestDatabase Db, ManualTime Time, FakeSender Sender, int CameraId) : IAsyncDisposable
    {
        public async Task<T> RunAsync<T>(Func<IServiceProvider, Task<T>> action)
        {
            await using var scope = Db.Scope();
            return await action(scope.ServiceProvider);
        }

        public Task<int> ProcessAsync() => RunAsync(sp => sp.GetRequiredService<IDockAlertService>().ProcessAsync());

        public async Task AddCountAsync(double seconds, string total) => await AddAsync(seconds, total, "");

        public async Task AddHeartbeatsAsync(double from, double to)
        {
            for (var s = from; s <= to; s += 60)
                await AddAsync(s, null, "EventInterval");
        }

        private Task AddAsync(double seconds, string? total, string type) => RunAsync(async sp =>
        {
            var time = T0.AddSeconds(seconds);
            var raw = new RawMessage
            {
                CameraId = CameraId, ReceivedAtUtc = time.AddSeconds(1), Format = "xml", Payload = Encoding.UTF8.GetBytes("<x/>"),
                PayloadSha256 = Guid.NewGuid().ToString("N"), ParseStatus = ParseStatus.Parsed
            };
            var e = new MetadataEvent { RawMessage = raw, CameraId = CameraId, ReceivedAtUtc = raw.ReceivedAtUtc, CameraTimeUtc = time, ScenarioKey = "1", AnalyticsEventType = type };
            if (total is not null)
                e.Items.Add(new MetadataEventItem { Group = MessageItemGroup.Data, Name = "total", Value = total });
            var ctx = sp.GetRequiredService<CollectorDbContext>();
            ctx.MetadataEvents.Add(e);
            return await ctx.SaveChangesAsync();
        });

        public Task<List<DockNotification>> HistoryAsync() =>
            RunAsync(async sp => (await sp.GetRequiredService<INotificationService>().ListHistoryAsync(100)).OrderBy(x => x.TriggeredAtUtc).ToList());

        public async ValueTask DisposeAsync() => await Db.DisposeAsync();
    }

    private static async Task<Setup> SetupAsync()
    {
        var time = new ManualTime();
        var sender = new FakeSender();
        var db = await TestDatabase.CreateAsync(configure: s =>
        {
            s.AddSingleton<TimeProvider>(time);
            s.AddSingleton<IEmailSender>(sender);
        });
        await using var scope = db.Scope();
        var sp = scope.ServiceProvider;
        var camera = await sp.GetRequiredService<ICameraService>().CreateAsync("Doca P3285", "127.0.0.1", 554, 443);
        await sp.GetRequiredService<IDockMappingService>().CreateAsync(camera.Id, "1", "D01", T0.AddHours(-1), null);
        var notifications = sp.GetRequiredService<INotificationService>();
        await notifications.AddRecipientAsync(null, "geral@empresa.com.br");
        await notifications.AddRecipientAsync("D01", "doca1@empresa.com.br");
        await notifications.UpdateChannelAsync(true, "alertas@empresa.com.br", ConnectionString, false);
        return new Setup(db, time, sender, camera.Id);
    }

    [Fact]
    public async Task Each_level_and_release_sends_one_email_to_the_dock_list()
    {
        await using var s = await SetupAsync();
        await s.AddCountAsync(10, "1");
        await s.AddHeartbeatsAsync(60, 2580);
        await s.AddCountAsync(1000, "0");
        await s.AddCountAsync(1003, "1");
        await s.AddCountAsync(2600, "0");
        await s.AddHeartbeatsAsync(2640, 2760);

        s.Time.Now = T0.AddSeconds(65);
        Assert.Equal(0, await s.ProcessAsync());

        s.Time.Now = T0.AddSeconds(100);
        Assert.Equal(1, await s.ProcessAsync());
        Assert.Equal(0, await s.ProcessAsync());

        s.Time.Now = T0.AddSeconds(2480);
        Assert.Equal(1, await s.ProcessAsync());

        s.Time.Now = T0.AddSeconds(2603);
        Assert.Equal(0, await s.ProcessAsync());

        s.Time.Now = T0.AddSeconds(2700);
        Assert.Equal(1, await s.ProcessAsync());
        Assert.Equal(0, await s.ProcessAsync());

        var history = await s.HistoryAsync();
        Assert.Equal(new[] { "Amarelo", "Laranja", "Livre" }, history.Select(h => h.Level));
        Assert.All(history, h => Assert.Equal(NotificationStatus.Sent, h.Status));
        Assert.Equal(T0.AddSeconds(70), history[0].TriggeredAtUtc);
        Assert.Equal(T0.AddSeconds(2470), history[1].TriggeredAtUtc);
        Assert.Equal(T0.AddSeconds(2600), history[2].TriggeredAtUtc);
        Assert.Equal("Laranja", history[2].ReachedLevel);

        Assert.Equal(3, s.Sender.Sent.Count);
        Assert.All(s.Sender.Sent, m => Assert.Equal(new[] { "doca1@empresa.com.br" }, m.To));
        Assert.All(s.Sender.Sent, m => Assert.Equal(ConnectionString, m.ConnectionString));
        Assert.Equal("[D01] Amarelo — doca ocupada há 1 min", s.Sender.Sent[0].Subject);
        Assert.Equal("[D01] Doca liberada — permanência de 43 min (Laranja)", s.Sender.Sent[2].Subject);
        Assert.Contains("Doca P3285", s.Sender.Sent[2].Body);
    }

    [Fact]
    public async Task Failed_send_is_retried_and_dock_without_list_uses_general_list()
    {
        await using var s = await SetupAsync();
        await s.RunAsync(sp => sp.GetRequiredService<INotificationService>().DeleteRecipientAsync(2).ContinueWith(_ => 0));
        await s.AddCountAsync(10, "1");
        await s.AddHeartbeatsAsync(60, 600);

        s.Sender.Results.Enqueue(false);
        s.Time.Now = T0.AddSeconds(100);
        await s.ProcessAsync();
        var first = Assert.Single(await s.HistoryAsync());
        Assert.Equal(NotificationStatus.Pending, first.Status);
        Assert.Equal(1, first.Attempts);
        Assert.Equal("Serviço indisponível", first.LastError);

        s.Time.Now = T0.AddSeconds(110);
        await s.ProcessAsync();
        Assert.Empty(s.Sender.Sent);

        s.Time.Now = T0.AddSeconds(131);
        await s.ProcessAsync();
        var sent = Assert.Single(await s.HistoryAsync());
        Assert.Equal(NotificationStatus.Sent, sent.Status);
        Assert.Equal(2, sent.Attempts);
        Assert.Equal(new[] { "geral@empresa.com.br" }, Assert.Single(s.Sender.Sent).To);
    }

    [Fact]
    public async Task Changes_before_activation_or_while_disabled_do_not_send()
    {
        await using var s = await SetupAsync();
        await s.AddCountAsync(-600, "1");
        await s.AddHeartbeatsAsync(-540, 300);

        s.Time.Now = T0.AddSeconds(200);
        await s.ProcessAsync();
        Assert.Empty(await s.HistoryAsync());

        await s.RunAsync(sp => sp.GetRequiredService<INotificationService>().UpdateChannelAsync(false, "alertas@empresa.com.br", null, false));
        await s.AddCountAsync(250, "0");
        await s.AddCountAsync(260, "1");
        s.Time.Now = T0.AddSeconds(340);
        Assert.Equal(0, await s.ProcessAsync());
        Assert.Empty(s.Sender.Sent);
    }

    [Fact]
    public async Task Disabled_dock_does_not_alert_until_enabled_again()
    {
        await using var s = await SetupAsync();
        await s.AddCountAsync(10, "1");
        await s.AddHeartbeatsAsync(60, 2580);

        var disabled = await s.RunAsync(sp => sp.GetRequiredService<IDockMappingService>().SetDockEnabledAsync(" d01 ", false));
        Assert.Equal("D01", disabled.DockCode);
        Assert.False(disabled.Enabled);
        Assert.Equal(new[] { $"{s.CameraId}:1" }, disabled.Scenarios);
        await Assert.ThrowsAsync<KeyNotFoundException>(() => s.RunAsync(sp => sp.GetRequiredService<IDockMappingService>().SetDockEnabledAsync("D99", false)));

        s.Time.Now = T0.AddSeconds(100);
        Assert.Equal(0, await s.ProcessAsync());
        Assert.Empty(await s.HistoryAsync());
        var docks = await s.RunAsync(sp => sp.GetRequiredService<IDockMappingService>().ListDocksAsync());
        Assert.False(Assert.Single(docks).Enabled);

        await s.RunAsync(sp => sp.GetRequiredService<IDockMappingService>().SetDockEnabledAsync("D01", true));
        s.Time.Now = T0.AddSeconds(2480);
        Assert.True(await s.ProcessAsync() >= 1);
        Assert.Contains("Laranja", (await s.HistoryAsync()).Select(h => h.Level));
    }

    [Fact]
    public async Task Stale_data_does_not_escalate_open_stay()
    {
        var parameters = new DockStayParameters(5, 60, 120, "total", DockStaySettings.DefaultLevels);
        var samples = new[] { new DockSample(T0, "1", 1), new DockSample(T0.AddSeconds(60), "1", null) };

        var live = Assert.Single(DockStayCalculator.Compute(1, "D01", samples, parameters, T0.AddSeconds(150)).Stays);
        Assert.Equal(DockStayEnd.Open, live.End);
        Assert.Equal(150, live.DurationSeconds, 3);

        var stale = Assert.Single(DockStayCalculator.Compute(1, "D01", samples, parameters, T0.AddSeconds(500)).Stays);
        Assert.Equal(DockStayEnd.Interrupted, stale.End);
        Assert.Equal(T0.AddSeconds(60), stale.EndUtc);

        var drop = new[] { new DockSample(T0, "1", 1), new DockSample(T0.AddSeconds(100), "1", 0) };
        Assert.Equal(DockStayEnd.Open, Assert.Single(DockStayCalculator.Compute(1, "D01", drop, parameters, T0.AddSeconds(104)).Stays).End);
        Assert.Equal(DockStayEnd.Closed, Assert.Single(DockStayCalculator.Compute(1, "D01", drop, parameters, T0.AddSeconds(106)).Stays).End);
    }

    [Fact]
    public async Task Api_never_returns_the_connection_string_and_validates_input()
    {
        await using var host = await ApiHost.StartAsync();

        var invalid = await host.Client.PutAsJsonAsync("/api/notifications/channel", new { enabled = true, senderAddress = "alertas@empresa.com.br", connectionString = "chave-solta" });
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        Assert.DoesNotContain("chave-solta", await invalid.Content.ReadAsStringAsync());

        var noSecret = await host.Client.PutAsJsonAsync("/api/notifications/channel", new { enabled = true, senderAddress = "alertas@empresa.com.br" });
        Assert.Equal(HttpStatusCode.BadRequest, noSecret.StatusCode);

        var saved = await host.Client.PutAsJsonAsync("/api/notifications/channel", new { enabled = false, senderAddress = "alertas@empresa.com.br", connectionString = ConnectionString });
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        var body = await (await host.Client.GetAsync("/api/notifications/channel")).Content.ReadAsStringAsync();
        Assert.DoesNotContain("accesskey", body, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("c2VncmVkby1kZS10ZXN0ZQ", body);
        Assert.Contains("\"hasConnectionString\":true", body);
        Assert.Contains("argus-teste.communication.azure.com", body);

        Assert.Equal(HttpStatusCode.BadRequest, (await host.Client.PostAsJsonAsync("/api/notifications/recipients", new { address = "sem-arroba" })).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await host.Client.PostAsJsonAsync("/api/notifications/recipients", new { dockCode = "D01", address = "a@empresa.com.br" })).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await host.Client.PostAsJsonAsync("/api/notifications/recipients", new { dockCode = "D01", address = "A@empresa.com.br" })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await host.Client.GetAsync("/api/notifications")).StatusCode);
    }
}
