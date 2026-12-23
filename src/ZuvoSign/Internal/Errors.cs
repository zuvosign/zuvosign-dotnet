using System;
using System.Collections.Generic;
using System.Text;
using System.Text.Json;

namespace ZuvoSign;

/// <summary>Everything an error answer says, before it becomes an exception.</summary>
internal sealed class ErrorInfo
{
    public string Message { get; set; } = "";

    public int? Status { get; set; }

    public string? Type { get; set; }

    public string? Code { get; set; }

    public string? Param { get; set; }

    public string? RequestId { get; set; }

    public string? DocUrl { get; set; }

    public TimeSpan? RetryAfter { get; set; }

    public string? Body { get; set; }

    public JsonElement? BodyJson { get; set; }

    public IReadOnlyDictionary<string, string>? Headers { get; set; }
}

/// <summary>The same class rules as the Python and Node libraries.</summary>
internal static class Errors
{
    public const string EventsFeedOff = "The events feed is not open for your account yet. Webhooks still deliver every event. Write to ZuvoSign to have the feed opened.";

    private static readonly Dictionary<int, string> TypeByStatus = new()
    {
        [400] = "invalid_request_error",
        [401] = "authentication_error",
        [402] = "plan_limit_error",
        [403] = "permission_error",
        [404] = "invalid_request_error",
        [409] = "invalid_request_error",
        [413] = "invalid_request_error",
        [415] = "invalid_request_error",
        [422] = "invalid_request_error",
        [429] = "rate_limit_error",
    };

    /// <summary>One exception from an answer: the API's error shape when it is there, else a plain error with code http_&lt;status&gt;.</summary>
    public static ZuvoSignApiException FromResponse(int status, byte[] content, IReadOnlyDictionary<string, string> headers, TimeSpan? retryAfter)
    {
        JsonElement? json = null;
        if (content.Length > 0)
        {
            try
            {
                using var doc = JsonDocument.Parse(content);
                json = doc.RootElement.Clone();
            }
            catch (JsonException)
            {
                json = null;
            }
        }

        var info = new ErrorInfo { Status = status, RetryAfter = retryAfter, Headers = headers, BodyJson = json };
        if (json is { ValueKind: JsonValueKind.Object } root
            && root.TryGetProperty("error", out var err) && err.ValueKind == JsonValueKind.Object
            && Str(err, "code") is string code && Str(err, "message") is string message)
        {
            info.Code = code;
            info.Type = Str(err, "type");
            info.Param = Str(err, "param");
            info.RequestId = Str(err, "request_id");
            info.DocUrl = Str(err, "doc_url");
            info.Message = $"[{status}] {message}";
            info.Body = Encoding.UTF8.GetString(content);
        }
        else
        {
            info.Code = $"http_{status}";
            info.Type = TypeByStatus.TryGetValue(status, out var t) ? t : "api_error";
            headers.TryGetValue("content-type", out var ctype);
            var kind = (ctype ?? "").Split(';')[0].Trim();
            info.Message = $"[{status}] The API answered with HTTP {status} and a body that is not its error shape ({(kind.Length == 0 ? "no content type" : kind)}).";
            if (content.Length > 0)
            {
                var text = Encoding.UTF8.GetString(content);
                info.Body = json is null && text.Length > 2000 ? text.Substring(0, 2000) : text;
            }
        }

        if (info.RequestId is null && headers.TryGetValue("request-id", out var rid))
        {
            info.RequestId = rid;
        }

        return Create(status, info.Type, info.Code, info);
    }

    private static string? Str(JsonElement e, string name)
        => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static ZuvoSignApiException Create(int status, string? type, string? code, ErrorInfo info)
    {
        if (status == 402)
        {
            return new ZuvoSignPlanLimitException(info);
        }

        if (code is not null && code.StartsWith("idempotency_", StringComparison.Ordinal))
        {
            return new ZuvoSignIdempotencyException(info);
        }

        var byType = ByType(type, info);
        if (byType is not null)
        {
            return byType;
        }

        if (status >= 500)
        {
            return new ZuvoSignServerException(info);
        }

        if (TypeByStatus.TryGetValue(status, out var fallback))
        {
            return ByType(fallback, info)!;
        }

        if (status >= 400 && status < 500)
        {
            return new ZuvoSignInvalidRequestException(info);
        }

        return new ZuvoSignApiException(info);
    }

    private static ZuvoSignApiException? ByType(string? type, ErrorInfo info) => type switch
    {
        "invalid_request_error" => new ZuvoSignInvalidRequestException(info),
        "authentication_error" => new ZuvoSignAuthenticationException(info),
        "permission_error" => new ZuvoSignPermissionDeniedException(info),
        "plan_limit_error" => new ZuvoSignPlanLimitException(info),
        "rate_limit_error" => new ZuvoSignRateLimitException(info),
        "idempotency_error" => new ZuvoSignIdempotencyException(info),
        _ => null,
    };

    /// <summary>A success answer that is not JSON.</summary>
    public static ZuvoSignApiException NotJson(int status, byte[] content, IReadOnlyDictionary<string, string> headers)
    {
        headers.TryGetValue("request-id", out var rid);
        var text = Encoding.UTF8.GetString(content);
        var info = new ErrorInfo
        {
            Status = status,
            Code = $"http_{status}",
            Message = $"[{status}] The API answered with something that is not JSON.",
            RequestId = rid,
            Body = text.Length > 2000 ? text.Substring(0, 2000) : text,
            Headers = headers,
        };
        return new ZuvoSignApiException(info);
    }

    /// <summary>
    /// While the events feed is not open for an account the API answers 404 as if the path did not exist. That bare
    /// 404 becomes a ZuvoSignInvalidRequestException with the code events_feed_off and a message that says what it
    /// means. Any other error is given back unchanged.
    /// </summary>
    public static ZuvoSignApiException EventsFeed(ZuvoSignApiException e)
    {
        if (e.Status == 404 && e.Code is "not_found" or "resource_missing" or "route_not_found")
        {
            return new ZuvoSignInvalidRequestException(new ErrorInfo
            {
                Message = $"[404] {EventsFeedOff}",
                Status = 404,
                Type = "invalid_request_error",
                Code = "events_feed_off",
                RequestId = e.RequestId,
                DocUrl = e.DocUrl,
                Body = e.Body,
                BodyJson = e.BodyJson,
                Headers = e.Headers,
            });
        }

        return e;
    }
}
