using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text;
using Microsoft.Extensions.Logging.Abstractions;
using RMTecnologia.ArgusMetadataCollector.Core.Rtsp;
using RMTecnologia.ArgusMetadataCollector.Tests.Fakes;
using Xunit;

namespace RMTecnologia.ArgusMetadataCollector.Tests;

public class RtspMetadataClientTests
{
    private static RtspMetadataClient Client(int port, string password = "s3cret", TimeSpan? keepAlive = null) => new(new RtspClientOptions
    {
        Uri = new Uri($"rtsp://127.0.0.1:{port}/axis-media/media.amp?camera=1&video=0&audio=0&event=on"),
        UserName = "root",
        Password = password,
        ConnectTimeout = TimeSpan.FromSeconds(2),
        ResponseTimeout = TimeSpan.FromSeconds(2),
        KeepAliveInterval = keepAlive ?? TimeSpan.FromMilliseconds(150)
    }, NullLogger.Instance);

    [Fact]
    public async Task Documents_are_reassembled_byte_for_byte_and_session_is_verified()
    {
        var docs = new[]
        {
            Encoding.UTF8.GetBytes(Samples.Stream(Samples.Notification("tns1:Device/Trigger/Relay", "PropertyOperation=\"Initialized\"", ""))),
            Encoding.UTF8.GetBytes(new string('x', 777)),
            Encoding.UTF8.GetBytes("<curto/>")
        };
        await using var server = new FakeRtspServer { DocumentsFor = _ => docs, MaxRtpPayload = 40 };
        var observer = new RecordingObserver();
        using var cts = new CancellationTokenSource();

        var run = Client(server.Port).RunAsync(observer, cts.Token);
        await observer.WaitForAsync(() => observer.Documents.Count == 3 && observer.Verified > 0);
        cts.Cancel();
        await run;

        Assert.Equal(docs, observer.Documents.ToArray());
        Assert.Equal(1, observer.Playing);
        Assert.Equal(0, observer.Discarded);
        Assert.True(server.KeepAlives > 0);
        await observer.WaitForAsync(() => server.Teardowns == 1);
        Assert.DoesNotContain(server.AuthorizationHeaders, h => h.Contains("s3cret"));
    }

    [Fact]
    public async Task Wrong_password_is_reported_as_authentication_failure()
    {
        await using var server = new FakeRtspServer();

        var ex = await Assert.ThrowsAsync<RtspException>(() => Client(server.Port, "errada").RunAsync(new RecordingObserver(), default));

        Assert.Equal(RtspFailureKind.Authentication, ex.Kind);
        Assert.Equal(401, ex.StatusCode);
        Assert.DoesNotContain("errada", ex.Message);
    }

    [Fact]
    public async Task Missing_metadata_track_is_reported_as_not_supported()
    {
        await using var server = new FakeRtspServer { IncludeMetadataTrack = false };

        var ex = await Assert.ThrowsAsync<RtspException>(() => Client(server.Port).RunAsync(new RecordingObserver(), default));
        var probe = await Client(server.Port).ProbeAsync(default);

        Assert.Equal(RtspFailureKind.NotSupported, ex.Kind);
        Assert.Null(probe.MetadataTrack);
        Assert.Single(probe.Tracks);
    }

    [Fact]
    public async Task Closed_port_is_reported_as_network_failure()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();

        var ex = await Assert.ThrowsAsync<RtspException>(() => Client(port).ProbeAsync(default));

        Assert.Equal(RtspFailureKind.Network, ex.Kind);
    }

    [Fact]
    public async Task Dropped_connection_is_reported_as_network_failure()
    {
        await using var server = new FakeRtspServer { DocumentsFor = _ => new[] { Encoding.UTF8.GetBytes("<a/>") }, DropFirstConnections = 1 };
        var observer = new RecordingObserver();

        var ex = await Assert.ThrowsAsync<RtspException>(() => Client(server.Port, keepAlive: TimeSpan.FromSeconds(30)).RunAsync(observer, default));

        Assert.Equal(RtspFailureKind.Network, ex.Kind);
        Assert.Single(observer.Documents);
    }

    internal sealed class RecordingObserver : IRtspMetadataObserver
    {
        public ConcurrentQueue<byte[]> Documents { get; } = new();
        public int Playing;
        public int Verified;
        public long Discarded;

        public ValueTask OnSessionEstablishedAsync(RtspPlayInfo info, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref Playing);
            return ValueTask.CompletedTask;
        }

        public void OnDocument(byte[] payload, DateTime receivedAtUtc) => Documents.Enqueue(payload);
        public void OnSessionVerified(DateTime verifiedAtUtc) => Interlocked.Increment(ref Verified);
        public void OnDocumentsDiscarded(long totalDiscarded) => Discarded = totalDiscarded;

        public async Task WaitForAsync(Func<bool> condition, int timeoutMs = 5000)
        {
            var deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
            while (!condition())
            {
                if (DateTime.UtcNow > deadline)
                    throw new TimeoutException("Condição não atingida no tempo esperado.");
                await Task.Delay(20);
            }
        }
    }
}
