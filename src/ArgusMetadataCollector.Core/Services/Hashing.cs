using System.Security.Cryptography;

namespace RMTecnologia.ArgusMetadataCollector.Core.Services;

internal static class Hashing
{
    public static string Sha256Hex(ReadOnlySpan<byte> data) => Convert.ToHexString(SHA256.HashData(data)).ToLowerInvariant();
}
