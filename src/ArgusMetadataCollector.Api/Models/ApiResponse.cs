namespace RMTecnologia.ArgusMetadataCollector.Api.Models;

/// <summary>Envelope padrão das respostas da API.</summary>
public class ApiResponse<T>
{
    public bool Success { get; set; }

    /// <summary>Mensagem legível em português.</summary>
    public string Message { get; set; } = string.Empty;

    public T? Data { get; set; }

    /// <summary>Quantidade de itens em listas.</summary>
    public int? Count { get; set; }

    public string? TraceId { get; set; }

    public static ApiResponse<T> Ok(T data, string message = "", int? count = null) =>
        new() { Success = true, Data = data, Message = message, Count = count };

    public static ApiResponse<T> Fail(string message, T? data = default) =>
        new() { Success = false, Message = message, Data = data };
}
