using RMTecnologia.ArgusMetadataCollector.Core.Parsing;

namespace RMTecnologia.ArgusMetadataCollector.Core.Services;

/// <summary>Gera os registros normalizados de uma mensagem bruta já persistida.</summary>
public interface IMessageProcessingService
{
    /// <summary>
    /// Interpreta a mensagem e substitui seus registros normalizados em uma transação.
    /// </summary>
    /// <remarks>
    /// Idempotente: reprocessar a mesma mensagem produz o mesmo conjunto de registros.
    /// Em falha de parsing o payload é mantido e o erro fica em <c>RawMessage.ParseError</c>.
    /// </remarks>
    /// <param name="rawMessageId">Mensagem a processar.</param>
    /// <param name="preParsed">Resultado já interpretado do mesmo payload, para evitar novo parsing.</param>
    /// <param name="cancellationToken">Cancelamento.</param>
    /// <returns>Quantidade de registros normalizados gerados.</returns>
    Task<int> ProcessAsync(long rawMessageId, ParsedMetadataDocument? preParsed = null, CancellationToken cancellationToken = default);
}
