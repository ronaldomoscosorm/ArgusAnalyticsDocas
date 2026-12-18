using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Npgsql;
using RMTecnologia.ArgusMetadataCollector.Core.Configuration;
using RMTecnologia.ArgusMetadataCollector.Core.Data;
using RMTecnologia.ArgusMetadataCollector.Core.Helpers;
using RMTecnologia.ArgusMetadataCollector.Core.Replication;
using RMTecnologia.ArgusMetadataCollector.Core.Security;

namespace RMTecnologia.ArgusMetadataCollector.Core.Shifts;

/// <summary>O Supabase não respondeu ou recusou a operação; a configuração de turnos não foi lida nem gravada.</summary>
public sealed class ShiftStoreUnavailableException : Exception
{
    public ShiftStoreUnavailableException(string message) : base(message) { }
}

/// <summary>Turnos e turmas, guardados no Supabase.</summary>
public interface IShiftConfigService
{
    /// <summary>Configuração, ajustes, histórico e a escala a partir de <paramref name="from"/> (padrão: hoje em Brasília).</summary>
    Task<ShiftConfigView> GetAsync(DateOnly? from, int days, CancellationToken cancellationToken = default);

    /// <summary>Grava a versão que vale a partir de <paramref name="validFrom"/>.</summary>
    /// <exception cref="ArgumentException">Configuração inválida.</exception>
    /// <exception cref="BusinessRuleException">Supabase não configurado ou sem as tabelas de turnos.</exception>
    /// <exception cref="ShiftStoreUnavailableException">Supabase fora do ar.</exception>
    Task<ShiftConfigVersion> SaveVersionAsync(DateOnly validFrom, ShiftConfig config, CancellationToken cancellationToken = default);

    Task<bool> DeleteVersionAsync(DateOnly validFrom, CancellationToken cancellationToken = default);

    /// <summary>Informa a turma que trabalhou em um turno de um dia. As turmas precisam ser do turno, na versão que vale nesse dia.</summary>
    Task<ShiftOverride> SaveOverrideAsync(DateOnly shiftDate, string shiftCode, IReadOnlyList<string> teams, string? note,
        CancellationToken cancellationToken = default);

    Task<bool> DeleteOverrideAsync(DateOnly shiftDate, string shiftCode, CancellationToken cancellationToken = default);
}

/// <inheritdoc />
public sealed class ShiftConfigService : IShiftConfigService
{
    public const int MaxPreviewDays = 62;
    private const string NotConfigured = "Configure a conexão com o Supabase (menu Supabase) para usar turnos e turmas: a configuração fica guardada lá.";
    private const string NotReady = "O Supabase ainda não tem as tabelas de turnos ou este acesso não pode gravar nelas. Rode docs/turnos-turmas.sql no Supabase.";

    private readonly CollectorDbContext _db;
    private readonly ISecretProtector _protector;
    private readonly ReplicationSettings _settings;
    private readonly TimeProvider _time;
    private readonly ILogger<ShiftConfigService> _logger;

    public ShiftConfigService(CollectorDbContext db, ISecretProtector protector, IOptions<ReplicationSettings> settings, TimeProvider time,
        ILogger<ShiftConfigService> logger)
    {
        _db = db ?? throw new ArgumentNullException(nameof(db));
        _protector = protector ?? throw new ArgumentNullException(nameof(protector));
        _settings = settings?.Value ?? throw new ArgumentNullException(nameof(settings));
        _time = time ?? throw new ArgumentNullException(nameof(time));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <inheritdoc />
    public async Task<ShiftConfigView> GetAsync(DateOnly? from, int days, CancellationToken cancellationToken = default)
    {
        var start = from ?? Today();
        var length = Math.Clamp(days <= 0 ? 14 : days, 1, MaxPreviewDays);
        try
        {
            return await WithStoreAsync(async store =>
            {
                var versions = await store.LoadVersionsAsync(cancellationToken);
                var overrides = await store.LoadOverridesAsync(start.AddDays(-1), cancellationToken);
                var log = await store.LoadLogAsync(cancellationToken);
                return new ShiftConfigView(true, null, versions, overrides, log, ShiftCalculator.Preview(versions, overrides, start, length));
            }, cancellationToken);
        }
        catch (Exception ex) when (ex is BusinessRuleException or ShiftStoreUnavailableException)
        {
            return new ShiftConfigView(false, ex.Message, Array.Empty<ShiftConfigVersion>(), Array.Empty<ShiftOverride>(), Array.Empty<ShiftLogEntry>(),
                Array.Empty<ShiftAssignment>());
        }
    }

    /// <inheritdoc />
    public async Task<ShiftConfigVersion> SaveVersionAsync(DateOnly validFrom, ShiftConfig config, CancellationToken cancellationToken = default)
    {
        var clean = ShiftCalculator.Normalize(config);
        await WithStoreAsync(async store => { await store.SaveVersionAsync(validFrom, clean, cancellationToken); return true; }, cancellationToken);
        _logger.LogInformation("Turnos: configuração gravada no Supabase, válida a partir de {ValidFrom}, {Shifts} turno(s)", validFrom, clean.Shifts.Count);
        return new ShiftConfigVersion(validFrom, clean, _time.GetUtcNow().UtcDateTime);
    }

    /// <inheritdoc />
    public async Task<bool> DeleteVersionAsync(DateOnly validFrom, CancellationToken cancellationToken = default)
    {
        var deleted = await WithStoreAsync(store => store.DeleteVersionAsync(validFrom, cancellationToken), cancellationToken);
        if (deleted)
            _logger.LogInformation("Turnos: configuração de {ValidFrom} excluída do Supabase", validFrom);
        return deleted;
    }

    /// <inheritdoc />
    public async Task<ShiftOverride> SaveOverrideAsync(DateOnly shiftDate, string shiftCode, IReadOnlyList<string> teams, string? note,
        CancellationToken cancellationToken = default)
    {
        var code = (shiftCode ?? "").Trim().ToUpperInvariant();
        var chosen = (teams ?? Array.Empty<string>()).Select(t => (t ?? "").Trim()).Where(t => t.Length > 0).ToList();
        var text = string.IsNullOrWhiteSpace(note) ? null : note.Trim();
        if (chosen.Count == 0)
            throw new ArgumentException("Informe a turma que trabalhou. Para voltar à escala padrão, remova o ajuste.");
        if (text is { Length: > 200 })
            throw new ArgumentException("A observação aceita até 200 caracteres.");

        await WithStoreAsync(async store =>
        {
            var version = ShiftCalculator.VersionFor(await store.LoadVersionsAsync(cancellationToken), shiftDate)
                ?? throw new ArgumentException($"Não há configuração de turnos válida em {shiftDate:dd/MM/yyyy}.");
            var shift = version.Config.Shifts.FirstOrDefault(s => s.Code == code)
                ?? throw new ArgumentException($"O turno {code} não existe na configuração de {shiftDate:dd/MM/yyyy}.");
            var names = new List<string>();
            foreach (var team in chosen)
                names.Add(shift.Teams.FirstOrDefault(t => string.Equals(t, team, StringComparison.OrdinalIgnoreCase))
                    ?? throw new ArgumentException($"A turma {team} não pertence ao turno {shift.Name}."));
            chosen = names.Distinct(StringComparer.Ordinal).ToList();
            await store.SaveOverrideAsync(shiftDate, code, chosen, text, cancellationToken);
            return true;
        }, cancellationToken);
        _logger.LogInformation("Turnos: ajuste gravado no Supabase para {Date}, turno {Shift}: {Teams}", shiftDate, code, string.Join(", ", chosen));
        return new ShiftOverride(shiftDate, code, chosen, text, _time.GetUtcNow().UtcDateTime);
    }

    /// <inheritdoc />
    public Task<bool> DeleteOverrideAsync(DateOnly shiftDate, string shiftCode, CancellationToken cancellationToken = default) =>
        WithStoreAsync(store => store.DeleteOverrideAsync(shiftDate, (shiftCode ?? "").Trim().ToUpperInvariant(), cancellationToken), cancellationToken);

    private DateOnly Today() => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(_time.GetUtcNow(), BrazilTime.SaoPaulo).DateTime);

    private async Task<T> WithStoreAsync<T>(Func<ShiftStore, Task<T>> action, CancellationToken cancellationToken)
    {
        var target = await _db.ReplicationTargets.AsNoTracking().FirstOrDefaultAsync(cancellationToken);
        if (target?.ProtectedConnectionString is null)
            throw new BusinessRuleException(NotConfigured);

        var connectionString = Encoding.UTF8.GetString(_protector.Unprotect(target.ProtectedConnectionString));
        try
        {
            await using var dataSource = PostgresTarget.CreateDataSource(connectionString, target.RootCertificatePem, _settings.CommandTimeoutSeconds);
            var store = new ShiftStore(dataSource, target.CollectorId);
            if (!await store.IsReadyAsync(cancellationToken))
            {
                // Com permissão para criar, a estrutura do esquema argus (que inclui as tabelas de turnos) é criada agora.
                await new ReplicaWriter(dataSource, target.CollectorId).EnsureSchemaAsync(cancellationToken);
                if (!await store.IsReadyAsync(cancellationToken))
                    throw new BusinessRuleException(NotReady);
            }
            return await action(store);
        }
        catch (Exception ex) when (ex is NpgsqlException or TimeoutException or System.Security.Authentication.AuthenticationException
                                       or System.Net.Sockets.SocketException or IOException
                                   || (ex is OperationCanceledException && ex.InnerException is TimeoutException))
        {
            var message = PostgresTarget.Sanitize(ex.Message, connectionString);
            _logger.LogWarning("Turnos: o Supabase em {Target} não respondeu: {Error}", target.DisplayTarget, message);
            throw new ShiftStoreUnavailableException($"Não foi possível falar com o Supabase: {message}");
        }
    }
}
