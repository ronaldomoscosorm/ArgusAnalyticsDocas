namespace RMTecnologia.ArgusMetadataCollector.Core.Configuration;

/// <summary>Limites do parser XML (seção "Parser" do appsettings.json).</summary>
public class ParserSettings
{
    /// <summary>
    /// Tamanho máximo de um documento, em bytes. Padrão: 32 MB.
    /// </summary>
    /// <remarks>
    /// Os XMLs exportados pelo Metadata Monitor chegam a alguns MB por causa do SVG de xinternal_data.
    /// Mensagens ao vivo são bem menores; o limite protege contra documentos anômalos.
    /// </remarks>
    public int MaxDocumentBytes { get; set; } = 32 * 1024 * 1024;
}
