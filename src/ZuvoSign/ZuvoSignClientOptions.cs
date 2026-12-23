using System;

namespace ZuvoSign;

/// <summary>How a <see cref="ZuvoSignClient"/> talks to the API.</summary>
public sealed class ZuvoSignClientOptions
{
    /// <summary>
    /// The API key (zs_test_... or zs_live_...). When null the client reads ZUVOSIGN_API_KEY, then ZUVOSIGN_KEY.
    /// Keep it on your server: never put it in a browser or a mobile app.
    /// </summary>
    public string? ApiKey { get; set; }

    /// <summary>
    /// The API's address. When null the client reads ZUVOSIGN_BASE_URL, else uses https://api.zuvosign.com.
    /// It must be https (http only for localhost, 127.0.0.1 and [::1]).
    /// </summary>
    public string? BaseUrl { get; set; }

    /// <summary>How many times a request is tried again after a network error, 429, 500, 502, 503 or 504. Default 3; 0 turns retries off.</summary>
    public int MaxRetries { get; set; } = ZuvoSignClient.DefaultMaxRetries;

    /// <summary>The longest wait for one try (the answer's headers and a JSON body). Default 60 seconds.</summary>
    public TimeSpan Timeout { get; set; } = ZuvoSignClient.DefaultTimeout;

    /// <summary>Sent as the ZuvoSign-Version header when set (for example 2026-12-17); else the API uses your account's version.</summary>
    public string? ApiVersion { get; set; }

    /// <summary>Reads an environment variable. Tests replace it; null means the process environment.</summary>
    internal Func<string, string?>? EnvironmentReader { get; set; }
}

/// <summary>Options for one request.</summary>
public sealed class RequestOptions
{
    /// <summary>
    /// The Idempotency-Key of a write (POST, PUT, PATCH, DELETE): 1 to 255 visible ASCII characters. Without it the
    /// client makes one ("zs-sdk-" and a random UUID) and sends the same key on every retry. Not allowed on a GET.
    /// </summary>
    public string? IdempotencyKey { get; set; }

    /// <summary>This request's timeout per try, instead of the client's.</summary>
    public TimeSpan? Timeout { get; set; }

    /// <summary>This request's number of retries, instead of the client's.</summary>
    public int? MaxRetries { get; set; }
}
