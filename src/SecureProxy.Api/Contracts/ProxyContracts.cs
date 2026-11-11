using System.Text.Json;

namespace SecureProxy.Api.Contracts;

/// <summary>
/// Strict envelope. Any property other than these is rejected, so a caller cannot smuggle
/// url / method / path / headers into the request.
/// </summary>
public sealed class ProxyRequest
{
    public string? ClientId { get; set; }
    public JsonElement? Json { get; set; }
    public EncryptedPayload? EncryptedPayload { get; set; }
}

public sealed class EncryptedPayload
{
    public string? Nonce { get; set; }
    public string? Ciphertext { get; set; }
    public string? Tag { get; set; }
}

public sealed record ProxyError(string Code, string Message, string CorrelationId);
public sealed record ProxyCall(byte[] Body, string? ContentType, IHeaderDictionary Headers, string CorrelationId, bool BodyTooLarge);
public sealed record ProxyResult(int StatusCode, string Source, byte[]? Body, string? ContentType, ProxyError? Error);
