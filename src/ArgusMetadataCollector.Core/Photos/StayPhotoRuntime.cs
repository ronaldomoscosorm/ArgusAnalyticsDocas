using System.Collections.Concurrent;

namespace RMTecnologia.ArgusMetadataCollector.Core.Photos;

/// <summary>Pasta das fotos, já resolvida a partir da pasta do serviço.</summary>
public sealed class StayPhotoStore
{
    public StayPhotoStore(string root) => Root = Path.GetFullPath(root);

    public string Root { get; }

    /// <summary>Caminho absoluto de um arquivo guardado com nome relativo; nulo se o nome sair da pasta.</summary>
    public string? FullPath(string relative)
    {
        var full = Path.GetFullPath(Path.Combine(Root, relative.Replace('/', Path.DirectorySeparatorChar)));
        return full.StartsWith(Root + Path.DirectorySeparatorChar, StringComparison.Ordinal) ? full : null;
    }

    /// <summary>Nome relativo da foto: <c>DOCA/aaaa-mm-dd/conjunto_horário.jpg</c>.</summary>
    public static string RelativeName(string dockCode, int setId, DateTime capturedAtUtc)
    {
        var safe = new string(dockCode.Select(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' ? c : '_').ToArray());
        return $"{safe}/{capturedAtUtc:yyyy-MM-dd}/{setId}_{capturedAtUtc:HHmmssfff}.jpg";
    }

    public async Task<string> WriteAsync(string relative, byte[] bytes, CancellationToken cancellationToken)
    {
        var full = FullPath(relative) ?? throw new InvalidOperationException("Nome de foto fora da pasta de fotos.");
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        var temp = full + ".tmp";
        await File.WriteAllBytesAsync(temp, bytes, cancellationToken);
        File.Move(temp, full, overwrite: true);
        return full;
    }

    public void Delete(string relative)
    {
        if (FullPath(relative) is not { } full)
            return;
        try
        {
            File.Delete(full);
            var folder = Path.GetDirectoryName(full)!;
            if (Directory.Exists(folder) && !Directory.EnumerateFileSystemEntries(folder).Any())
                Directory.Delete(folder);
        }
        catch (IOException)
        {
            // Arquivo em uso ou já apagado: a limpeza seguinte tenta de novo pelo registro que sobrar.
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}

/// <summary>Estado em memória das fotos: conexões reutilizadas e falhas por doca.</summary>
public sealed class StayPhotoRuntime : IDisposable
{
    private readonly ConcurrentDictionary<int, (string Fingerprint, AxisSnapshotClient Client)> _clients = new();

    /// <summary>Um ciclo ou alteração de configuração por vez.</summary>
    internal SemaphoreSlim Gate { get; } = new(1, 1);

    /// <summary>Estado por doca configurada (<c>DockPhotoSetting.Id</c>).</summary>
    internal ConcurrentDictionary<int, Tracking> Docks { get; } = new();

    internal DateTime? LastCleanupUtc { get; set; }

    /// <summary>Último envio de decisões ao Supabase; sem conexão, tenta de novo no máximo a cada minuto.</summary>
    internal DateTime? LastSyncAttemptUtc { get; set; }

    internal sealed class Tracking
    {
        public int Failures { get; set; }
        public string? LastError { get; set; }
        public DateTime? NextAttemptUtc { get; set; }
    }

    internal AxisSnapshotClient? Client(int cameraId, string fingerprint) =>
        _clients.TryGetValue(cameraId, out var entry) && entry.Fingerprint == fingerprint ? entry.Client : null;

    internal AxisSnapshotClient Replace(int cameraId, string fingerprint, AxisSnapshotClient client)
    {
        if (_clients.TryGetValue(cameraId, out var old))
            old.Client.Dispose();
        _clients[cameraId] = (fingerprint, client);
        return client;
    }

    public void Dispose()
    {
        foreach (var entry in _clients.Values)
            entry.Client.Dispose();
        _clients.Clear();
        Gate.Dispose();
    }
}
