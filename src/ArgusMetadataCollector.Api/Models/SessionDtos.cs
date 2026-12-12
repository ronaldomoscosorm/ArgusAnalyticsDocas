using System.ComponentModel.DataAnnotations;
using RMTecnologia.ArgusMetadataCollector.Core.Capture;
using RMTecnologia.ArgusMetadataCollector.Core.Models;
using RMTecnologia.ArgusMetadataCollector.Core.Models.Entities;
using RMTecnologia.ArgusMetadataCollector.Core.Retention;

namespace RMTecnologia.ArgusMetadataCollector.Api.Models;

/// <summary>Pedido de nova coleta.</summary>
/// <remarks>
/// A retenção precisa ser escolhida explicitamente: <see cref="RetentionDays"/> ou <see cref="NoAutomaticDeletion"/>.
/// </remarks>
public sealed record StartSessionRequest
{
    [Range(1, int.MaxValue)]
    public int CameraId { get; init; }

    /// <summary>Operacional, Diagnóstico ou Rastreamento.</summary>
    [StringLength(50)]
    public string Profile { get; init; } = "Operacional";

    public CaptureDurationMode DurationMode { get; init; }

    /// <summary>Obrigatório em Duration.</summary>
    [Range(1, 525600)]
    public int? DurationMinutes { get; init; }

    /// <summary>Obrigatório em UntilTime: "dd/MM/yyyy HH:mm" (America/Sao_Paulo) ou ISO 8601 com offset.</summary>
    public string? Until { get; init; }

    [Range(1, 36500)]
    public int? RetentionDays { get; init; }

    public bool NoAutomaticDeletion { get; init; }

    /// <summary>Adiciona analytics=polygon (frames de cena).</summary>
    public bool IncludeAnalyticsPolygon { get; init; }

    /// <summary>Expressões de tópico (eventtopic). Vazio = todos os eventos da câmera.</summary>
    public IReadOnlyList<string>? EventTopics { get; init; }

    /// <summary>Grava mensagens que contêm somente xinternal_data (SVG). Padrão: falso.</summary>
    public bool IncludeXInternalData { get; init; }
}

/// <summary>Opções de captura gravadas na sessão.</summary>
public sealed record CaptureOptionsDto(bool IncludeEvents, bool IncludeAnalyticsPolygon, IReadOnlyList<string> EventTopics, bool AllTopics, bool IncludeXInternalData)
{
    public static CaptureOptionsDto From(CaptureOptions o) =>
        new(o.IncludeEvents, o.IncludeAnalyticsPolygon, o.EventTopicFilters, o.AllTopics, o.IncludeXInternalData);
}

/// <summary>Estado em tempo real de uma sessão em execução.</summary>
/// <remarks><see cref="Connected"/>/<see cref="LastVerifiedAtUtc"/> indicam a conexão; <see cref="LastDocumentAtUtc"/> indica recepção recente de dados.</remarks>
public sealed record LiveStatusDto(
    bool Connected,
    DateTime? ConnectedSinceUtc,
    DateTime? LastVerifiedAtUtc,
    DateTime? LastDocumentAtUtc,
    int QueueDepth,
    string? LastError,
    DateTime? NextRetryAtUtc)
{
    public static LiveStatusDto From(CaptureLiveStatus s) =>
        new(s.Connected, s.ConnectedSinceUtc, s.LastVerifiedAtUtc, s.LastDocumentAtUtc, s.QueueDepth, s.LastError, s.NextRetryAtUtc);
}

/// <summary>Sessão de coleta com contadores.</summary>
public sealed record SessionDto
{
    public int Id { get; init; }
    public int CameraId { get; init; }
    public string? CameraName { get; init; }
    public string Profile { get; init; } = string.Empty;
    public CaptureOptionsDto Options { get; init; } = null!;
    public CaptureDurationMode DurationMode { get; init; }
    public DateTime CreatedAtUtc { get; init; }
    public DateTime? StartedAtUtc { get; init; }

    /// <summary>Prazo final absoluto; nulo em coleta contínua.</summary>
    public DateTime? EndsAtUtc { get; init; }

    /// <summary>Segundos até o prazo final, enquanto em andamento.</summary>
    public long? RemainingSeconds { get; init; }

    public DateTime? FinishedAtUtc { get; init; }
    public DateTime? StopRequestedAtUtc { get; init; }

    /// <summary>Nulo = sem exclusão automática.</summary>
    public int? RetentionDays { get; init; }

    public CaptureSessionState State { get; init; }
    public string? StateReason { get; init; }
    public CaptureHealth Health { get; init; }
    public string? HealthMessage { get; init; }
    public long MessagesReceived { get; init; }
    public long MessagesPersisted { get; init; }
    public long EventsNormalized { get; init; }
    public long ParseFailures { get; init; }

    /// <summary>Descartadas por escolha do usuário (ex.: somente xinternal_data).</summary>
    public long MessagesExcluded { get; init; }

    /// <summary>Perdidas por fila cheia ou falha de gravação.</summary>
    public long MessagesLost { get; init; }

    public int Reconnections { get; init; }

    /// <summary>Presente somente enquanto o serviço executa a sessão.</summary>
    public LiveStatusDto? Live { get; init; }

    public static SessionDto From(CaptureSession s, CaptureLiveStatus? live, DateTime nowUtc) => new()
    {
        Id = s.Id,
        CameraId = s.CameraId,
        CameraName = s.Camera?.Name,
        Profile = s.Profile,
        Options = CaptureOptionsDto.From(CaptureOptions.FromJson(s.FiltersJson)),
        DurationMode = s.DurationMode,
        CreatedAtUtc = s.CreatedAtUtc,
        StartedAtUtc = s.StartedAtUtc,
        EndsAtUtc = s.EndsAtUtc,
        RemainingSeconds = s.State == CaptureSessionState.Running && s.EndsAtUtc is { } ends
            ? Math.Max(0, (long)(ends - nowUtc).TotalSeconds)
            : null,
        FinishedAtUtc = s.FinishedAtUtc,
        StopRequestedAtUtc = s.StopRequestedAtUtc,
        RetentionDays = s.RetentionDays,
        State = s.State,
        StateReason = s.StateReason,
        // O monitor reflete a saúde imediatamente; o banco recebe o valor no próximo flush.
        Health = live is not null && live.Health > s.Health ? live.Health : s.Health,
        HealthMessage = live is not null && live.Health > s.Health ? live.HealthMessage : s.HealthMessage,
        MessagesReceived = s.MessagesReceived,
        MessagesPersisted = s.MessagesPersisted,
        EventsNormalized = s.EventsNormalized,
        ParseFailures = s.ParseFailures,
        MessagesExcluded = s.MessagesExcluded,
        MessagesLost = s.MessagesLost,
        Reconnections = s.Reconnections,
        Live = live is null ? null : LiveStatusDto.From(live)
    };
}

/// <summary>Período contínuo de conexão.</summary>
public sealed record SegmentDto(long Id, DateTime ConnectedAtUtc, DateTime? DisconnectedAtUtc, string? DisconnectReason, DateTime? LastVerifiedAtUtc)
{
    public static SegmentDto From(ConnectionSegment s) => new(s.Id, s.ConnectedAtUtc, s.DisconnectedAtUtc, s.DisconnectReason, s.LastVerifiedAtUtc);
}

/// <summary>Lacuna ou falha observada.</summary>
public sealed record IncidentDto(long Id, CaptureIncidentType Type, long? ConnectionSegmentId, DateTime StartedAtUtc, DateTime? EndedAtUtc, string? Reason, long? AffectedRecords)
{
    public static IncidentDto From(CaptureIncident i) => new(i.Id, i.Type, i.ConnectionSegmentId, i.StartedAtUtc, i.EndedAtUtc, i.Reason, i.AffectedRecords);
}

/// <summary>Alteração do prazo de retenção de uma sessão.</summary>
public sealed record ChangeRetentionRequest
{
    [Range(1, 36500)]
    public int? RetentionDays { get; init; }

    public bool NoAutomaticDeletion { get; init; }

    /// <summary>Obrigatório para reduzir o prazo: <c>affectedMessages</c> devolvido pela prévia.</summary>
    [Range(0, long.MaxValue)]
    public long? ConfirmedAffectedMessages { get; init; }
}

/// <summary>Efeito de um prazo de retenção sobre a sessão.</summary>
public sealed record RetentionPreviewDto(
    int SessionId,
    int? CurrentRetentionDays,
    int? RetentionDays,
    bool IsReduction,
    DateTime? CutoffUtc,
    long AffectedMessages,
    long AffectedEvents,
    long AffectedBytes)
{
    public static RetentionPreviewDto From(RetentionPreview p) =>
        new(p.SessionId, p.CurrentRetentionDays, p.RetentionDays, p.IsReduction, p.CutoffUtc, p.AffectedMessages, p.AffectedEvents, p.AffectedBytes);
}
