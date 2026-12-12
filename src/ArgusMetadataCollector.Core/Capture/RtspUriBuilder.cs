using System.Text;
using RMTecnologia.ArgusMetadataCollector.Core.Models.Entities;

namespace RMTecnologia.ArgusMetadataCollector.Core.Capture;

/// <summary>Monta a URL RTSP de metadados da Axis (sem credenciais).</summary>
public static class RtspUriBuilder
{
    public static Uri Build(Camera camera, CaptureOptions options)
    {
        ArgumentNullException.ThrowIfNull(camera);
        ArgumentNullException.ThrowIfNull(options);

        var query = new StringBuilder("camera=1&video=0&audio=0");
        query.Append(options.IncludeEvents ? "&event=on" : "&event=off");
        if (options.IncludeAnalyticsPolygon)
            query.Append("&analytics=polygon");
        if (options.IncludeEvents && options.EventTopicFilters.Count > 0)
            query.Append("&eventtopic=").Append(Uri.EscapeDataString(string.Join('|', options.EventTopicFilters)));

        return new UriBuilder("rtsp", camera.Host, camera.RtspPort, "/axis-media/media.amp") { Query = query.ToString() }.Uri;
    }
}
