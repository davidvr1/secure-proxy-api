using System.Text;
using System.Text.RegularExpressions;
using SecureProxy.Api.Common;
using SecureProxy.Api.Config;

namespace SecureProxy.Api.Services;

public static class UpstreamUriBuilder
{
    private static readonly Regex Placeholder = new(@"\{([A-Za-z0-9_]+)\}", RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));

    /// <summary>
    /// Builds the upstream URI ONLY from trusted configuration plus already-validated values.
    /// Final defence: the resulting URI must have the same origin as the destination and stay under its base path.
    /// </summary>
    public static Uri Build(OperationConfig op, ValidatedParameters p)
    {
        // Data protection: destinations must use TLS.
        if (!Uri.TryCreate(op.BaseUrl, UriKind.Absolute, out var baseUri) || baseUri.Scheme != Uri.UriSchemeHttps)
            throw Reject.Misconfigured();

        if (op.PathTemplate.Contains("..", StringComparison.Ordinal) || op.PathTemplate.Contains('\\'))
            throw Reject.Misconfigured();

        var baseWithSlash = baseUri.AbsoluteUri.EndsWith('/') ? baseUri : new Uri(baseUri.AbsoluteUri + "/");

        var path = Placeholder.Replace(op.PathTemplate.TrimStart('/'), m =>
        {
            if (!p.Path.TryGetValue(m.Groups[1].Value, out var v)) throw Reject.Misconfigured();
            return Uri.EscapeDataString(v);
        });

        var sb = new StringBuilder(path);
        if (p.Query.Count > 0)
        {
            sb.Append('?');
            sb.Append(string.Join('&', p.Query.Select(q => $"{Uri.EscapeDataString(q.Key)}={Uri.EscapeDataString(q.Value)}")));
        }

        var result = new Uri(baseWithSlash, sb.ToString());

        var sameOrigin = string.Equals(
            result.GetLeftPart(UriPartial.Authority), baseUri.GetLeftPart(UriPartial.Authority), StringComparison.OrdinalIgnoreCase);
        if (!sameOrigin || !result.AbsolutePath.StartsWith(baseWithSlash.AbsolutePath, StringComparison.Ordinal))
            throw new ProxyRejectException(400, "InvalidRequest", "The request could not be mapped to an allowed destination.");

        return result;
    }
}
