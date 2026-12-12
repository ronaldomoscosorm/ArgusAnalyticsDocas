using System.Text;
using RMTecnologia.ArgusMetadataCollector.Core.Rtsp;
using Xunit;

namespace RMTecnologia.ArgusMetadataCollector.Tests;

public class RtspProtocolTests
{
    private static byte[] Rtp(ushort seq, bool marker, string payload, int csrc = 0, bool extension = false, int padding = 0)
    {
        var header = new List<byte> { (byte)(0x80 | (padding > 0 ? 0x20 : 0) | (extension ? 0x10 : 0) | csrc), (byte)((marker ? 0x80 : 0) | 98),
            (byte)(seq >> 8), (byte)seq, 0, 0, 0, 1, 0, 0, 0, 2 };
        for (var i = 0; i < csrc; i++) header.AddRange(new byte[] { 9, 9, 9, 9 });
        if (extension) header.AddRange(new byte[] { 0xBE, 0xDE, 0, 1, 7, 7, 7, 7 });
        header.AddRange(Encoding.UTF8.GetBytes(payload));
        for (var i = 0; i < padding; i++) header.Add(i == padding - 1 ? (byte)padding : (byte)0);
        return header.ToArray();
    }

    private static RtpPacket Packet(ushort seq, bool marker, string payload)
    {
        Assert.True(RtpPacket.TryParse(Rtp(seq, marker, payload), out var p));
        return p;
    }

    [Fact]
    public void Rtp_header_with_csrc_extension_and_padding_is_skipped()
    {
        Assert.True(RtpPacket.TryParse(Rtp(42, true, "<x/>", csrc: 2, extension: true, padding: 3), out var packet));

        Assert.True(packet.Marker);
        Assert.Equal(42, packet.SequenceNumber);
        Assert.Equal(98, packet.PayloadType);
        Assert.Equal("<x/>", Encoding.UTF8.GetString(packet.Payload.Span));
    }

    [Fact]
    public void Rtp_with_wrong_version_is_rejected()
    {
        var data = Rtp(1, true, "x");
        data[0] = 0x40;
        Assert.False(RtpPacket.TryParse(data, out _));
    }

    [Fact]
    public void Assembler_joins_fragments_until_marker()
    {
        var assembler = new MetadataDocumentAssembler(1024);

        Assert.Null(assembler.Append(Packet(1, false, "<a>")));
        Assert.Null(assembler.Append(Packet(2, false, "texto")));
        var doc = assembler.Append(Packet(3, true, "</a>"));
        var next = assembler.Append(Packet(4, true, "<b/>"));

        Assert.Equal("<a>texto</a>", Encoding.UTF8.GetString(doc!));
        Assert.Equal("<b/>", Encoding.UTF8.GetString(next!));
        Assert.Equal(0, assembler.DiscardedDocuments);
    }

    [Fact]
    public void Assembler_discards_document_after_sequence_gap()
    {
        var assembler = new MetadataDocumentAssembler(1024);

        assembler.Append(Packet(10, false, "<a>"));
        Assert.Null(assembler.Append(Packet(12, false, "meio")));
        Assert.Null(assembler.Append(Packet(13, true, "</a>")));
        var after = assembler.Append(Packet(14, true, "<ok/>"));

        Assert.Equal("<ok/>", Encoding.UTF8.GetString(after!));
        Assert.Equal(1, assembler.SequenceGaps);
        Assert.Equal(1, assembler.DiscardedDocuments);
    }

    [Fact]
    public void Assembler_handles_sequence_wraparound_and_oversize()
    {
        var assembler = new MetadataDocumentAssembler(5);

        Assert.Null(assembler.Append(Packet(65535, false, "123")));
        Assert.Null(assembler.Append(Packet(0, true, "4567")));
        Assert.Equal(1, assembler.DiscardedDocuments);
        Assert.Equal(0, assembler.SequenceGaps);
        Assert.Equal("ok", Encoding.UTF8.GetString(assembler.Append(Packet(1, true, "ok"))!));
    }

    [Fact]
    public async Task Frame_reader_separates_responses_and_frames_from_byte_trickle()
    {
        var bytes = new List<byte>();
        bytes.AddRange(Encoding.ASCII.GetBytes("RTSP/1.0 200 OK\r\nCSeq: 3\r\nContent-Length: 4\r\n\r\nabcd"));
        bytes.AddRange(new byte[] { (byte)'$', 0, 0, 3, 1, 2, 3 });
        bytes.AddRange(Encoding.ASCII.GetBytes("RTSP/1.0 401 Unauthorized\r\nCSeq: 4\r\nWWW-Authenticate: Digest a=1\r\nWWW-Authenticate: Basic realm=\"x\"\r\n\r\n"));
        var reader = new RtspFrameReader(new TrickleStream(bytes.ToArray()));

        var first = Assert.IsType<RtspMessage>(await reader.ReadAsync(default));
        var frame = Assert.IsType<InterleavedFrame>(await reader.ReadAsync(default));
        var third = Assert.IsType<RtspMessage>(await reader.ReadAsync(default));

        Assert.Equal(200, first.StatusCode);
        Assert.Equal(3, first.CSeq);
        Assert.Equal("abcd", Encoding.ASCII.GetString(first.Body));
        Assert.Equal(new byte[] { 1, 2, 3 }, frame.Payload);
        Assert.Equal(2, third.GetHeaders("WWW-Authenticate").Count());
        var eof = await Assert.ThrowsAsync<RtspException>(async () => await reader.ReadAsync(default));
        Assert.Equal(RtspFailureKind.Network, eof.Kind);
    }

    [Fact]
    public void Digest_matches_rfc2617_example()
    {
        var auth = new RtspAuthenticator("Mufasa", "Circle Of Life", allowBasic: false, cnonceFactory: () => "0a4f113b");
        Assert.True(auth.AcceptChallenge(new[] { "Digest realm=\"testrealm@host.com\", qop=\"auth,auth-int\", nonce=\"dcd98b7102dd2f0e8b11d0f600bfb0c093\", opaque=\"5ccc069c403ebaf9f0171e9517f40e41\"" }, out _));

        var header = auth.CreateHeader("GET", "/dir/index.html")!;

        Assert.Contains("response=\"6629fae49393a05397450978507c4ef1\"", header);
        Assert.Contains("nc=00000001", header);
        Assert.Contains("opaque=\"5ccc069c403ebaf9f0171e9517f40e41\"", header);
        Assert.DoesNotContain("Circle Of Life", header);
        Assert.DoesNotContain("Circle", auth.ToString());
    }

    [Fact]
    public void Basic_only_challenge_is_refused_unless_allowed()
    {
        var strict = new RtspAuthenticator("u", "p", allowBasic: false);
        var ex = Assert.Throws<RtspException>(() => strict.AcceptChallenge(new[] { "Basic realm=\"axis\"" }, out _));
        Assert.Equal(RtspFailureKind.Authentication, ex.Kind);

        var lenient = new RtspAuthenticator("u", "p", allowBasic: true);
        Assert.True(lenient.AcceptChallenge(new[] { "Basic realm=\"axis\"" }, out _));
        Assert.Equal("Basic dTpw", lenient.CreateHeader("DESCRIBE", "rtsp://x"));
    }

    [Fact]
    public void Sdp_metadata_track_is_found_and_control_resolved()
    {
        const string sdp = "v=0\r\na=control:*\r\nm=video 0 RTP/AVP 96\r\na=rtpmap:96 H264/90000\r\na=control:trackID=1\r\n" +
                           "m=application 0 RTP/AVP 98\r\na=rtpmap:98 vnd.onvif.metadata/90000\r\na=control:trackID=2\r\n";

        var track = SdpParser.FindMetadataTrack(sdp);

        Assert.NotNull(track);
        Assert.Equal(98, track!.PayloadType);
        Assert.Equal("rtsp://h/axis-media/media.amp/trackID=2", SdpParser.ResolveControl("rtsp://h/axis-media/media.amp/", track.Control));
        Assert.Equal("rtsp://h/a/trackID=2", SdpParser.ResolveControl("rtsp://h/a", "trackID=2"));
        Assert.Equal("rtsp://x/abs", SdpParser.ResolveControl("rtsp://h/a/", "rtsp://x/abs"));
        Assert.Null(SdpParser.FindMetadataTrack("v=0\r\nm=video 0 RTP/AVP 96\r\na=rtpmap:96 H264/90000\r\n"));
    }

    [Fact]
    public void Session_header_timeout_is_parsed()
    {
        var (id, timeout) = RtspMetadataClient.ParseSession("ABC123;timeout=30");
        Assert.Equal("ABC123", id);
        Assert.Equal(TimeSpan.FromSeconds(30), timeout);
        Assert.Equal(TimeSpan.FromSeconds(60), RtspMetadataClient.ParseSession("X").Timeout);
        Assert.Equal(2, RtspMetadataClient.ParseInterleavedChannel("RTP/AVP/TCP;unicast;interleaved=2-3"));
    }

    private sealed class TrickleStream : MemoryStream
    {
        public TrickleStream(byte[] data) : base(data) { }

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
            base.ReadAsync(buffer[..Math.Min(1, buffer.Length)], cancellationToken);
    }
}
