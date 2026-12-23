using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace ZuvoSign;

/// <summary>
/// Checks the ZuvoSign-Signature header of a webhook request before you trust its body.
/// <code>
/// var evt = ZuvoSignWebhooks.Verify(rawBody, request.Headers["ZuvoSign-Signature"], secret);
/// if (evt is EnvelopeCompletedEvent done) { ... done.Data.Envelope.Id ... }
/// </code>
/// The header is t=&lt;unix seconds&gt;,v1=&lt;hex HMAC-SHA256 of "t.body" with the endpoint's secret&gt;. While a
/// secret rolls it carries one v1 per secret; any one that matches is enough.
/// </summary>
public static partial class ZuvoSignWebhooks
{
    /// <summary>The header that carries the signature.</summary>
    public const string SignatureHeader = "ZuvoSign-Signature";

    /// <summary>The oldest (or furthest in the future) a signature may be: 300 seconds.</summary>
    public static TimeSpan DefaultTolerance { get; } = TimeSpan.FromSeconds(300);

    /// <summary>Checks a body given as text (exactly as received, before any JSON parsing).</summary>
    /// <param name="rawBody">The raw body.</param>
    /// <param name="header">The ZuvoSign-Signature header.</param>
    /// <param name="secret">The endpoint's secret (whsec_...).</param>
    /// <param name="tolerance">How old a signature may be; TimeSpan.Zero turns the time check off (not advised).</param>
    /// <param name="now">The time now (for tests).</param>
    /// <returns>The event, typed by its type (EnvelopeCompletedEvent and the others; UnknownWebhookEvent for a type this version does not know).</returns>
    public static WebhookEvent Verify(string rawBody, string? header, string secret, TimeSpan? tolerance = null, DateTimeOffset? now = null)
        => Verify(Utf8(rawBody).AsSpan(), header, new[] { secret }, tolerance, now);

    /// <summary>Checks a body given as text, against several secrets (the old and the new one while a secret rolls).</summary>
    /// <param name="rawBody">The raw body.</param>
    /// <param name="header">The ZuvoSign-Signature header.</param>
    /// <param name="secrets">The secrets; any one may match.</param>
    /// <param name="tolerance">How old a signature may be; TimeSpan.Zero turns the time check off.</param>
    /// <param name="now">The time now (for tests).</param>
    /// <returns>The event.</returns>
    public static WebhookEvent Verify(string rawBody, string? header, IEnumerable<string> secrets, TimeSpan? tolerance = null, DateTimeOffset? now = null)
        => Verify(Utf8(rawBody).AsSpan(), header, secrets, tolerance, now);

    /// <summary>Checks a body given as bytes (exactly as received).</summary>
    /// <param name="rawBody">The raw body.</param>
    /// <param name="header">The ZuvoSign-Signature header.</param>
    /// <param name="secret">The endpoint's secret.</param>
    /// <param name="tolerance">How old a signature may be; TimeSpan.Zero turns the time check off.</param>
    /// <param name="now">The time now (for tests).</param>
    /// <returns>The event.</returns>
    public static WebhookEvent Verify(byte[] rawBody, string? header, string secret, TimeSpan? tolerance = null, DateTimeOffset? now = null)
        => Verify(Bytes(rawBody).AsSpan(), header, new[] { secret }, tolerance, now);

    /// <summary>Checks a body given as bytes, against several secrets.</summary>
    /// <param name="rawBody">The raw body.</param>
    /// <param name="header">The ZuvoSign-Signature header.</param>
    /// <param name="secrets">The secrets; any one may match.</param>
    /// <param name="tolerance">How old a signature may be; TimeSpan.Zero turns the time check off.</param>
    /// <param name="now">The time now (for tests).</param>
    /// <returns>The event.</returns>
    public static WebhookEvent Verify(byte[] rawBody, string? header, IEnumerable<string> secrets, TimeSpan? tolerance = null, DateTimeOffset? now = null)
        => Verify(Bytes(rawBody).AsSpan(), header, secrets, tolerance, now);

    /// <summary>Checks a body given as a span of bytes.</summary>
    /// <param name="rawBody">The raw body.</param>
    /// <param name="header">The ZuvoSign-Signature header.</param>
    /// <param name="secret">The endpoint's secret.</param>
    /// <param name="tolerance">How old a signature may be; TimeSpan.Zero turns the time check off.</param>
    /// <param name="now">The time now (for tests).</param>
    /// <returns>The event.</returns>
    public static WebhookEvent Verify(ReadOnlySpan<byte> rawBody, string? header, string secret, TimeSpan? tolerance = null, DateTimeOffset? now = null)
        => Verify(rawBody, header, new[] { secret }, tolerance, now);

    /// <summary>Checks a body given as a span of bytes, against several secrets.</summary>
    /// <param name="rawBody">The raw body.</param>
    /// <param name="header">The ZuvoSign-Signature header.</param>
    /// <param name="secrets">The secrets; any one may match.</param>
    /// <param name="tolerance">How old a signature may be; TimeSpan.Zero turns the time check off.</param>
    /// <param name="now">The time now (for tests).</param>
    /// <returns>The event.</returns>
    public static WebhookEvent Verify(ReadOnlySpan<byte> rawBody, string? header, IEnumerable<string> secrets, TimeSpan? tolerance = null, DateTimeOffset? now = null)
    {
        var keys = (secrets ?? []).Where(s => !string.IsNullOrEmpty(s)).ToList();
        if (keys.Count == 0)
        {
            throw new ZuvoSignSignatureVerificationException("No webhook secret given (it starts with whsec_).", "missing_secret");
        }

        var (t, given) = ParseHeader(header);
        var limit = tolerance ?? DefaultTolerance;
        if (limit > TimeSpan.Zero)
        {
            var current = (now ?? DateTimeOffset.UtcNow).ToUnixTimeMilliseconds() / 1000.0;
            var away = Math.Abs(current - t);
            if (away > limit.TotalSeconds)
            {
                throw new ZuvoSignSignatureVerificationException(
                    $"The signature is {Math.Round(away).ToString(CultureInfo.InvariantCulture)} seconds away from now; at most {limit.TotalSeconds.ToString(CultureInfo.InvariantCulture)} is accepted.",
                    "signature_too_old");
            }
        }

        var matched = false;
        foreach (var secret in keys)
        {
            var want = Encoding.ASCII.GetBytes(Mac(secret, t, rawBody));
            foreach (var v in given)
            {
                // Every comparison runs, in constant time, so timing tells nothing.
                matched |= FixedTimeEquals(want, Encoding.ASCII.GetBytes(v));
            }
        }

        if (!matched)
        {
            throw new ZuvoSignSignatureVerificationException("No signature in the header matches the body.", "signature_mismatch");
        }

        return Parse(rawBody);
    }

    /// <summary>
    /// Checks a request given with its header map (the signature header is found without regard to case). Use this
    /// when you have the headers as pairs; with ASP.NET Core, Request.Headers["ZuvoSign-Signature"] works with Verify.
    /// </summary>
    /// <param name="rawBody">The raw body.</param>
    /// <param name="headers">The request's headers.</param>
    /// <param name="secrets">The secrets; any one may match.</param>
    /// <param name="tolerance">How old a signature may be; TimeSpan.Zero turns the time check off.</param>
    /// <param name="now">The time now (for tests).</param>
    /// <returns>The event.</returns>
    public static WebhookEvent VerifyFromHeaders(byte[] rawBody, IEnumerable<KeyValuePair<string, string>> headers, IEnumerable<string> secrets, TimeSpan? tolerance = null, DateTimeOffset? now = null)
    {
        var header = (headers ?? []).FirstOrDefault(h => string.Equals(h.Key, SignatureHeader, StringComparison.OrdinalIgnoreCase)).Value;
        return Verify(Bytes(rawBody).AsSpan(), header, secrets, tolerance, now);
    }

    /// <summary>A ZuvoSign-Signature header for a body, for your tests.</summary>
    /// <param name="body">The body as text.</param>
    /// <param name="secret">The secret to sign with.</param>
    /// <param name="at">The time to put in the header (default now).</param>
    /// <returns>The header value t=...,v1=....</returns>
    public static string Sign(string body, string secret, DateTimeOffset? at = null) => Sign(Utf8(body), secret, at);

    /// <summary>A ZuvoSign-Signature header for a body given as bytes, for your tests.</summary>
    /// <param name="body">The body.</param>
    /// <param name="secret">The secret to sign with.</param>
    /// <param name="at">The time to put in the header (default now).</param>
    /// <returns>The header value t=...,v1=....</returns>
    public static string Sign(byte[] body, string secret, DateTimeOffset? at = null)
    {
        if (string.IsNullOrEmpty(secret))
        {
            throw new ZuvoSignSignatureVerificationException("No webhook secret given (it starts with whsec_).", "missing_secret");
        }

        var t = (at ?? DateTimeOffset.UtcNow).ToUnixTimeSeconds();
        return $"t={t.ToString(CultureInfo.InvariantCulture)},v1={Mac(secret, t, Bytes(body))}";
    }

    /// <summary>The time and every v1 value of a ZuvoSign-Signature header.</summary>
    /// <param name="header">The header.</param>
    /// <returns>(t, [every v1 in lower case]).</returns>
    public static (long Timestamp, IReadOnlyList<string> Signatures) ParseHeader(string? header)
    {
        if (string.IsNullOrEmpty(header))
        {
            throw new ZuvoSignSignatureVerificationException("The ZuvoSign-Signature header is missing.", "missing_signature");
        }

        long? t = null;
        var v1 = new List<string>();
        foreach (var part in header!.Split(','))
        {
            var eq = part.IndexOf('=');
            if (eq < 0)
            {
                continue;
            }

            var k = part.Substring(0, eq).Trim();
            var v = part.Substring(eq + 1).Trim();
            if (k == "t")
            {
                if (!long.TryParse(v, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var n))
                {
                    throw new ZuvoSignSignatureVerificationException("The signature's time is not a number.", "invalid_signature");
                }

                t = n;
            }
            else if (k == "v1" && v.Length > 0 && v.All(c => c < 128))
            {
#pragma warning disable CA1308 // The signature is hex, compared in lower case as the API writes it.
                v1.Add(v.ToLowerInvariant());
#pragma warning restore CA1308
            }
        }

        if (t is null || v1.Count == 0)
        {
            throw new ZuvoSignSignatureVerificationException("The ZuvoSign-Signature header has no t=... or no v1=... part.", "invalid_signature");
        }

        return (t.Value, v1);
    }

    private static WebhookEvent Parse(ReadOnlySpan<byte> body)
    {
        JsonElement root;
        try
        {
            var reader = new Utf8JsonReader(body);
            using var doc = JsonDocument.ParseValue(ref reader);
            root = doc.RootElement.Clone();
        }
        catch (JsonException)
        {
            throw new ZuvoSignSignatureVerificationException("The signed body is not JSON.", "invalid_body");
        }

        if (root.ValueKind != JsonValueKind.Object)
        {
            throw new ZuvoSignSignatureVerificationException("The signed body is not a JSON object.", "invalid_body");
        }

        var type = root.TryGetProperty("type", out var tv) && tv.ValueKind == JsonValueKind.String ? tv.GetString() : null;
        WebhookEvent? evt;
        try
        {
            evt = Deserialize(type, body);
        }
        catch (JsonException)
        {
            // A known type whose data has a shape this version does not expect: still give the event, untyped.
            evt = JsonSerializer.Deserialize(body, ZuvoSignJson.Context.UnknownWebhookEvent);
        }

        if (evt is null)
        {
            throw new ZuvoSignSignatureVerificationException("The signed body is not an event.", "invalid_body");
        }

        evt.Raw = root;
        return evt;
    }

    private static string Mac(string secret, long t, ReadOnlySpan<byte> body)
    {
        var prefix = Encoding.ASCII.GetBytes(t.ToString(CultureInfo.InvariantCulture) + ".");
        var message = new byte[prefix.Length + body.Length];
        prefix.CopyTo(message, 0);
        body.CopyTo(message.AsSpan(prefix.Length));
#if NETSTANDARD2_0
        using var hmac = new HMACSHA256(Encoding.UTF8.GetBytes(secret));
        var hash = hmac.ComputeHash(message);
        var sb = new StringBuilder(hash.Length * 2);
        foreach (var b in hash)
        {
            sb.Append(b.ToString("x2", CultureInfo.InvariantCulture));
        }

        return sb.ToString();
#else
        return Convert.ToHexStringLower(HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), message));
#endif
    }

    private static bool FixedTimeEquals(byte[] a, byte[] b)
    {
#if NETSTANDARD2_0
        if (a.Length != b.Length)
        {
            return false;
        }

        var diff = 0;
        for (var i = 0; i < a.Length; i++)
        {
            diff |= a[i] ^ b[i];
        }

        return diff == 0;
#else
        return CryptographicOperations.FixedTimeEquals(a, b);
#endif
    }

    private static byte[] Utf8(string? body)
    {
        if (body is null)
        {
            throw new ZuvoSignSignatureVerificationException("The body must be the raw text or bytes as received.", "invalid_body");
        }

        return Encoding.UTF8.GetBytes(body);
    }

    private static byte[] Bytes(byte[]? body)
        => body ?? throw new ZuvoSignSignatureVerificationException("The body must be the raw text or bytes as received.", "invalid_body");
}

/// <summary>What every webhook event has, plus the raw JSON.</summary>
public abstract partial class WebhookEvent
{
    /// <summary>The whole event as it came, for any field the typed classes do not name.</summary>
    [JsonIgnore]
    public JsonElement Raw { get; internal set; }
}

/// <summary>An event of a type this version of the library does not know yet (or whose data it could not read): Data is the raw JSON.</summary>
public sealed class UnknownWebhookEvent : WebhookEvent
{
    /// <summary>The event's data as it came.</summary>
    [JsonPropertyName("data")]
    public JsonElement Data { get; set; }
}
