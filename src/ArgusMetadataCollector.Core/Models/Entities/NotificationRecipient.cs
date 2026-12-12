namespace RMTecnologia.ArgusMetadataCollector.Core.Models.Entities;

/// <summary>Destinatário dos alertas de uma doca; <see cref="DockCode"/> nulo = lista geral, usada pelas docas sem lista própria.</summary>
public class NotificationRecipient
{
    public int Id { get; set; }
    public string? DockCode { get; set; }
    public string Address { get; set; } = string.Empty;
}
