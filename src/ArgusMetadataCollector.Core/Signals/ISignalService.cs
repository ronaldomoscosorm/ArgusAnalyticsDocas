namespace RMTecnologia.ArgusMetadataCollector.Core.Signals;

/// <summary>Acende no sinalizador de cada doca (ex.: Axis D4200-VE) o perfil da faixa atual, só com o banco local.</summary>
public interface ISignalService
{
    /// <summary>Docas com vínculo vigente, sinalizador configurado e situação.</summary>
    Task<SignalOverview> GetAsync(CancellationToken cancellationToken = default);

    /// <summary>Configura o sinalizador de uma doca.</summary>
    /// <exception cref="ArgumentException">Doca, aparelho ou perfil inválido.</exception>
    /// <exception cref="KeyNotFoundException">Aparelho inexistente.</exception>
    Task<SignalOverview> UpdateAsync(string dockCode, SignalOptions options, CancellationToken cancellationToken = default);

    /// <summary>Remove a configuração. Só é aceito com o sinalizador desligado e apagado pelo coletor.</summary>
    /// <exception cref="BusinessRuleException">Ainda há um perfil aceso pelo coletor.</exception>
    /// <exception cref="KeyNotFoundException">Doca sem sinalizador.</exception>
    Task<SignalOverview> RemoveAsync(string dockCode, CancellationToken cancellationToken = default);

    /// <summary>Perfis cadastrados no aparelho.</summary>
    /// <exception cref="SignalException">O aparelho recusou ou não respondeu.</exception>
    Task<IReadOnlyList<string>> ListProfilesAsync(int cameraId, CancellationToken cancellationToken = default);

    /// <summary>Confere se os perfis configurados existem no aparelho e, ligado, aplica a cor atual na hora.</summary>
    /// <exception cref="SignalException">O aparelho recusou, não respondeu ou não tem algum perfil.</exception>
    Task<string> TestAsync(string dockCode, CancellationToken cancellationToken = default);

    /// <summary>Executa um ciclo: envia só o que mudou e confere periodicamente. Falha em um aparelho não afeta os outros.</summary>
    Task RunOnceAsync(CancellationToken cancellationToken = default);
}

/// <summary>Configuração do sinalizador de uma doca.</summary>
/// <param name="CameraId">Aparelho cadastrado em Câmeras.</param>
/// <param name="Enabled">Ligado. Desligado, o coletor apaga o perfil que acendeu.</param>
/// <param name="FreeProfile">Perfil da doca livre.</param>
/// <param name="NoDataProfile">Perfil sem dados confiáveis; vazio = apagar.</param>
/// <param name="LevelProfiles">Perfil por faixa; faixa ausente usa "&lt;faixa&gt; fixo".</param>
public sealed record SignalOptions(int CameraId, bool Enabled, string FreeProfile, string? NoDataProfile, IReadOnlyDictionary<string, string> LevelProfiles);

/// <summary>Situação de um sinalizador.</summary>
public enum SignalState
{
    /// <summary>Desligado e apagado.</summary>
    Disabled = 0,

    /// <summary>Ainda não enviado.</summary>
    Pending = 1,
    Updated = 2,
    Failed = 3
}

/// <summary>Doca na tela de sinalizadores.</summary>
/// <param name="DockCode">Doca.</param>
/// <param name="Situation">Livre, nome da faixa, Sem dados ou Desativada.</param>
/// <param name="Options">Configuração; nula = sem sinalizador.</param>
/// <param name="DeviceName">Nome do aparelho em Câmeras.</param>
/// <param name="DesiredProfile">Perfil que deve estar aceso agora; nulo = apagado.</param>
/// <param name="AppliedProfile">Perfil aceso pelo coletor.</param>
/// <param name="AppliedAtUtc">Quando foi aceso.</param>
/// <param name="State">Situação no aparelho.</param>
/// <param name="LastError">Falha atual.</param>
/// <param name="NextAttemptUtc">Próxima tentativa após falha.</param>
public sealed record DockSignalView(string DockCode, string Situation, SignalOptions? Options, string? DeviceName, string? DesiredProfile,
    string? AppliedProfile, DateTime? AppliedAtUtc, SignalState State, string? LastError, DateTime? NextAttemptUtc);

/// <summary>Aparelho que pode ser escolhido.</summary>
public sealed record SignalDevice(int CameraId, string Name, string Host);

/// <summary>Tela de sinalizadores.</summary>
/// <param name="Docks">Docas com vínculo vigente e as que têm sinalizador configurado.</param>
/// <param name="Devices">Aparelhos cadastrados em Câmeras.</param>
/// <param name="Levels">Faixas de <c>DockStays:Levels</c>, em ordem.</param>
public sealed record SignalOverview(IReadOnlyList<DockSignalView> Docks, IReadOnlyList<SignalDevice> Devices, IReadOnlyList<string> Levels);
