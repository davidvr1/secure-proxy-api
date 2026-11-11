namespace SecureProxy.Api.Common;

/// <summary>A deliberate, safe-to-expose rejection. Thrown BEFORE anything reaches the upstream.</summary>
public sealed class ProxyRejectException : Exception
{
    public int Status { get; }
    public string Code { get; }
    public string Outcome { get; }

    public ProxyRejectException(int status, string code, string message, string outcome = "Rejected")
        : base(message)
    {
        Status = status;
        Code = code;
        Outcome = outcome;
    }
}

public sealed class ConfigUnavailableException(Exception inner) : Exception("Configuration store unavailable.", inner);
public sealed class KeyUnavailableException() : Exception("Encryption key unavailable.");

public static class Reject
{
    public static ProxyRejectException Invalid(string message) => new(400, "InvalidRequest", message);

    public static ProxyRejectException Misconfigured() =>
        new(500, "OperationMisconfigured", "The operation is not configured correctly.", "ProxyFailure");
}

public static class MethodPolicy
{
    public static readonly HashSet<string> Allowed = new(StringComparer.Ordinal) { "GET", "POST", "PUT", "PATCH", "DELETE" };
    public static bool HasBody(string method) => method is "POST" or "PUT" or "PATCH";
}
