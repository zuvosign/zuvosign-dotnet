using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;

namespace ZuvoSign;

/// <summary>The raw answer of a call: status, headers and request id.</summary>
public sealed class LastResponse
{
    internal LastResponse(int status, IReadOnlyDictionary<string, string> headers, string method, string url)
    {
        Status = status;
        Headers = headers;
        Method = method;
        Url = url;
    }

    /// <summary>The HTTP status.</summary>
    public int Status { get; }

    /// <summary>Every header of the answer, looked up without regard to case.</summary>
    public IReadOnlyDictionary<string, string> Headers { get; }

    /// <summary>The method that was sent.</summary>
    public string Method { get; }

    /// <summary>The URL that was asked (it never holds the key).</summary>
    public string Url { get; }

    /// <summary>The Request-Id header (req_...). Give it to support when something looks wrong.</summary>
    public string? RequestId => Headers.TryGetValue("request-id", out var v) ? v : null;

    /// <summary>True when the API gave back the stored answer of an earlier request with the same Idempotency-Key.</summary>
    public bool IdempotentReplayed => Headers.TryGetValue("idempotent-replayed", out var v) && string.Equals(v, "true", StringComparison.OrdinalIgnoreCase);

    /// <inheritdoc />
    public override string ToString() => $"LastResponse(Status={Status}, RequestId={RequestId})";

    internal static IReadOnlyDictionary<string, string> HeadersOf(HttpResponseMessage response)
    {
        var all = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var h in response.Headers.Concat(response.Content.Headers))
        {
            var value = string.Join(", ", h.Value);
            all[h.Key.ToLowerInvariant()] = all.TryGetValue(h.Key, out var before) ? before + ", " + value : value;
        }

        return all;
    }
}
