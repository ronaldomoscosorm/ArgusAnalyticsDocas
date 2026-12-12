namespace RMTecnologia.ArgusMetadataCollector.Core.Parsing;

/// <summary>Interpreta documentos ONVIF MetadataStream (eventos e frames de cena).</summary>
public interface IOnvifMetadataParser
{
    /// <summary>Versão do parser, gravada em cada mensagem processada.</summary>
    string Version { get; }

    /// <summary>Interpreta o payload original sem alterá-lo.</summary>
    /// <exception cref="MetadataParseException">XML inválido, com DTD, ou acima do limite de tamanho.</exception>
    ParsedMetadataDocument Parse(ReadOnlyMemory<byte> payload);
}
