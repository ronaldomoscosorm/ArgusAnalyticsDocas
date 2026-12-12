namespace RMTecnologia.ArgusMetadataCollector.Core;

/// <summary>Operação recusada por regra de negócio (conflito com o estado atual). A mensagem é exibível ao usuário.</summary>
public class BusinessRuleException : InvalidOperationException
{
    public BusinessRuleException(string message) : base(message)
    {
    }
}
