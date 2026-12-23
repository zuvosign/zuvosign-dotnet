using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization.Metadata;
using System.Threading;
using System.Threading.Tasks;

namespace ZuvoSign;

/// <summary>
/// The ZuvoSign API client. Make one and keep it (it is safe to share between threads):
/// <code>
/// using var client = new ZuvoSignClient(new ZuvoSignClientOptions { ApiKey = "zs_test_..." });
/// var envelope = await client.Envelopes.GetAsync("env_...");
/// </code>
/// </summary>
public sealed partial class ZuvoSignClient : IDisposable
{
    /// <summary>The API's address when none is given.</summary>
    public const string DefaultBaseUrl = "https://api.zuvosign.com";

    /// <summary>Retries when none are given.</summary>
    public const int DefaultMaxRetries = 3;

    internal static readonly HashSet<int> RetryStatuses = [429, 500, 502, 503, 504];
    internal static readonly TimeSpan LongestWait = TimeSpan.FromSeconds(120);
    private static readonly HashSet<string> WriteMethods = new(StringComparer.Ordinal) { "POST", "PUT", "PATCH", "DELETE" };
    private static readonly HashSet<string> LocalHosts = new(StringComparer.OrdinalIgnoreCase) { "localhost", "127.0.0.1", "::1" };
    private static readonly object RandomLock = new();
    private static readonly Random SharedRandom = new();

    private readonly HttpClient _http;
    private readonly bool _ownsHttp;
    private readonly string _apiKey;
    private LastResponse? _last;

    /// <summary>Makes a client from the environment: ZUVOSIGN_API_KEY (or ZUVOSIGN_KEY) and ZUVOSIGN_BASE_URL.</summary>
    public ZuvoSignClient()
        : this(new ZuvoSignClientOptions())
    {
    }

    /// <summary>Makes a client with this key and the other settings from the environment or their defaults.</summary>
    /// <param name="apiKey">The API key (zs_test_... or zs_live_...).</param>
    public ZuvoSignClient(string apiKey)
        : this(new ZuvoSignClientOptions { ApiKey = apiKey })
    {
    }

    /// <summary>Makes a client.</summary>
    /// <param name="options">The key, base URL, retries, timeout and API version. The key and the URL are checked here, before any request.</param>
    /// <param name="httpClient">
    /// An HttpClient to use (from IHttpClientFactory, for example). The library never disposes it and never changes its
    /// BaseAddress or Timeout; give it a handler that does not follow redirects. Without one, the library makes its own
    /// (no redirects, pooled connections renewed every 5 minutes) and disposes it with the client.
    /// </param>
    public ZuvoSignClient(ZuvoSignClientOptions options, HttpClient? httpClient = null)
    {
        if (options is null)
        {
            throw new ZuvoSignConfigurationException("options is required.", "invalid_option", "options");
        }

        var env = options.EnvironmentReader ?? Environment.GetEnvironmentVariable;
        _apiKey = ResolveApiKey(options.ApiKey, env);
        BaseUrl = ResolveBaseUrl(options.BaseUrl, env);
        if (options.MaxRetries < 0)
        {
            throw new ZuvoSignConfigurationException("MaxRetries is 0 or more.", "invalid_option", "MaxRetries");
        }

        if (options.Timeout <= TimeSpan.Zero || options.Timeout == System.Threading.Timeout.InfiniteTimeSpan)
        {
            throw new ZuvoSignConfigurationException("Timeout is a time above 0.", "invalid_option", "Timeout");
        }

        MaxRetries = options.MaxRetries;
        Timeout = options.Timeout;
        ApiVersion = string.IsNullOrEmpty(options.ApiVersion) ? null : options.ApiVersion;
        if (httpClient is null)
        {
            _http = new HttpClient(CreateHandler(), disposeHandler: true) { Timeout = System.Threading.Timeout.InfiniteTimeSpan };
            _ownsHttp = true;
        }
        else
        {
            _http = httpClient;
        }
    }

    /// <summary>The library's version (as in the User-Agent).</summary>
    public static string Version { get; } = ReadVersion();

    /// <summary>The User-Agent every request sends: zuvosign-dotnet/&lt;version&gt;.</summary>
    public static string UserAgent { get; } = "zuvosign-dotnet/" + Version;

    /// <summary>The longest wait for one try when none is given: 60 seconds.</summary>
    public static TimeSpan DefaultTimeout { get; } = TimeSpan.FromSeconds(60);

    /// <summary>The API's address, without a trailing slash.</summary>
    public string BaseUrl { get; }

    /// <summary>"test" or "live", from the key's prefix.</summary>
    public string ApiKeyMode => _apiKey.StartsWith("zs_test_", StringComparison.Ordinal) ? "test" : "live";

    /// <summary>Retries after a network error, 429, 500, 502, 503 or 504.</summary>
    public int MaxRetries { get; }

    /// <summary>The longest wait for one try.</summary>
    public TimeSpan Timeout { get; }

    /// <summary>The ZuvoSign-Version header, when set.</summary>
    public string? ApiVersion { get; }

    /// <summary>
    /// The raw answer of the last call (status, headers, request id), or null before the first. When several calls run at
    /// the same time on one client this is the one that answered last.
    /// </summary>
    public LastResponse? LastResponse => Volatile.Read(ref _last);

    /// <summary>Waits between retries. Tests replace it.</summary>
    internal Func<TimeSpan, CancellationToken, Task> DelayAsync { get; set; } = Task.Delay;

    /// <summary>A number from 0 to 1 for the jitter. Tests replace it.</summary>
    internal Func<double> NextRandom { get; set; } = () =>
    {
        lock (RandomLock)
        {
            return SharedRandom.NextDouble();
        }
    };

    /// <summary>The time now, for Retry-After dates. Tests replace it.</summary>
    internal Func<DateTimeOffset> UtcNow { get; set; } = () => DateTimeOffset.UtcNow;

    /// <inheritdoc />
    public override string ToString() => $"ZuvoSignClient(BaseUrl={BaseUrl}, Mode={ApiKeyMode})";

    /// <summary>Disposes the HttpClient when the library made it; one given to the constructor is left alone.</summary>
    public void Dispose()
    {
        if (_ownsHttp)
        {
            _http.Dispose();
        }
    }

    // ------------------------------------------------------------------ public calls

    /// <summary>Checks a signed PDF or .p7m file, as the public Verify tool does (POST /v1/verify).</summary>
    /// <param name="file">The file (FileUpload.FromPath, FromStream or FromBytes).</param>
    /// <param name="options">Per request options.</param>
    /// <param name="cancellationToken">Stops the request.</param>
    /// <returns>The verification: overall and every detail in Report.</returns>
    public Task<VerifyResponse> VerifyAsync(FileUpload file, RequestOptions? options = null, CancellationToken cancellationToken = default)
    {
        if (file is null)
        {
            throw new ZuvoSignConfigurationException("A file is required.", "invalid_file", "file");
        }

        return SendJsonAsync(Operations.PostVerify, "/v1/verify", null, null, ZuvoSignJson.Context.VerifyResponse, options, cancellationToken, new[] { file });
    }

    /// <summary>Checks a signed file sent as base64 JSON (file_name and content_base64; files over 5 MB go better as a FileUpload).</summary>
    /// <param name="parameters">The file's name and its base64 content.</param>
    /// <param name="options">Per request options.</param>
    /// <param name="cancellationToken">Stops the request.</param>
    /// <returns>The verification.</returns>
    public Task<VerifyResponse> VerifyAsync(VerifyParams parameters, RequestOptions? options = null, CancellationToken cancellationToken = default)
        => SendJsonAsync(Operations.PostVerify, "/v1/verify", null, JsonBody.From(parameters, ZuvoSignJson.Context.VerifyParams), ZuvoSignJson.Context.VerifyResponse, options, cancellationToken);

    /// <summary>
    /// Any call by method and path, for a route this version does not name yet. The answer comes back as JSON.
    /// <code>var page = await client.RequestAsync("GET", "/v1/envelopes", new Dictionary&lt;string, string?&gt; { ["limit"] = "5" });</code>
    /// </summary>
    /// <param name="method">GET, POST, PUT, PATCH or DELETE.</param>
    /// <param name="path">The path, starting with /v1/.</param>
    /// <param name="query">Query values; a null value is left out.</param>
    /// <param name="body">A JSON body.</param>
    /// <param name="files">Files to send as multipart (the body then goes in the part named "data").</param>
    /// <param name="options">Per request options.</param>
    /// <param name="cancellationToken">Stops the request.</param>
    /// <returns>The JSON answer (an empty object when the answer had no body).</returns>
    public Task<JsonElement> RequestAsync(string method, string path, IEnumerable<KeyValuePair<string, string?>>? query = null, JsonNode? body = null, IEnumerable<FileUpload>? files = null, RequestOptions? options = null, CancellationToken cancellationToken = default)
        => RequestAsync(method, path, ZuvoSignJson.Context.JsonElement, query, body, files, options, cancellationToken);

    /// <summary>Any call by method and path, with the answer read into a type of this library (or your own JsonTypeInfo).</summary>
    /// <typeparam name="T">The answer's type.</typeparam>
    /// <param name="method">GET, POST, PUT, PATCH or DELETE.</param>
    /// <param name="path">The path, starting with /v1/.</param>
    /// <param name="responseType">How to read the answer, for example ZuvoSignJson.Context.Envelope.</param>
    /// <param name="query">Query values; a null value is left out.</param>
    /// <param name="body">A JSON body.</param>
    /// <param name="files">Files to send as multipart.</param>
    /// <param name="options">Per request options.</param>
    /// <param name="cancellationToken">Stops the request.</param>
    /// <returns>The answer.</returns>
    public Task<T> RequestAsync<T>(string method, string path, JsonTypeInfo<T> responseType, IEnumerable<KeyValuePair<string, string?>>? query = null, JsonNode? body = null, IEnumerable<FileUpload>? files = null, RequestOptions? options = null, CancellationToken cancellationToken = default)
    {
        if (responseType is null)
        {
            throw new ZuvoSignConfigurationException("responseType is required.", "invalid_option", "responseType");
        }

        var (m, q) = CheckGeneric(method, path, query);
        JsonBody? json = null;
        if (body is not null)
        {
            using var buffer = new MemoryStream();
            using (var writer = new Utf8JsonWriter(buffer))
            {
                body.WriteTo(writer);
            }

            json = JsonBody.FromUtf8(buffer.ToArray());
        }

        var op = new Operation("request", m, path, "client", "request", "", "RequestAsync", files is not null, false, null, null);
        return SendJsonAsync(op, path, q, json, responseType, options, cancellationToken, files?.ToList());
    }

    /// <summary>Any call whose answer is a file, by method and path.</summary>
    /// <param name="method">Usually GET.</param>
    /// <param name="path">The path, starting with /v1/.</param>
    /// <param name="query">Query values; a null value is left out.</param>
    /// <param name="options">Per request options.</param>
    /// <param name="cancellationToken">Stops the request.</param>
    /// <returns>The file. Dispose it when done.</returns>
    public Task<DownloadedFile> RequestFileAsync(string method, string path, IEnumerable<KeyValuePair<string, string?>>? query = null, RequestOptions? options = null, CancellationToken cancellationToken = default)
    {
        var (m, q) = CheckGeneric(method, path, query);
        return SendFileAsync(new Operation("request", m, path, "client", "request", "", "RequestFileAsync", false, true, null, null), path, q, options, cancellationToken);
    }

    private static (string Method, List<KeyValuePair<string, string>> Query) CheckGeneric(string method, string path, IEnumerable<KeyValuePair<string, string?>>? query)
    {
        if (string.IsNullOrEmpty(method) || method.Any(c => c < 'A' || (c > 'Z' && c < 'a') || c > 'z'))
        {
            throw new ZuvoSignConfigurationException("method is a word like GET or POST.", "invalid_option", "method");
        }

        if (path is null || path.Length == 0 || path[0] != '/')
        {
            throw new ZuvoSignConfigurationException("A path starts with /, for example /v1/envelopes.", "invalid_path", "path");
        }

        var q = new List<KeyValuePair<string, string>>();
        foreach (var kv in query ?? [])
        {
            if (kv.Value is not null)
            {
                q.Add(new KeyValuePair<string, string>(kv.Key, kv.Value));
            }
        }

        return (method.ToUpperInvariant(), q);
    }

    // ------------------------------------------------------------------ the pipeline

    internal async Task<T> SendJsonAsync<T>(Operation op, string path, List<KeyValuePair<string, string>>? query, JsonBody? body, JsonTypeInfo<T> typeInfo, RequestOptions? options, CancellationToken cancellationToken, IReadOnlyCollection<FileUpload>? files = null)
    {
        var prepared = await PrepareAsync(op.Method, path, query, body, files, options, binary: false, cancellationToken).ConfigureAwait(false);
        try
        {
            var (status, headers, content) = await SendWithRetriesAsync(prepared, options, cancellationToken).ConfigureAwait(false);
            var bytes = content.Length == 0 ? "{}"u8.ToArray() : content;
            try
            {
                return JsonSerializer.Deserialize(bytes, typeInfo)!;
            }
            catch (JsonException)
            {
                throw Errors.NotJson(status, content, headers);
            }
        }
        finally
        {
            prepared.ReleaseOwned();
        }
    }

    internal async Task<DownloadedFile> SendFileAsync(Operation op, string path, List<KeyValuePair<string, string>>? query, RequestOptions? options, CancellationToken cancellationToken)
    {
        var prepared = await PrepareAsync(op.Method, path, query, null, null, options, binary: true, cancellationToken).ConfigureAwait(false);
        var response = await SendWithRetriesAsync(prepared, options, cancellationToken, binary: true).ConfigureAwait(false);
        var r = response.Response!;
        try
        {
            var disposition = r.Content.Headers.TryGetValues("Content-Disposition", out var d) ? string.Join(", ", d) : null;
            var name = DownloadedFile.FileNameOf(disposition) ?? "download";
            var type = r.Content.Headers.ContentType?.MediaType ?? "application/octet-stream";
#if NETSTANDARD2_0
            var stream = await r.Content.ReadAsStreamAsync().ConfigureAwait(false);
#else
            var stream = await r.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
#endif
            return new DownloadedFile(stream, name, type, r.Content.Headers.ContentLength, r);
        }
        catch
        {
            r.Dispose();
            throw;
        }
    }

    private async Task<Prepared> PrepareAsync(string method, string path, List<KeyValuePair<string, string>>? query, JsonBody? body, IReadOnlyCollection<FileUpload>? files, RequestOptions? options, bool binary, CancellationToken cancellationToken)
    {
        var url = new StringBuilder(BaseUrl).Append(path);
        if (query is { Count: > 0 })
        {
            url.Append('?').Append(string.Join("&", query.Select(kv => Uri.EscapeDataString(kv.Key) + "=" + Uri.EscapeDataString(kv.Value))));
        }

        string? idempotencyKey = null;
        if (WriteMethods.Contains(method))
        {
            idempotencyKey = options?.IdempotencyKey ?? "zs-sdk-" + Guid.NewGuid().ToString("D");
            if (idempotencyKey.Length == 0 || idempotencyKey.Length > 255 || idempotencyKey.Any(c => c < '\x21' || c > '\x7e'))
            {
                throw new ZuvoSignConfigurationException("The idempotency key is 1 to 255 visible ASCII characters.", "idempotency_key_invalid", "IdempotencyKey");
            }
        }
        else if (options?.IdempotencyKey is not null)
        {
            throw new ZuvoSignConfigurationException("An idempotency key is only for writes (POST, PUT, PATCH, DELETE).", "invalid_option", "IdempotencyKey");
        }

        if (options?.MaxRetries is < 0)
        {
            throw new ZuvoSignConfigurationException("MaxRetries is 0 or more.", "invalid_option", "MaxRetries");
        }

        if (options?.Timeout is TimeSpan t && (t <= TimeSpan.Zero || t == System.Threading.Timeout.InfiniteTimeSpan))
        {
            throw new ZuvoSignConfigurationException("Timeout is a time above 0.", "invalid_option", "Timeout");
        }

        List<PreparedFile>? prepared = null;
        if (files is not null && files.Count > 0)
        {
            if (files.Count > FileUpload.MaxFiles)
            {
                throw new ZuvoSignConfigurationException($"At most {FileUpload.MaxFiles} files go in one request; {files.Count} were given.", "too_many_files", "file");
            }

            prepared = [];
            try
            {
                foreach (var f in files)
                {
                    if (f is null)
                    {
                        throw new ZuvoSignConfigurationException("A file in the list is null.", "invalid_file", "file");
                    }

                    prepared.Add(await f.PrepareAsync(cancellationToken).ConfigureAwait(false));
                }
            }
            catch
            {
                foreach (var p in prepared)
                {
                    p.Owned?.Dispose();
                }

                throw;
            }
        }

        return new Prepared(this, method, url.ToString(), idempotencyKey, body, prepared, binary);
    }

    private async Task<Answer> SendWithRetriesAsync(Prepared prepared, RequestOptions? options, CancellationToken cancellationToken, bool binary = false)
    {
        var maxRetries = options?.MaxRetries ?? MaxRetries;
        var timeout = options?.Timeout ?? Timeout;
        for (var attempt = 0; ; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ZuvoSignException error;
            using (var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
            {
                timeoutCts.CancelAfter(timeout);
                HttpResponseMessage? response = null;
                try
                {
                    using (var request = prepared.Build())
                    {
                        response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeoutCts.Token).ConfigureAwait(false);
                    }

                    var headers = LastResponse.HeadersOf(response);
                    Volatile.Write(ref _last, new LastResponse((int)response.StatusCode, headers, prepared.Method, prepared.Url));
                    var status = (int)response.StatusCode;
                    if (status >= 200 && status < 300 && binary)
                    {
                        return new Answer(status, headers, [], response);
                    }

                    var content = await ReadAllAsync(response.Content, timeoutCts.Token).ConfigureAwait(false);
                    response.Dispose();
                    response = null;
                    if (status >= 200 && status < 300)
                    {
                        return new Answer(status, headers, content, null);
                    }

                    headers.TryGetValue("retry-after", out var retryAfter);
                    error = Errors.FromResponse(status, content, headers, ParseRetryAfter(retryAfter, UtcNow()));
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    response?.Dispose();
                    throw;
                }
                catch (OperationCanceledException e)
                {
                    // Our own timeout, or the HttpClient's: either way no answer in time.
                    response?.Dispose();
                    error = new ZuvoSignTimeoutException($"No answer from {BaseUrl} within {timeout.TotalSeconds.ToString("0.###", CultureInfo.InvariantCulture)} seconds.", "timeout", e);
                }
                catch (HttpRequestException e)
                {
                    response?.Dispose();
                    if (FindOwn(e) is ZuvoSignException own)
                    {
                        throw own;
                    }

                    error = new ZuvoSignConnectionException($"Could not reach {BaseUrl}: {e.GetType().Name}.", "connection_error", e);
                }
                catch (IOException e)
                {
                    response?.Dispose();
                    error = new ZuvoSignConnectionException($"Could not reach {BaseUrl}: {e.GetType().Name}.", "connection_error", e);
                }
            }

            var delay = DelayFor(error, attempt, maxRetries);
            if (delay is null)
            {
                throw error;
            }

            await DelayAsync(delay.Value, cancellationToken).ConfigureAwait(false);
        }
    }

    private static ZuvoSignException? FindOwn(Exception e)
    {
        for (Exception? x = e; x is not null; x = x.InnerException)
        {
            if (x is ZuvoSignException z)
            {
                return z;
            }
        }

        return null;
    }

    private static async Task<byte[]> ReadAllAsync(HttpContent content, CancellationToken cancellationToken)
    {
#if NETSTANDARD2_0
        using var stream = await content.ReadAsStreamAsync().ConfigureAwait(false);
#else
        using var stream = await content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
#endif
        using var memory = new MemoryStream();
        await stream.CopyToAsync(memory, 81920, cancellationToken).ConfigureAwait(false);
        return memory.ToArray();
    }

    /// <summary>The wait before retry <paramref name="attempt"/> (0 first), or null when the error is final.</summary>
    internal TimeSpan? DelayFor(ZuvoSignException error, int attempt, int maxRetries)
    {
        if (attempt >= maxRetries)
        {
            return null;
        }

        if (error is ZuvoSignConnectionException)
        {
            return Backoff(attempt);
        }

        if (error is not ZuvoSignApiException || error.Status is not int status || !RetryStatuses.Contains(status))
        {
            return null;
        }

        var wait = error.RetryAfter ?? Backoff(attempt);
        return wait > LongestWait ? null : wait;
    }

    /// <summary>0.5 s doubling, at most 30 s, minus up to 25 percent.</summary>
    internal TimeSpan Backoff(int attempt)
    {
        var seconds = Math.Min(30.0, 0.5 * Math.Pow(2, attempt));
        return TimeSpan.FromSeconds(seconds - (seconds * 0.25 * NextRandom()));
    }

    /// <summary>Retry-After as a time to wait, from a number of seconds or an HTTP date.</summary>
    internal static TimeSpan? ParseRetryAfter(string? value, DateTimeOffset now)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var v = value!.Trim();
        if (double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out var seconds))
        {
            if (double.IsNaN(seconds))
            {
                return null;
            }

            return TimeSpan.FromSeconds(Math.Min(Math.Max(0, seconds), 1e9));
        }

        if (DateTimeOffset.TryParseExact(v, "r", CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var at)
            || DateTimeOffset.TryParse(v, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out at))
        {
            var wait = at - now;
            return wait < TimeSpan.Zero ? TimeSpan.Zero : wait;
        }

        return null;
    }

    // ------------------------------------------------------------------ settings

    internal static string ResolveApiKey(string? apiKey, Func<string, string?> env)
    {
        var key = apiKey;
        if (key is null)
        {
            key = env("ZUVOSIGN_API_KEY");
            if (string.IsNullOrEmpty(key))
            {
                key = env("ZUVOSIGN_KEY");
            }
        }

        if (string.IsNullOrEmpty(key))
        {
            throw new ZuvoSignConfigurationException(
                "No API key. Set ApiKey, or the ZUVOSIGN_API_KEY environment variable. Make a test key (zs_test_...) under Developers on zuvosign.com.",
                "missing_api_key");
        }

        key = key!.Trim();
        if (!key.StartsWith("zs_test_", StringComparison.Ordinal) && !key.StartsWith("zs_live_", StringComparison.Ordinal))
        {
            throw new ZuvoSignConfigurationException("This is not a ZuvoSign API key: a key starts with zs_test_ or zs_live_.", "invalid_api_key");
        }

        if (key.Any(char.IsWhiteSpace) || key.Length < 12)
        {
            throw new ZuvoSignConfigurationException("The API key looks cut or has spaces in it. Copy it again.", "invalid_api_key");
        }

        return key;
    }

    internal static string ResolveBaseUrl(string? baseUrl, Func<string, string?> env)
    {
        var raw = baseUrl;
        if (string.IsNullOrEmpty(raw))
        {
            raw = env("ZUVOSIGN_BASE_URL");
        }

        if (string.IsNullOrEmpty(raw))
        {
            raw = DefaultBaseUrl;
        }

        raw = raw!.Trim().TrimEnd('/');
        if (!Uri.TryCreate(raw, UriKind.Absolute, out var u) || (u.Scheme != Uri.UriSchemeHttp && u.Scheme != Uri.UriSchemeHttps) || string.IsNullOrEmpty(u.Host))
        {
            throw new ZuvoSignConfigurationException($"The base URL \"{raw}\" is not an http(s) URL.", "invalid_base_url");
        }

        var host = u.Host.Trim('[', ']');
        if (u.Scheme == Uri.UriSchemeHttp && !LocalHosts.Contains(host))
        {
            throw new ZuvoSignConfigurationException(
                "The base URL must start with https:// (http:// only for localhost), so the key is never sent in the clear.",
                "invalid_base_url");
        }

        if (u.Query.Length > 0 || u.Fragment.Length > 0 || u.UserInfo.Length > 0 || raw.IndexOfAny(['@', '?', '#']) >= 0)
        {
            throw new ZuvoSignConfigurationException("The base URL takes no query, fragment or user name.", "invalid_base_url");
        }

        return raw;
    }

#if NETSTANDARD2_0
    private static HttpClientHandler CreateHandler()
    {
        return new HttpClientHandler { AllowAutoRedirect = false };
    }
#else
    private static SocketsHttpHandler CreateHandler()
    {
        return new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            PooledConnectionLifetime = TimeSpan.FromMinutes(5),
            AutomaticDecompression = System.Net.DecompressionMethods.All,
        };
    }
#endif

    private static string ReadVersion()
    {
        var v = typeof(ZuvoSignClient).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "0.0.0";
        var plus = v.IndexOf('+');
        return plus >= 0 ? v.Substring(0, plus) : v;
    }

    // ------------------------------------------------------------------ one request

    private readonly struct Answer
    {
        public Answer(int status, IReadOnlyDictionary<string, string> headers, byte[] content, HttpResponseMessage? response)
        {
            Status = status;
            Headers = headers;
            Content = content;
            Response = response;
        }

        public int Status { get; }

        public IReadOnlyDictionary<string, string> Headers { get; }

        public byte[] Content { get; }

        public HttpResponseMessage? Response { get; }

        public void Deconstruct(out int status, out IReadOnlyDictionary<string, string> headers, out byte[] content)
        {
            status = Status;
            headers = Headers;
            content = Content;
        }
    }

    /// <summary>One request, built once and sent the same way on every try (the same Idempotency-Key, the same body).</summary>
    private sealed class Prepared
    {
        private readonly ZuvoSignClient _client;
        private readonly string? _idempotencyKey;
        private readonly JsonBody? _body;
        private readonly List<PreparedFile>? _files;
        private readonly bool _binary;
        private readonly string _boundary = "zuvosign-" + Guid.NewGuid().ToString("N");

        public Prepared(ZuvoSignClient client, string method, string url, string? idempotencyKey, JsonBody? body, List<PreparedFile>? files, bool binary)
        {
            _client = client;
            Method = method;
            Url = url;
            _idempotencyKey = idempotencyKey;
            _body = body;
            _files = files;
            _binary = binary;
        }

        public string Method { get; }

        public string Url { get; }

        public HttpRequestMessage Build()
        {
            var request = new HttpRequestMessage(new HttpMethod(Method), new Uri(Url, UriKind.Absolute));
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _client._apiKey);
            request.Headers.TryAddWithoutValidation("Accept", _binary ? "*/*" : "application/json");
            request.Headers.TryAddWithoutValidation("User-Agent", UserAgent);
            if (_client.ApiVersion is not null)
            {
                request.Headers.TryAddWithoutValidation("ZuvoSign-Version", _client.ApiVersion);
            }

            if (_idempotencyKey is not null)
            {
                request.Headers.TryAddWithoutValidation("Idempotency-Key", _idempotencyKey);
            }

            if (_files is { Count: > 0 })
            {
                var multipart = new MultipartFormDataContent(_boundary);
#if !NETSTANDARD2_0
                multipart.HeaderEncodingSelector = (_, _) => Encoding.UTF8;
#endif
                if (_body is not null && !_body.IsEmpty)
                {
                    var data = new ByteArrayContent(_body.Utf8);
                    data.Headers.TryAddWithoutValidation("Content-Disposition", "form-data; name=\"data\"");
                    multipart.Add(data);
                }

                foreach (var f in _files)
                {
                    var part = f.CreateContent();
                    part.Headers.TryAddWithoutValidation("Content-Disposition", $"form-data; name=\"file\"; filename=\"{f.File.SafeName}\"");
                    part.Headers.TryAddWithoutValidation("Content-Type", f.File.ContentType);
                    multipart.Add(part);
                }

                request.Content = multipart;
            }
            else if (_body is not null)
            {
                var json = new ByteArrayContent(_body.Utf8);
                json.Headers.ContentType = new MediaTypeHeaderValue("application/json");
                request.Content = json;
            }

            return request;
        }

        public void ReleaseOwned()
        {
            if (_files is null)
            {
                return;
            }

            foreach (var f in _files)
            {
                f.Owned?.Dispose();
            }
        }
    }
}
