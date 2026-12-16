using Npgsql;
using RMTecnologia.ArgusMetadataCollector.Core.Docks;

namespace RMTecnologia.ArgusMetadataCollector.Core.Replication;

/// <summary>Estado do envio leve das permanências: o que já foi publicado e a conexão reutilizada.</summary>
public sealed class LiveStayState : IDisposable
{
    private (string Fingerprint, NpgsqlDataSource Source)? _source;

    /// <summary>Uma escrita de permanências por vez: envio leve ou ciclo completo.</summary>
    internal SemaphoreSlim Gate { get; } = new(1, 1);

    /// <summary>Última permanência publicada por câmera e doca.</summary>
    internal Dictionary<(int CameraId, string DockCode), DockStay> Published { get; } = new();

    internal string? LastError { get; set; }

    /// <summary>Depois do ciclo completo, que pode ter gravado um cálculo mais antigo, o próximo envio leve reenvia tudo.</summary>
    internal void Invalidate() => Published.Clear();

    internal NpgsqlDataSource Source(string fingerprint, Func<NpgsqlDataSource> create)
    {
        if (_source is { } current && current.Fingerprint == fingerprint)
            return current.Source;
        _source?.Source.Dispose();
        var source = create();
        _source = (fingerprint, source);
        return source;
    }

    public void Dispose()
    {
        _source?.Source.Dispose();
        _source = null;
    }
}
