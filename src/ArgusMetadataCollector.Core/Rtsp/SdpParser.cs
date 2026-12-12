namespace RMTecnologia.ArgusMetadataCollector.Core.Rtsp;

/// <summary>Track de mídia descrito no SDP.</summary>
public sealed record SdpMediaTrack(string Media, int? PayloadType, string? Encoding, string? Control);

/// <summary>Leitura mínima de SDP para localizar o track de metadados ONVIF.</summary>
public static class SdpParser
{
    /// <summary>Nome de codificação do track de metadados ONVIF.</summary>
    public const string OnvifMetadataEncoding = "vnd.onvif.metadata";

    public static IReadOnlyList<SdpMediaTrack> ParseTracks(string sdp)
    {
        var tracks = new List<SdpMediaTrack>();
        string? media = null;
        int? payloadType = null;
        string? encoding = null;
        string? control = null;

        void Flush()
        {
            if (media is not null)
                tracks.Add(new SdpMediaTrack(media, payloadType, encoding, control));
        }

        foreach (var rawLine in sdp.Split('\n'))
        {
            var line = rawLine.TrimEnd('\r');
            if (line.StartsWith("m=", StringComparison.Ordinal))
            {
                Flush();
                var parts = line[2..].Split(' ');
                media = parts[0];
                payloadType = parts.Length > 3 && int.TryParse(parts[3], out var pt) ? pt : null;
                encoding = null;
                control = null;
            }
            else if (media is not null && line.StartsWith("a=rtpmap:", StringComparison.Ordinal))
            {
                var value = line["a=rtpmap:".Length..];
                var space = value.IndexOf(' ');
                if (space > 0 && int.TryParse(value[..space], out var pt) && pt == payloadType)
                    encoding = value[(space + 1)..].Split('/')[0].Trim();
            }
            else if (media is not null && line.StartsWith("a=control:", StringComparison.Ordinal))
            {
                control = line["a=control:".Length..].Trim();
            }
        }

        Flush();
        return tracks;
    }

    public static SdpMediaTrack? FindMetadataTrack(string sdp) =>
        ParseTracks(sdp).FirstOrDefault(t =>
            string.Equals(t.Media, "application", StringComparison.OrdinalIgnoreCase)
            && string.Equals(t.Encoding, OnvifMetadataEncoding, StringComparison.OrdinalIgnoreCase));

    /// <summary>Resolve a URL de controle do track em relação à base (Content-Base ou URL da requisição).</summary>
    public static string ResolveControl(string baseUri, string? control)
    {
        if (string.IsNullOrEmpty(control) || control == "*")
            return baseUri;
        if (control.StartsWith("rtsp://", StringComparison.OrdinalIgnoreCase) || control.StartsWith("rtsps://", StringComparison.OrdinalIgnoreCase))
            return control;
        return baseUri.EndsWith('/') ? baseUri + control : baseUri + "/" + control;
    }
}
