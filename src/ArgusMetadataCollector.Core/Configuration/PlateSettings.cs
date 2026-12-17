namespace RMTecnologia.ArgusMetadataCollector.Core.Configuration;

/// <summary>Leituras de placa do AXIS License Plate Verifier (seção <c>Plates</c>).</summary>
/// <remarks>
/// As leituras vêm do mesmo stream de eventos ONVIF das outras câmeras: a sessão de coleta da câmera do LPV precisa receber o tópico do
/// aplicativo (sem filtro de tópico, ou com o tópico do LPV no filtro). Os nomes dos campos variam com a versão do aplicativo, por isso
/// ficam configuráveis: vale o primeiro nome encontrado, sem diferenciar maiúsculas, procurando em Data, depois Key, depois Source.
/// </remarks>
public class PlateSettings
{
    /// <summary>Liga a separação das leituras de placa (padrão ligado). Desligado, os eventos continuam gravados como os demais.</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>Trechos que identificam o tópico do LPV (qualquer um, sem diferenciar maiúsculas).</summary>
    public List<string> TopicContains { get; set; } = new() { "ALPV", "LicensePlate" };

    /// <summary>
    /// Ignora eventos <c>Initialized</c>: são o estado atual enviado quando a coleta conecta, não uma leitura nova (padrão verdadeiro).
    /// </summary>
    public bool IgnoreInitialized { get; set; } = true;

    public List<string> PlateItems { get; set; } = new() { "plate", "plateText", "plate_text", "plateUtf8", "licensePlate", "license_plate", "plateNumber", "registration", "text" };
    public List<string> CountryItems { get; set; } = new() { "country", "plateCountry", "countryCode" };
    public List<string> RegionItems { get; set; } = new() { "region", "plateRegion", "state" };
    public List<string> AreaItems { get; set; } = new() { "roi", "roiId", "roi_id", "area", "areaId", "aoi", "zone", "lane" };
    public List<string> DirectionItems { get; set; } = new() { "direction", "carDirection", "vehicleDirection" };
    public List<string> ListItems { get; set; } = new() { "list", "listName", "plateList", "accessList", "access" };
    public List<string> ConfidenceItems { get; set; } = new() { "confidence", "plateConfidence", "score" };
    public List<string> VehicleIdItems { get; set; } = new() { "carId", "car_id", "vehicleId", "trackId", "objectId" };
    public List<string> EventTypeItems { get; set; } = new() { "eventType", "event_type", "packetType", "lprEventType" };

    /// <summary>
    /// Janela, em segundos, para ligar uma placa lida numa doca à permanência: vale a leitura mais recente até este tempo antes da
    /// entrada; sem ela, a primeira leitura depois da entrada, até este tempo e antes da saída (padrão 300 s).
    /// </summary>
    public int StayMatchWindowSeconds { get; set; } = 300;

    /// <summary>Duração da coleta iniciada pela leitura de placa numa doca sem coleta em andamento (padrão 120 min).</summary>
    public int TriggeredCaptureMinutes { get; set; } = 120;

    /// <summary>Intervalo de verificação das leituras novas para iniciar coletas (padrão 2 s).</summary>
    public int TriggerIntervalSeconds { get; set; } = 2;
}
