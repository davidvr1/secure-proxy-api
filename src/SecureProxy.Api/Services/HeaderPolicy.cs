using SecureProxy.Api.Common;
using SecureProxy.Api.Config;

namespace SecureProxy.Api.Services;

/// <summary>Explicit allow-list per operation. Sensitive and hop-by-hop headers are never forwarded, even if misconfigured.</summary>
public static class HeaderPolicy
{
    private static readonly HashSet<string> NeverForward = new(StringComparer.OrdinalIgnoreCase)
    {
        "Authorization", "Proxy-Authorization", "Cookie", "Set-Cookie", "Host",
        "Connection", "Keep-Alive", "Proxy-Connection", "TE", "Trailer", "Transfer-Encoding", "Upgrade", "Expect",
        "Content-Length", "Content-Type", "Content-Encoding", "Accept", "Accept-Encoding",
        "Forwarded", "X-Forwarded-For", "X-Forwarded-Host", "X-Forwarded-Proto", "X-Real-IP", "X-Correlation-Id"
    };

    public static List<KeyValuePair<string, string>> Select(OperationConfig op, IHeaderDictionary incoming)
    {
        var result = new List<KeyValuePair<string, string>>();
        foreach (var rule in op.Headers)
        {
            if (NeverForward.Contains(rule.Name)) continue;

            var value = incoming[rule.Name].ToString();
            if (string.IsNullOrWhiteSpace(value))
            {
                if (rule.Required) throw Reject.Invalid($"Missing required header '{rule.Name}'.");
                continue;
            }
            if (value.Length > 1024 || value.Any(char.IsControl))
                throw Reject.Invalid($"Header '{rule.Name}' is invalid.");

            result.Add(new KeyValuePair<string, string>(rule.Name, value));
        }
        return result;
    }
}
