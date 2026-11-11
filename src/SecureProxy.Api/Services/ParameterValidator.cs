using System.Text.Json;
using System.Text.RegularExpressions;
using SecureProxy.Api.Common;
using SecureProxy.Api.Config;
using SecureProxy.Api.Domain;

namespace SecureProxy.Api.Services;

public sealed record ValidatedParameters(
    IReadOnlyDictionary<string, string> Path,
    IReadOnlyList<KeyValuePair<string, string>> Query,
    IReadOnlyDictionary<string, JsonElement> Body);

public static class ParameterValidator
{
    private const string UrlIdKey = "urlId";
    private const int DefaultMaxStringLength = 256;
    private static readonly TimeSpan RegexTimeout = TimeSpan.FromMilliseconds(100);

    private static readonly Regex SafeId = new(@"^[A-Za-z0-9_-]{1,64}\z", RegexOptions.CultureInvariant, RegexTimeout);   // \z, not $: '$' would accept a trailing '\n'
    private static readonly Regex SafeSegment = new(@"^[A-Za-z0-9._~-]{1,128}\z", RegexOptions.CultureInvariant, RegexTimeout);

    public static ValidatedParameters Validate(OperationConfig op, JsonElement payload)
    {
        if (payload.ValueKind != JsonValueKind.Object) throw Reject.Invalid("Payload must be a JSON object.");

        var props = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        foreach (var p in payload.EnumerateObject())
            if (!props.TryAdd(p.Name, p.Value)) throw Reject.Invalid("Duplicate parameter in payload.");

        // Contract: the payload must always contain 'urlId'.
        if (!props.TryGetValue(UrlIdKey, out var urlId) || urlId.ValueKind == JsonValueKind.Null)
            throw Reject.Invalid("'urlId' is required.");

        var rules = op.Parameters.ToDictionary(r => r.Name, StringComparer.Ordinal);

        // With no explicit rule, urlId must still be a safe identifier.
        if (!rules.ContainsKey(UrlIdKey) && !SafeId.IsMatch(ScalarText(urlId) ?? ""))
            throw Reject.Invalid("'urlId' is invalid.");

        var path = new Dictionary<string, string>(StringComparer.Ordinal);
        var query = new List<KeyValuePair<string, string>>();
        var body = new Dictionary<string, JsonElement>(StringComparer.Ordinal);

        foreach (var rule in op.Parameters)
        {
            if (!props.TryGetValue(rule.Name, out var value) || value.ValueKind == JsonValueKind.Null)
            {
                if (rule.Required) throw Reject.Invalid($"Missing required parameter '{rule.Name}'.");
                continue;
            }

            var text = ValidateValue(rule, value);
            switch (rule.Location)
            {
                case ParameterLocation.Path:
                    if (!IsSafeSegment(text)) throw Reject.Invalid($"Parameter '{rule.Name}' contains characters that are not allowed in a path.");
                    path[rule.Name] = text;
                    break;
                case ParameterLocation.Query:
                    query.Add(new KeyValuePair<string, string>(rule.Name, text));
                    break;
                case ParameterLocation.Body:
                    body[rule.Name] = value.Clone();
                    break;
            }
        }

        foreach (var (name, value) in props)
        {
            if (name == UrlIdKey || rules.ContainsKey(name)) continue;
            if (!op.AllowUnknownParameters) throw Reject.Invalid("The request contains parameters that are not allowed.");
            if (MethodPolicy.HasBody(op.Method)) body[name] = value.Clone();   // otherwise silently dropped
        }

        return new ValidatedParameters(path, query, body);
    }

    private static string ValidateValue(ParameterRuleConfig rule, JsonElement v)
    {
        switch (rule.Type)
        {
            case ParameterType.String:
            {
                if (v.ValueKind != JsonValueKind.String) throw Invalid(rule);
                var s = v.GetString() ?? "";
                if (s.Length > (rule.MaxLength ?? DefaultMaxStringLength) || s.Any(char.IsControl)) throw Invalid(rule);
                if (!string.IsNullOrEmpty(rule.Pattern))
                {
                    try
                    {
                        if (!Regex.IsMatch(s, rule.Pattern, RegexOptions.CultureInvariant, RegexTimeout)) throw Invalid(rule);
                    }
                    catch (RegexMatchTimeoutException) { throw Invalid(rule); }
                }
                return s;
            }
            case ParameterType.Integer:
            {
                if (v.ValueKind != JsonValueKind.Number || !v.TryGetInt64(out var n)) throw Invalid(rule);
                if (n < (rule.Min ?? long.MinValue) || n > (rule.Max ?? long.MaxValue)) throw Invalid(rule);
                return n.ToString(System.Globalization.CultureInfo.InvariantCulture);
            }
            case ParameterType.Boolean:
                if (v.ValueKind is not (JsonValueKind.True or JsonValueKind.False)) throw Invalid(rule);
                return v.GetBoolean() ? "true" : "false";
            case ParameterType.Guid:
            {
                if (v.ValueKind != JsonValueKind.String || !Guid.TryParse(v.GetString(), out var g)) throw Invalid(rule);
                return g.ToString("D");
            }
            case ParameterType.Json:
                if (rule.Location != ParameterLocation.Body) throw Reject.Misconfigured();
                return v.GetRawText();
            default:
                throw Reject.Misconfigured();
        }
    }

    private static ProxyRejectException Invalid(ParameterRuleConfig rule) => Reject.Invalid($"Parameter '{rule.Name}' is invalid.");

    private static string? ScalarText(JsonElement v) => v.ValueKind switch
    {
        JsonValueKind.String => v.GetString(),
        JsonValueKind.Number => v.GetRawText(),
        JsonValueKind.True => "true",
        JsonValueKind.False => "false",
        _ => null
    };

    /// <summary>Allow-list for a single path segment. Blocks '/', '\', '%', '..', '.', whitespace and control chars.</summary>
    private static bool IsSafeSegment(string s) => s != "." && s != ".." && SafeSegment.IsMatch(s);
}
