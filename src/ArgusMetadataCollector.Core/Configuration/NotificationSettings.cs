namespace RMTecnologia.ArgusMetadataCollector.Core.Configuration;

/// <summary>Monitoramento das faixas e envio dos alertas (seção "Notifications" do appsettings.json).</summary>
/// <remarks>Remetente, connection string e destinatários são cadastrados pela interface, não aqui.</remarks>
public class NotificationSettings
{
    /// <summary>Intervalo entre verificações das docas, em segundos. Padrão: 15.</summary>
    public int PollSeconds { get; set; } = 15;

    /// <summary>Janela de eventos analisada a cada verificação, em horas. Padrão: 12.</summary>
    /// <remarks>Permanências mais longas que a janela não geram o alerta de liberação.</remarks>
    public int LookbackHours { get; set; } = 12;

    /// <summary>Trocas mais antigas que isto (ex.: serviço parado) não geram e-mail. Padrão: 15 minutos.</summary>
    public int LateGraceMinutes { get; set; } = 15;

    /// <summary>Tentativas de envio por alerta. Padrão: 5.</summary>
    public int MaxAttempts { get; set; } = 5;

    /// <summary>Tempo máximo de cada envio, em segundos. Padrão: 60.</summary>
    public int SendTimeoutSeconds { get; set; } = 60;
}
