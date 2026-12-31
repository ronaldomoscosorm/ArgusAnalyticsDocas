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

    /// <summary>Consultas ao Claude sobre permanências já encerradas, por conjunto de fotos. Um reinício as descarta: a marcação fica para o administrador.</summary>
    internal ConcurrentDictionary<int, StayReview> Reviews { get; } = new();

    /// <summary>Consultas ao Claude sobre possíveis trocas dentro de uma permanência, por <c>StaySwap.Id</c>.</summary>
    internal ConcurrentDictionary<int, SwapReview> SwapReviews { get; } = new();

    /// <summary>Por que o último envio de fotos ao Supabase falhou; nulo se funcionou.</summary>
    internal string? UploadError { get; set; }
    internal DateTime? LastUploadUtc { get; set; }

    internal DateOnly AiDay { get; private set; }
    internal int AiCalls { get; private set; }
    internal DateTime? AiLastAnswerUtc { get; set; }
    internal string? AiLastError { get; set; }

    /// <summary>Consultas feitas em <paramref name="today"/>.</summary>
    internal int AiCallsOn(DateOnly today) => AiDay == today ? AiCalls : 0;

    /// <summary>Reserva uma consulta do dia; falso no limite.</summary>
    internal bool TryUseAi(DateOnly today, int max)
    {
        if (AiDay != today)
            (AiDay, AiCalls) = (today, 0);
        if (AiCalls >= max)
            return false;
        AiCalls++;
        return true;
    }

    /// <summary>Pergunta em andamento sobre a permanência <paramref name="PreviousSetId"/> e a seguinte.</summary>
    internal sealed record StayReview(Task<PhotoAiAnswer> Answer, int PreviousSetId, DateTime PreviousEndUtc, double Score);

    /// <param name="FirstPiece">
    /// A pergunta é se há caminhão na foto do trecho antes do vazio, no começo da permanência (<see cref="IPhotoAi.CheckBayAsync"/>), e não a
    /// comparação dos caminhões dos dois lados.
    /// </param>
    internal sealed record SwapReview(Task<PhotoAiAnswer> Answer, bool FirstPiece);

    /// <summary>Último envio de decisões ao Supabase; sem conexão, tenta de novo no máximo a cada minuto.</summary>
    internal DateTime? LastSyncAttemptUtc { get; set; }

    internal sealed class Tracking
    {
        public int Failures { get; set; }
        public string? LastError { get; set; }
        public DateTime? NextAttemptUtc { get; set; }

        /// <summary>Foto do caminhão entrando, à espera de a doca ser dada como ocupada.</summary>
        public (DateTime SinceUtc, Moment Photo)? Arrival { get; set; }

        /// <summary>Últimas fotos da permanência, só em memória: quando a detecção cai, dizem como estava a vaga segundos antes e depois.</summary>
        public List<Moment> Recent { get; } = new();

        /// <summary>Queda da detecção que já tem a foto do caminhão saindo.</summary>
        public DateTime? LeavingGapUtc { get; set; }

        /// <summary>Queda em conferência ao vivo.</summary>
        public LiveGap? Gap { get; set; }

        /// <summary>Pergunta ao Claude se a foto de referência da permanência mostra um caminhão (uma por permanência e por foto).</summary>
        public ReferenceCheck? Reference { get; set; }
    }

    /// <summary>Conferência, pelo Claude, da foto usada como caminhão parado na conferência ao vivo.</summary>
    /// <param name="SetId">Permanência (<c>StayPhotoSet.Id</c>).</param>
    /// <param name="Photo">Foto perguntada.</param>
    internal sealed record ReferenceCheck(int SetId, byte[] Photo, Task<PhotoAiAnswer> Answer)
    {
        /// <summary>Verdadeiro: a foto mostra o caminhão; falso: não mostra; nulo: ainda sem resposta lida.</summary>
        public bool? Truck { get; set; }
    }

    /// <param name="Stored">Já está gravada entre as fotos da permanência.</param>
    internal sealed record Moment(DateTime AtUtc, byte[] Bytes, bool Stored = false);

    /// <summary>Queda de detecção sendo conferida por foto.</summary>
    /// <param name="EmptySinceUtc">Desde quando a câmera não detecta o caminhão.</param>
    /// <param name="Reference">Foto do caminhão parado, de antes da queda; nula sem uma foto confiável.</param>
    internal sealed record LiveGap(DateTime EmptySinceUtc, byte[]? Reference)
    {
        /// <summary>
        /// Foto do caminhão parado. Sem uma de antes da queda, passa a ser a foto em que o Claude viu o caminhão na vaga
        /// (<see cref="PhotoAiVerdict.TruckInBay"/>).
        /// </summary>
        public byte[]? Reference { get; set; } = Reference;

        /// <summary>A referência pode confirmar o caminhão pela nota: sem o Claude na doca, ou depois de ele ver um caminhão nela.</summary>
        public bool ReferenceTrusted { get; set; }

        /// <summary>Uma foto confirmou o caminhão depois da última foto de saída: a próxima que não o mostrar é a dele saindo.</summary>
        public bool LeavingPending { get; set; }

        public DateTime? LastCheckUtc { get; set; }

        /// <summary>Última foto que o Claude confirmou nesta queda: só ela, além da referência, serve de comparação.</summary>
        public byte[]? LastConfirmed { get; set; }

        /// <summary>O Claude disse que a vaga está vazia ou que é outro caminhão: nesta queda, nenhuma foto confirma mais nada.</summary>
        public bool Released { get; set; }

        /// <summary>Pergunta ao Claude em andamento e a foto a que ela se refere.</summary>
        public (Task<PhotoAiAnswer> Answer, byte[] Photo, DateTime AtUtc, double Score)? Question { get; set; }

        /// <summary>Última vez que o Claude confirmou o caminhão nesta queda.</summary>
        public DateTime? AiConfirmedUtc { get; set; }

        /// <summary>O Claude já disse que não é o mesmo caminhão, ou não soube responder por três vezes.</summary>
        public bool AiClosed { get; set; }
        public int AiUnanswered { get; set; }
        public bool Logged { get; set; }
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
