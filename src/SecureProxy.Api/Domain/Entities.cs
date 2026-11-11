namespace SecureProxy.Api.Domain;

public enum ParameterLocation { Path, Query, Body }
public enum ParameterType { String, Integer, Boolean, Guid, Json }

public class Destination
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    public string BaseUrl { get; set; } = "";
    public bool IsActive { get; set; } = true;
    public int TimeoutMs { get; set; } = 10_000;
    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAtUtc { get; set; } = DateTime.UtcNow;
    public Guid ConcurrencyToken { get; set; } = Guid.NewGuid();
    public List<Operation> Operations { get; set; } = new();
}

/// <summary>Metadata only. KeyReference is the NAME of a secret, never the key itself.</summary>
public class EncryptionProfile
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    public string KeyReference { get; set; } = "";
    public string Algorithm { get; set; } = "AES-256-GCM";
    public bool IsActive { get; set; } = true;
}

public class Operation
{
    public int Id { get; set; }
    public string Key { get; set; } = "";
    public int DestinationId { get; set; }
    public Destination Destination { get; set; } = null!;
    public string Method { get; set; } = "GET";
    public string PathTemplate { get; set; } = "";
    public bool IsActive { get; set; } = true;
    public int MaxRequestBytes { get; set; } = 65_536;
    public int MaxResponseBytes { get; set; } = 5_242_880;
    public bool AllowUnknownParameters { get; set; }
    public bool EncryptionRequired { get; set; }
    public int? EncryptionProfileId { get; set; }
    public EncryptionProfile? EncryptionProfile { get; set; }
    public DateTime UpdatedAtUtc { get; set; } = DateTime.UtcNow;
    public Guid ConcurrencyToken { get; set; } = Guid.NewGuid();
    public List<ParameterRule> ParameterRules { get; set; } = new();
    public List<HeaderRule> HeaderRules { get; set; } = new();
}

public class ParameterRule
{
    public int Id { get; set; }
    public int OperationId { get; set; }
    public string Name { get; set; } = "";
    public ParameterLocation Location { get; set; }
    public ParameterType Type { get; set; }
    public bool Required { get; set; }
    public int? MaxLength { get; set; }
    public long? Min { get; set; }
    public long? Max { get; set; }
    public string? Pattern { get; set; }
}

public class HeaderRule
{
    public int Id { get; set; }
    public int OperationId { get; set; }
    public string HeaderName { get; set; } = "";
    public bool Required { get; set; }
}

/// <summary>Metadata only - never payloads, headers, keys or credentials.</summary>
public class RequestLog
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string CorrelationId { get; set; } = "";
    public string OperationKey { get; set; } = "";
    public int? DestinationId { get; set; }
    public DateTime StartedAtUtc { get; set; }
    public DateTime CompletedAtUtc { get; set; }
    public int DurationMs { get; set; }
    public bool Forwarded { get; set; }
    public int? UpstreamStatusCode { get; set; }
    public int ProxyStatusCode { get; set; }
    public string Outcome { get; set; } = "";
    public string Reason { get; set; } = "";
}

/// <summary>Which configuration changed, when, by whom. Never contains secrets.</summary>
public class ConfigurationChange
{
    public long Id { get; set; }
    public string EntityType { get; set; } = "";
    public string EntityKey { get; set; } = "";
    public DateTime ChangedAtUtc { get; set; }
    public string ChangedBy { get; set; } = "";
    public string Summary { get; set; } = "";
}
