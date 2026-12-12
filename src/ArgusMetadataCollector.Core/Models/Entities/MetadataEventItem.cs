namespace RMTecnologia.ArgusMetadataCollector.Core.Models.Entities;

/// <summary>Item de Source/Key/Data de uma notificação, na ordem original.</summary>
/// <remarks>Nomes repetidos são preservados como linhas distintas.</remarks>
public class MetadataEventItem
{
    public long Id { get; set; }
    public long MetadataEventId { get; set; }
    public MetadataEvent? MetadataEvent { get; set; }
    public MessageItemGroup Group { get; set; }
    public int Ordinal { get; set; }
    public string Name { get; set; } = string.Empty;

    /// <summary>Valor original. Nulo quando o atributo Value não existe; vazio quando veio vazio.</summary>
    public string? Value { get; set; }

    /// <summary>Verdadeiro para tt:ElementItem (Value contém o XML interno).</summary>
    public bool IsElementItem { get; set; }
}
