using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace ZuvoSign.Tests;

/// <summary>Test keys made at run time from parts, so no key-like text is in the source.</summary>
internal static class TestKeys
{
    public static string Fake(string mode = "test") => "zs_" + mode + "_" + Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();
}

/// <summary>One request as the fake API saw it.</summary>
internal sealed class Seen
{
    public required string Method { get; init; }

    public required string Path { get; init; }

    public required Dictionary<string, string> Query { get; init; }

    public required Dictionary<string, string> Headers { get; init; }

    public required byte[] Body { get; init; }

    public string? Header(string name) => Headers.TryGetValue(name.ToLowerInvariant(), out var v) ? v : null;
}

/// <summary>An answer to force.</summary>
internal sealed class Forced
{
    public required string Match { get; init; }

    public required int Status { get; init; }

    public object? Body { get; init; }

    public Dictionary<string, string> Headers { get; init; } = new();

    public int Times { get; set; } = 1;
}

/// <summary>
/// A small stand-in for the ZuvoSign API, as an HttpMessageHandler (the port of the Python tests' mock_server.py).
/// It keeps envelopes in memory, answers in the API's shapes and error shape, replays Idempotency-Keys, and can be
/// told to answer the next requests with anything (status, body, headers) to test retries and errors.
/// </summary>
internal sealed class FakeApi : HttpMessageHandler
{
    public static readonly byte[] Pdf = "%PDF-1.7\n% a tiny test file\n%%EOF\n"u8.ToArray();

    private readonly object _lock = new();
    private readonly Dictionary<string, JsonObject> _envelopes = new();
    private readonly List<string> _order = new();
    private readonly Dictionary<string, (string Fingerprint, int Status, object Payload)> _idem = new();
    private readonly List<JsonObject> _events;

    public FakeApi()
    {
        _events = Enumerable.Range(1, 5).Select(i => new JsonObject
        {
            ["id"] = $"evt_{i:x32}",
            ["object"] = "event",
            ["sequence"] = i,
            ["type"] = "envelope.sent",
            ["created"] = "2026-12-20T10:00:00.000Z",
            ["mode"] = "test",
            ["api_version"] = "2026-12-17",
            ["data"] = new JsonObject(),
        }).ToList();
    }

    public List<Seen> Requests { get; } = new();

    public List<Forced> ForcedAnswers { get; } = new();

    /// <summary>When set, every request goes here first; return null to let the fake API answer.</summary>
    public Func<HttpRequestMessage, int, CancellationToken, Task<HttpResponseMessage?>>? Transport { get; set; }

    public void Force(string match, int status, object? body = null, Dictionary<string, string>? headers = null, int times = 1)
    {
        lock (_lock)
        {
            ForcedAnswers.Add(new Forced { Match = match, Status = status, Body = body, Headers = headers ?? new(), Times = times });
        }
    }

    public static JsonObject Error(int status, string code, string message, string? param = null, string rid = "req_mock")
    {
        var type = code.StartsWith("idempotency_", StringComparison.Ordinal)
            ? "idempotency_error"
            : status switch { 401 => "authentication_error", 403 => "permission_error", 429 => "rate_limit_error", >= 500 => "api_error", _ => "invalid_request_error" };
        return new JsonObject
        {
            ["error"] = new JsonObject
            {
                ["type"] = type,
                ["code"] = code,
                ["message"] = message,
                ["param"] = param,
                ["request_id"] = rid,
                ["doc_url"] = $"https://zuvosign.com/developers/docs/errors#{code}",
            },
        };
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var body = request.Content is null ? Array.Empty<byte>() : await request.Content.ReadAsByteArrayAsync(cancellationToken);
        var headers = new Dictionary<string, string>();
        foreach (var h in request.Headers)
        {
            headers[h.Key.ToLowerInvariant()] = string.Join(", ", h.Value);
        }

        if (request.Content is not null)
        {
            foreach (var h in request.Content.Headers)
            {
                headers[h.Key.ToLowerInvariant()] = string.Join(", ", h.Value);
            }
        }

        var uri = request.RequestUri!;
        var query = new Dictionary<string, string>();
        foreach (var part in uri.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var eq = part.IndexOf('=', StringComparison.Ordinal);
            query[Uri.UnescapeDataString(part[..eq])] = Uri.UnescapeDataString(part[(eq + 1)..]);
        }

        var seen = new Seen { Method = request.Method.Method, Path = uri.AbsolutePath, Query = query, Headers = headers, Body = body };
        int count;
        lock (_lock)
        {
            Requests.Add(seen);
            count = Requests.Count;
        }

        if (Transport is not null)
        {
            var custom = await Transport(request, count, cancellationToken);
            if (custom is not null)
            {
                return custom;
            }
        }

        var (status, payload, extra) = Route(seen);
        return Answer(status, payload, extra);
    }

    private static HttpResponseMessage Answer(int status, object? payload, Dictionary<string, string> headers)
    {
        var response = new HttpResponseMessage((HttpStatusCode)status);
        HttpContent content;
        switch (payload)
        {
            case byte[] bytes:
                content = new ByteArrayContent(bytes);
                content.Headers.TryAddWithoutValidation("Content-Type", headers.Remove("Content-Type", out var t1) ? t1 : "application/pdf");
                break;
            case string text:
                content = new ByteArrayContent(Encoding.UTF8.GetBytes(text));
                content.Headers.TryAddWithoutValidation("Content-Type", headers.Remove("Content-Type", out var t2) ? t2 : "text/html");
                break;
            case JsonNode node:
                content = new ByteArrayContent(Encoding.UTF8.GetBytes(node.ToJsonString()));
                content.Headers.TryAddWithoutValidation("Content-Type", "application/json");
                break;
            default:
                content = new ByteArrayContent("{}"u8.ToArray());
                content.Headers.TryAddWithoutValidation("Content-Type", "application/json");
                break;
        }

        response.Content = content;
        response.Headers.TryAddWithoutValidation("Request-Id", "req_" + Guid.NewGuid().ToString("N")[..20]);
        foreach (var (k, v) in headers)
        {
            if (!response.Headers.TryAddWithoutValidation(k, v))
            {
                content.Headers.TryAddWithoutValidation(k, v);
            }
        }

        return response;
    }

    private (int Status, object? Payload, Dictionary<string, string> Headers) Route(Seen r)
    {
        var key = $"{r.Method} {r.Path}";
        lock (_lock)
        {
            foreach (var f in ForcedAnswers)
            {
                if (key.StartsWith(f.Match, StringComparison.Ordinal))
                {
                    f.Times -= 1;
                    if (f.Times <= 0)
                    {
                        ForcedAnswers.Remove(f);
                    }

                    var body = f.Body is JsonNode n ? n.DeepClone() : f.Body;
                    return (f.Status, body, new Dictionary<string, string>(f.Headers));
                }
            }
        }

        if (!Regex.IsMatch(r.Header("authorization") ?? "", @"^Bearer zs_(test|live)_\S+$"))
        {
            return (401, Error(401, "invalid_api_key", "The key is not one we know."), new());
        }

        var idem = r.Header("idempotency-key");
        if (idem is not null && r.Method != "GET")
        {
            var fingerprint = key + "\n" + Encoding.Latin1.GetString(r.Body);
            (string Fingerprint, int Status, object Payload) prev;
            bool had;
            lock (_lock)
            {
                had = _idem.TryGetValue(idem, out prev);
            }

            if (had)
            {
                if (prev.Fingerprint != fingerprint && !(r.Header("content-type") ?? "").Contains("multipart", StringComparison.Ordinal))
                {
                    return (409, Error(409, "idempotency_key_reused", "This Idempotency-Key was used with a different request."), new());
                }

                return (prev.Status, prev.Payload is JsonNode pn ? pn.DeepClone() : prev.Payload, new() { ["Idempotent-Replayed"] = "true" });
            }

            var (status, payload, headers) = Dispatch(r);
            if (status < 500 && payload is JsonNode node)
            {
                lock (_lock)
                {
                    _idem[idem] = (fingerprint, status, node.DeepClone());
                }
            }

            return (status, payload, headers);
        }

        return Dispatch(r);
    }

    public static (JsonObject? Data, List<(string Name, string FileName, string ContentType, byte[] Bytes)> Files) ParseMultipart(string contentType, byte[] body)
    {
        var boundary = contentType.Split("boundary=")[1].Trim('"');
        var delimiter = Encoding.ASCII.GetBytes("--" + boundary);
        var parts = new List<byte[]>();
        var positions = new List<int>();
        for (var i = 0; i <= body.Length - delimiter.Length; i++)
        {
            if (body.AsSpan(i, delimiter.Length).SequenceEqual(delimiter))
            {
                positions.Add(i);
            }
        }

        JsonObject? data = null;
        var files = new List<(string, string, string, byte[])>();
        for (var p = 0; p < positions.Count - 1; p++)
        {
            var start = positions[p] + delimiter.Length + 2; // past the CRLF
            var end = positions[p + 1] - 2; // before the CRLF
            var part = body[start..end];
            var split = part.AsSpan().IndexOf("\r\n\r\n"u8);
            var head = Encoding.UTF8.GetString(part[..split]);
            var content = part[(split + 4)..];
            var disposition = head.Split("\r\n").First(l => l.StartsWith("Content-Disposition:", StringComparison.OrdinalIgnoreCase));
            var name = Regex.Match(disposition, "name=\"([^\"]*)\"").Groups[1].Value;
            var fileName = Regex.Match(disposition, "filename=\"([^\"]*)\"");
            var type = head.Split("\r\n").FirstOrDefault(l => l.StartsWith("Content-Type:", StringComparison.OrdinalIgnoreCase))?.Split(':', 2)[1].Trim() ?? "";
            if (fileName.Success)
            {
                files.Add((name, fileName.Groups[1].Value, type, content));
            }
            else if (name == "data")
            {
                data = JsonNode.Parse(content)!.AsObject();
            }
        }

        return (data, files);
    }

    private static (JsonObject Body, List<(string Name, string FileName, string ContentType, byte[] Bytes)> Files) BodyOf(Seen r)
    {
        var ctype = r.Header("content-type") ?? "";
        if (ctype.StartsWith("multipart/form-data", StringComparison.Ordinal))
        {
            var (data, files) = ParseMultipart(ctype, r.Body);
            return (data ?? new JsonObject(), files);
        }

        return (r.Body.Length > 0 ? JsonNode.Parse(r.Body)!.AsObject() : new JsonObject(), new());
    }

    private (int, object?, Dictionary<string, string>) Dispatch(Seen r)
    {
        var (m, p, q) = (r.Method, r.Path, r.Query);
        (int, object?, Dictionary<string, string>) missing = (404, Error(404, "resource_missing", "No envelope has that id.", "id"), new());
        if (m == "POST" && p == "/v1/envelopes")
        {
            var (b, files) = BodyOf(r);
            var eid = "env_" + Guid.NewGuid().ToString("N");
            var docs = new JsonArray(files.Select((f, i) => (JsonNode)new JsonObject
            {
                ["index"] = i,
                ["file_name"] = f.FileName,
                ["page_count"] = 2,
                ["page_sizes"] = new JsonArray(new JsonArray(612, 792), new JsonArray(595, 842)),
                ["sha256"] = new string('0', 64),
                ["signed_sha256"] = null,
                ["signed_available"] = false,
            }).ToArray());
            var people = new JsonArray(((b["recipients"] as JsonArray) ?? new JsonArray()).Select((x, i) => (JsonNode)new JsonObject
            {
                ["id"] = "rcp_" + Guid.NewGuid().ToString("N"),
                ["object"] = "recipient",
                ["name"] = x!["name"]!.GetValue<string>(),
                ["email"] = x["email"]!.GetValue<string>(),
                ["role"] = x["role"]?.GetValue<string>() ?? "signer",
                ["order"] = i + 1,
                ["status"] = "waiting",
                ["delivery"] = "email",
                ["language"] = null,
                ["is_turn"] = false,
                ["sent_at"] = null,
                ["viewed_at"] = null,
                ["signed_at"] = null,
                ["declined_at"] = null,
                ["decline_reason"] = null,
                ["delivery_problem"] = null,
            }).ToArray());
            var e = new JsonObject
            {
                ["id"] = eid,
                ["object"] = "envelope",
                ["mode"] = "test",
                ["title"] = b["title"]?.GetValue<string>() ?? "Untitled",
                ["status"] = b["send"]?.GetValue<bool>() == true ? "sent" : "draft",
                ["held"] = false,
                ["scheduled_at"] = null,
                ["sequential"] = false,
                ["expires_in_days"] = 30,
                ["reminder_days"] = new JsonArray(3),
                ["created_at"] = "2026-12-20T10:00:00.000Z",
                ["sent_at"] = null,
                ["expires_at"] = null,
                ["completed_at"] = null,
                ["void_reason"] = null,
                ["sealed"] = false,
                ["external_id"] = b["external_id"]?.DeepClone(),
                ["metadata"] = b["metadata"]?.DeepClone() ?? new JsonObject(),
                ["documents"] = docs,
                ["recipients"] = people,
                ["fields"] = new JsonArray(),
            };
            lock (_lock)
            {
                _envelopes[eid] = e;
                _order.Insert(0, eid);
            }

            return (201, e.DeepClone(), new());
        }

        if (m == "GET" && p == "/v1/envelopes")
        {
            var limit = q.TryGetValue("limit", out var l) ? int.Parse(l, CultureInfo.InvariantCulture) : 25;
            List<string> ids;
            lock (_lock)
            {
                ids = _order.Where(i => !q.TryGetValue("status", out var s) || _envelopes[i]["status"]!.GetValue<string>() == s).ToList();
            }

            var start = 0;
            if (q.TryGetValue("cursor", out var cursor))
            {
                if (!ids.Contains(cursor))
                {
                    return (400, Error(400, "invalid_cursor", "The cursor is not one we gave out.", "cursor"), new());
                }

                start = ids.IndexOf(cursor) + 1;
            }

            var page = ids.Skip(start).Take(limit).ToList();
            var more = start + limit < ids.Count;
            return (200, new JsonObject
            {
                ["object"] = "list",
                ["data"] = new JsonArray(page.Select(i => _envelopes[i].DeepClone()).ToArray()),
                ["has_more"] = more,
                ["next_cursor"] = more ? page[^1] : null,
            }, new());
        }

        var mm = Regex.Match(p, "^/v1/envelopes/(env_[0-9a-f]+)(/.*)?$");
        if (mm.Success)
        {
            JsonObject? e;
            lock (_lock)
            {
                _envelopes.TryGetValue(mm.Groups[1].Value, out e);
            }

            var rest = mm.Groups[2].Value;
            if (e is null)
            {
                return missing;
            }

            if (m == "GET" && rest == "")
            {
                return (200, e.DeepClone(), new());
            }

            if (m == "PATCH" && rest == "")
            {
                foreach (var (k, v) in BodyOf(r).Body)
                {
                    e[k] = v?.DeepClone();
                }

                return (200, e.DeepClone(), new());
            }

            if (m == "DELETE" && rest == "")
            {
                lock (_lock)
                {
                    _envelopes.Remove(mm.Groups[1].Value);
                    _order.Remove(mm.Groups[1].Value);
                }

                return (200, new JsonObject { ["id"] = mm.Groups[1].Value, ["object"] = "envelope", ["deleted"] = true }, new());
            }

            if (m == "PUT" && rest == "/fields")
            {
                var fields = (BodyOf(r).Body["fields"] as JsonArray)!;
                e["fields"] = new JsonArray(fields.Select(f =>
                {
                    var o = new JsonObject { ["id"] = "fld_" + Guid.NewGuid().ToString("N"), ["required"] = true, ["label"] = null, ["filled"] = false };
                    foreach (var (k, v) in f!.AsObject())
                    {
                        o[k] = v?.DeepClone();
                    }

                    return (JsonNode)o;
                }).ToArray());
                return (200, e.DeepClone(), new());
            }

            if (m == "POST" && rest == "/send")
            {
                e["status"] = "sent";
                return (200, e.DeepClone(), new());
            }

            if (m == "POST" && rest == "/schedule")
            {
                var b = BodyOf(r).Body;
                e["scheduled_at"] = b["send_at"]?.DeepClone();
                return (200, e.DeepClone(), new());
            }

            if (m == "GET" && rest == "/download")
            {
                var which = q.TryGetValue("file", out var w) ? w : "signed";
                if (which == "zip")
                {
                    return (200, "PK\x03\x04zip"u8.ToArray(), new() { ["Content-Type"] = "application/zip", ["Content-Disposition"] = "attachment; filename=\"envelope.zip\"" });
                }

                if (which == "evil")
                {
                    return (200, Pdf, new() { ["Content-Type"] = "application/pdf", ["Content-Disposition"] = "attachment; filename=\"../../etc/passwd\"" });
                }

                return (200, Pdf, new() { ["Content-Type"] = "application/pdf", ["Content-Disposition"] = $"attachment; filename=\"{which}.pdf\"" });
            }

            if (m == "GET" && rest == "/events")
            {
                return (200, new JsonObject { ["object"] = "list", ["data"] = new JsonArray(), ["has_more"] = false, ["next_cursor"] = null }, new());
            }
        }

        if (m == "POST" && p == "/v1/verify")
        {
            var (b, files) = BodyOf(r);
            if (files.Count == 0 && b["content_base64"] is null)
            {
                return (400, Error(400, "no_file", "Send the file to check.", "file"), new());
            }

            return (200, new JsonObject { ["object"] = "verification", ["overall"] = "not_signed", ["report"] = new JsonObject { ["signatures"] = new JsonArray() } }, new());
        }

        if (m == "GET" && p == "/v1/usage")
        {
            return (200, JsonNode.Parse("""{"object":"usage","mode":"test","month":"2026-12","documents":3,"calls":41,"limits":{"documents_per_month":100,"requests_per_minute":60,"concurrent":4,"file_mb":50,"webhook_endpoints":3,"log_days":30,"embedded":false},"plan_ends_at":null}"""), new());
        }

        if (m == "GET" && p == "/v1/events")
        {
            var after = q.TryGetValue("after", out var a) ? int.Parse(a, CultureInfo.InvariantCulture) : 0;
            var limit = q.TryGetValue("limit", out var l) ? int.Parse(l, CultureInfo.InvariantCulture) : 2;
            var rows = _events.Where(x => x["sequence"]!.GetValue<int>() > after).ToList();
            var page = rows.Take(limit).ToList();
            return (200, new JsonObject
            {
                ["object"] = "list",
                ["data"] = new JsonArray(page.Select(x => x.DeepClone()).ToArray()),
                ["has_more"] = rows.Count > limit,
                ["next_after"] = page.Count > 0 ? page[^1]["sequence"]!.GetValue<int>() : after,
            }, new());
        }

        if (m == "POST" && p == "/v1/webhook-endpoints")
        {
            var b = BodyOf(r).Body;
            var w = new JsonObject
            {
                ["id"] = "whe_" + Guid.NewGuid().ToString("N"),
                ["object"] = "webhook_endpoint",
                ["mode"] = "test",
                ["url"] = b["url"]!.DeepClone(),
                ["description"] = null,
                ["events"] = b["events"]!.DeepClone(),
                ["enabled"] = true,
                ["disabled_reason"] = null,
                ["secret_rolling_until"] = null,
                ["last_success_at"] = null,
                ["created_at"] = "2026-12-20T10:00:00.000Z",
                ["secret"] = "whsec_" + Guid.NewGuid().ToString("N"),
            };
            return (201, w, new());
        }

        if (m == "GET" && p == "/v1/test/mail")
        {
            return (200, new JsonObject { ["object"] = "list", ["has_more"] = false, ["next_cursor"] = null, ["data"] = new JsonArray() }, new());
        }

        return (404, Error(404, "route_not_found", $"There is no {m} {p}."), new());
    }
}

/// <summary>A client on the fake API, with the waits recorded instead of slept.</summary>
internal sealed class Harness : IDisposable
{
    public Harness(int maxRetries = 3, string? apiVersion = null, TimeSpan? timeout = null)
    {
        Api = new FakeApi();
        Http = new HttpClient(Api);
        Client = Make(maxRetries, apiVersion, timeout);
    }

    public FakeApi Api { get; }

    public HttpClient Http { get; }

    public ZuvoSignClient Client { get; }

    public List<TimeSpan> Sleeps { get; } = new();

    public List<Seen> Requests => Api.Requests;

    public Seen Last => Api.Requests[^1];

    public ZuvoSignClient Make(int maxRetries = 3, string? apiVersion = null, TimeSpan? timeout = null, string? key = null)
    {
        var c = new ZuvoSignClient(
            new ZuvoSignClientOptions
            {
                ApiKey = key ?? TestKeys.Fake(),
                BaseUrl = "https://api.zuvosign.test",
                MaxRetries = maxRetries,
                ApiVersion = apiVersion,
                Timeout = timeout ?? TimeSpan.FromSeconds(60),
                EnvironmentReader = _ => null,
            },
            Http);
        c.DelayAsync = (d, _) =>
        {
            lock (Sleeps)
            {
                Sleeps.Add(d);
            }

            return Task.CompletedTask;
        };
        return c;
    }

    public void Dispose()
    {
        Client.Dispose();
        Http.Dispose();
        Api.Dispose();
    }
}
