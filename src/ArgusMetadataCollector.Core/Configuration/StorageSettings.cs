namespace RMTecnologia.ArgusMetadataCollector.Core.Configuration;

/// <summary>Armazenamento local (seção "Storage" do appsettings.json).</summary>
public class StorageSettings
{
    /// <summary>Caminho do arquivo SQLite. Relativo ao diretório do executável quando não absoluto.</summary>
    public string DatabasePath { get; set; } = "data/collector.db";

    /// <summary>Timeout, em milissegundos, para aguardar bloqueio de escrita no SQLite.</summary>
    public int BusyTimeoutMs { get; set; } = 5000;
}
