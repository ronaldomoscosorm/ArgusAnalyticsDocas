namespace RMTecnologia.ArgusMetadataCollector.Core.Parsing;

/// <summary>Documento de metadados inválido ou fora dos limites aceitos.</summary>
public class MetadataParseException : Exception
{
    public MetadataParseException(string message, Exception? innerException = null) : base(message, innerException)
    {
    }
}
