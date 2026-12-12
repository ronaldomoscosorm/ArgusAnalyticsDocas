namespace RMTecnologia.ArgusMetadataCollector.Core.Rtsp;

/// <summary>Cabeçalho RTP (RFC 3550) e posição do payload.</summary>
public readonly record struct RtpPacket(bool Marker, ushort SequenceNumber, uint Timestamp, byte PayloadType, uint Ssrc, ReadOnlyMemory<byte> Payload)
{
    /// <summary>Interpreta um pacote RTP, tratando CSRC, extensão e padding.</summary>
    public static bool TryParse(ReadOnlyMemory<byte> data, out RtpPacket packet)
    {
        packet = default;
        var span = data.Span;
        if (span.Length < 12 || span[0] >> 6 != 2)
            return false;

        var hasPadding = (span[0] & 0x20) != 0;
        var hasExtension = (span[0] & 0x10) != 0;
        var csrcCount = span[0] & 0x0F;
        var offset = 12 + csrcCount * 4;

        if (hasExtension)
        {
            if (span.Length < offset + 4)
                return false;
            var extensionWords = (span[offset + 2] << 8) | span[offset + 3];
            offset += 4 + extensionWords * 4;
        }

        var end = span.Length;
        if (hasPadding)
        {
            if (end == 0)
                return false;
            end -= span[end - 1];
        }

        if (offset > end)
            return false;

        packet = new RtpPacket(
            Marker: (span[1] & 0x80) != 0,
            SequenceNumber: (ushort)((span[2] << 8) | span[3]),
            Timestamp: (uint)((span[4] << 24) | (span[5] << 16) | (span[6] << 8) | span[7]),
            PayloadType: (byte)(span[1] & 0x7F),
            Ssrc: (uint)((span[8] << 24) | (span[9] << 16) | (span[10] << 8) | span[11]),
            Payload: data[offset..end]);
        return true;
    }
}
