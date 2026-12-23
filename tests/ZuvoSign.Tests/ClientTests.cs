using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace ZuvoSign.Tests;

public class OptionsTests
{
    private static ZuvoSignClient Make(string? key, string? url = null, Dictionary<string, string>? env = null)
        => new(new ZuvoSignClientOptions { ApiKey = key, BaseUrl = url, EnvironmentReader = n => env is not null && env.TryGetValue(n, out var v) ? v : null });

    [Fact]
    public void Key_from_argument_then_ZUVOSIGN_API_KEY_then_ZUVOSIGN_KEY()
    {
        var k = TestKeys.Fake();
        Assert.Equal("test", Make(k).ApiKeyMode);
        Assert.Equal("live", Make(null, env: new() { ["ZUVOSIGN_KEY"] = TestKeys.Fake("live") }).ApiKeyMode);
        var c = Make(null, env: new() { ["ZUVOSIGN_KEY"] = TestKeys.Fake("live"), ["ZUVOSIGN_API_KEY"] = k });
        Assert.Equal("test", c.ApiKeyMode);
        Assert.DoesNotContain(k, c.ToString(), StringComparison.Ordinal);
        // An empty ZUVOSIGN_API_KEY falls through to ZUVOSIGN_KEY.
        Assert.Equal("live", Make(null, env: new() { ["ZUVOSIGN_API_KEY"] = "", ["ZUVOSIGN_KEY"] = TestKeys.Fake("live") }).ApiKeyMode);
        // The key is trimmed.
        Assert.Equal("test", Make("  " + k + "\n").ApiKeyMode);
    }

    [Fact]
    public void Missing_key_is_refused_before_any_request()
    {
        var e = Assert.Throws<ZuvoSignConfigurationException>(() => Make(null));
        Assert.Equal("missing_api_key", e.Code);
        Assert.Equal("missing_api_key", Assert.Throws<ZuvoSignConfigurationException>(() => Make("")).Code);
    }

    [Theory]
    [InlineData("sk_test_123456789")]
    [InlineData("zs_oat_123456789012")]
    [InlineData("zs_test")]
    [InlineData("zs_test_ab cd ef gh")]
    [InlineData("Bearer zs_test_x")]
    [InlineData("zs_live_")]
    public void Key_prefix_and_shape_refused(string bad)
    {
        Assert.Equal("invalid_api_key", Assert.Throws<ZuvoSignConfigurationException>(() => Make(bad)).Code);
    }

    [Theory]
    [InlineData("http://api.zuvosign.com")]
    [InlineData("http://192.168.1.5:3000")]
    [InlineData("ftp://localhost")]
    [InlineData("https://")]
    [InlineData("https://u:p@api.zuvosign.com")]
    [InlineData("https://api.zuvosign.com/?x=1")]
    [InlineData("https://api.zuvosign.com/#top")]
    [InlineData("api.zuvosign.com")]
    public void Base_url_must_be_https(string url)
    {
        Assert.Equal("invalid_base_url", Assert.Throws<ZuvoSignConfigurationException>(() => Make(TestKeys.Fake(), url)).Code);
    }

    [Theory]
    [InlineData("http://localhost:4000")]
    [InlineData("http://127.0.0.1:4000/")]
    [InlineData("http://[::1]:4000")]
    [InlineData("https://api.zuvosign.com")]
    [InlineData("https://api.zuvosign.com///")]
    public void Base_url_allowed(string url)
    {
        Assert.Equal(url.TrimEnd('/'), Make(TestKeys.Fake(), url).BaseUrl);
    }

    [Fact]
    public void Base_url_from_env_and_default()
    {
        Assert.Equal("http://localhost:9999", Make(TestKeys.Fake(), env: new() { ["ZUVOSIGN_BASE_URL"] = "http://localhost:9999" }).BaseUrl);
        Assert.Equal(ZuvoSignClient.DefaultBaseUrl, Make(TestKeys.Fake()).BaseUrl);
    }

    [Fact]
    public void Bad_retries_and_timeout_refused()
    {
        Assert.Equal("invalid_option", Assert.Throws<ZuvoSignConfigurationException>(() => new ZuvoSignClient(new ZuvoSignClientOptions { ApiKey = TestKeys.Fake(), MaxRetries = -1 })).Code);
        Assert.Equal("invalid_option", Assert.Throws<ZuvoSignConfigurationException>(() => new ZuvoSignClient(new ZuvoSignClientOptions { ApiKey = TestKeys.Fake(), Timeout = TimeSpan.Zero })).Code);
        var ok = new ZuvoSignClient(new ZuvoSignClientOptions { ApiKey = TestKeys.Fake(), MaxRetries = 0 });
        Assert.Equal(0, ok.MaxRetries);
        Assert.Equal(TimeSpan.FromSeconds(60), ok.Timeout);
        Assert.Equal(3, new ZuvoSignClient(TestKeys.Fake()).MaxRetries);
    }

    [Fact]
    public void Process_environment_is_read_when_no_reader_is_given()
    {
        // ZUVOSIGN_API_KEY in the real environment of this test run (it is unset in CI): a clear error or the env key.
        var fromEnv = Environment.GetEnvironmentVariable("ZUVOSIGN_API_KEY") ?? Environment.GetEnvironmentVariable("ZUVOSIGN_KEY");
        if (string.IsNullOrEmpty(fromEnv))
        {
            Assert.Equal("missing_api_key", Assert.Throws<ZuvoSignConfigurationException>(() => new ZuvoSignClient()).Code);
        }
        else
        {
            Assert.NotNull(new ZuvoSignClient());
        }
    }
}

public class HeaderTests
{
    [Fact]
    public async Task Headers_on_a_read()
    {
        using var h = new Harness();
        await h.Client.Usage.GetAsync();
        var r = h.Last;
        Assert.StartsWith("Bearer zs_test_", r.Header("authorization"), StringComparison.Ordinal);
        Assert.Equal("application/json", r.Header("accept"));
        Assert.Equal("zuvosign-dotnet/" + ZuvoSignClient.Version, r.Header("user-agent"));
        Assert.Null(r.Header("idempotency-key"));
        Assert.Null(r.Header("zuvosign-version"));
        Assert.Equal("GET", r.Method);
        Assert.Empty(r.Body);
    }

    [Fact]
    public async Task Api_version_header()
    {
        using var h = new Harness(apiVersion: "2026-12-17");
        await h.Client.Usage.GetAsync();
        Assert.Equal("2026-12-17", h.Last.Header("zuvosign-version"));
    }

    [Fact]
    public async Task Every_write_gets_its_own_idempotency_key()
    {
        using var h = new Harness();
        var e = await h.Client.Envelopes.CreateAsync(new EnvelopesCreateParams { Title = "Lease renewal" });
        await h.Client.Envelopes.UpdateAsync(e.Id, new EnvelopesUpdateParams { Title = "Lease renewal 2027" });
        await h.Client.Envelopes.DeleteAsync(e.Id);
        var keys = h.Requests.Select(r => r.Header("idempotency-key")).ToList();
        Assert.All(keys, k => Assert.Matches("^zs-sdk-[0-9a-f]{8}-[0-9a-f]{4}-4[0-9a-f]{3}-[89ab][0-9a-f]{3}-[0-9a-f]{12}$", k));
        Assert.Equal(3, keys.Distinct().Count());
    }

    [Fact]
    public async Task Callers_own_idempotency_key_and_replay()
    {
        using var h = new Harness();
        var opts = new RequestOptions { IdempotencyKey = "lease-2026-0001" };
        var a = await h.Client.Envelopes.CreateAsync(new EnvelopesCreateParams { Title = "Office lease" }, options: opts);
        Assert.False(h.Client.LastResponse!.IdempotentReplayed);
        var b = await h.Client.Envelopes.CreateAsync(new EnvelopesCreateParams { Title = "Office lease" }, options: opts);
        Assert.Equal(a.Id, b.Id);
        Assert.Equal("true", h.Client.LastResponse!.Headers["Idempotent-Replayed"]);
        Assert.True(h.Client.LastResponse.IdempotentReplayed);
        Assert.Equal(new[] { "lease-2026-0001", "lease-2026-0001" }, h.Requests.Select(r => r.Header("idempotency-key")));
    }

    [Theory]
    [InlineData("has space")]
    [InlineData("")]
    [InlineData("tab\tkey")]
    [InlineData("ключ")]
    public async Task Idempotency_key_checked(string key)
    {
        using var h = new Harness();
        var e = await Assert.ThrowsAsync<ZuvoSignConfigurationException>(() => h.Client.Envelopes.CreateAsync(new EnvelopesCreateParams { Title = "x" }, options: new RequestOptions { IdempotencyKey = key }));
        Assert.Equal("idempotency_key_invalid", e.Code);
        Assert.Empty(h.Requests);
    }

    [Fact]
    public async Task Idempotency_key_length_limit()
    {
        using var h = new Harness();
        await Assert.ThrowsAsync<ZuvoSignConfigurationException>(() => h.Client.Envelopes.CreateAsync(new EnvelopesCreateParams { Title = "x" }, options: new RequestOptions { IdempotencyKey = new string('k', 256) }));
        await h.Client.Envelopes.CreateAsync(new EnvelopesCreateParams { Title = "x" }, options: new RequestOptions { IdempotencyKey = new string('k', 255) });
        Assert.Single(h.Requests);
    }

    [Fact]
    public async Task Idempotency_key_on_a_read_is_a_configuration_error()
    {
        using var h = new Harness();
        var e = await Assert.ThrowsAsync<ZuvoSignConfigurationException>(() => h.Client.Usage.GetAsync(new RequestOptions { IdempotencyKey = "abc" }));
        Assert.Equal("invalid_option", e.Code);
        Assert.Empty(h.Requests);
    }

    [Fact]
    public async Task Last_response()
    {
        using var h = new Harness();
        Assert.Null(h.Client.LastResponse);
        await h.Client.Usage.GetAsync();
        var lr = h.Client.LastResponse!;
        Assert.Equal(200, lr.Status);
        Assert.StartsWith("req_", lr.RequestId, StringComparison.Ordinal);
        Assert.Equal("GET", lr.Method);
        Assert.Equal("https://api.zuvosign.test/v1/usage", lr.Url);
        Assert.Contains("Status=200", lr.ToString(), StringComparison.Ordinal);
    }
}

public class RetryTests
{
    [Fact]
    public async Task Retry_429_honours_retry_after_seconds_with_the_same_key()
    {
        using var h = new Harness();
        h.Api.Force("POST /v1/envelopes", 429, FakeApi.Error(429, "rate_limited", "Too many requests."), new() { ["Retry-After"] = "7" }, times: 2);
        var e = await h.Client.Envelopes.CreateAsync(new EnvelopesCreateParams { Title = "Retry check" });
        Assert.Equal("envelope", e.Object);
        Assert.Equal(new[] { TimeSpan.FromSeconds(7), TimeSpan.FromSeconds(7) }, h.Sleeps);
        Assert.Equal(3, h.Requests.Count);
        Assert.Single(h.Requests.Select(r => r.Header("idempotency-key")).Distinct());
        // The body is the same on every try too.
        Assert.Single(h.Requests.Select(r => Convert.ToBase64String(r.Body)).Distinct());
    }

    [Fact]
    public async Task Retry_503_honours_retry_after_http_date()
    {
        using var h = new Harness();
        var now = new DateTimeOffset(2026, 12, 23, 10, 0, 0, TimeSpan.Zero);
        h.Client.UtcNow = () => now;
        h.Api.Force("GET /v1/usage", 503, FakeApi.Error(503, "sending_paused", "Paused."), new() { ["Retry-After"] = now.AddSeconds(20).ToString("r") });
        await h.Client.Usage.GetAsync();
        Assert.Equal(new[] { TimeSpan.FromSeconds(20) }, h.Sleeps);
    }

    [Fact]
    public async Task Retry_after_date_in_the_past_waits_nothing()
    {
        using var h = new Harness();
        h.Api.Force("GET /v1/usage", 503, FakeApi.Error(503, "sending_paused", "Paused."), new() { ["Retry-After"] = "Wed, 21 Oct 2015 07:28:00 GMT" });
        await h.Client.Usage.GetAsync();
        Assert.Equal(new[] { TimeSpan.Zero }, h.Sleeps);
    }

    [Fact]
    public async Task Backoff_without_retry_after()
    {
        using var h = new Harness();
        h.Api.Force("GET /v1/usage", 500, FakeApi.Error(500, "server_error", "On our side."), times: 3);
        await h.Client.Usage.GetAsync();
        Assert.Equal(3, h.Sleeps.Count);
        for (var i = 0; i < 3; i++)
        {
            var b = 0.5 * Math.Pow(2, i);
            Assert.InRange(h.Sleeps[i].TotalSeconds, b * 0.75, b);
        }
    }

    [Fact]
    public void Backoff_is_capped_at_30_seconds_with_jitter()
    {
        using var h = new Harness();
        h.Client.NextRandom = () => 0;
        Assert.Equal(TimeSpan.FromSeconds(0.5), h.Client.Backoff(0));
        Assert.Equal(TimeSpan.FromSeconds(30), h.Client.Backoff(10));
        h.Client.NextRandom = () => 1;
        Assert.Equal(TimeSpan.FromSeconds(0.375), h.Client.Backoff(0));
        Assert.Equal(TimeSpan.FromSeconds(22.5), h.Client.Backoff(10));
    }

    [Fact]
    public async Task Retries_run_out()
    {
        using var h = new Harness();
        h.Api.Force("GET /v1/usage", 502, "<html>Bad gateway</html>", times: 10);
        var e = await Assert.ThrowsAsync<ZuvoSignServerException>(() => h.Client.Usage.GetAsync());
        Assert.Equal(3, h.Sleeps.Count);
        Assert.Equal(4, h.Requests.Count);
        Assert.Equal("http_502", e.Code);
        Assert.StartsWith("[502] ", e.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Max_retries_zero()
    {
        using var h = new Harness(maxRetries: 0);
        h.Api.Force("GET /v1/usage", 429, FakeApi.Error(429, "rate_limited", "Slow down."), new() { ["Retry-After"] = "1" });
        var e = await Assert.ThrowsAsync<ZuvoSignRateLimitException>(() => h.Client.Usage.GetAsync());
        Assert.Equal(TimeSpan.FromSeconds(1), e.RetryAfter);
        Assert.Empty(h.Sleeps);
    }

    [Fact]
    public async Task Per_request_max_retries()
    {
        using var h = new Harness();
        h.Api.Force("GET /v1/usage", 500, FakeApi.Error(500, "server_error", "On our side."), times: 5);
        await Assert.ThrowsAsync<ZuvoSignServerException>(() => h.Client.Usage.GetAsync(new RequestOptions { MaxRetries = 1 }));
        Assert.Single(h.Sleeps);
        Assert.Equal(2, h.Requests.Count);
    }

    [Fact]
    public async Task Wait_over_120_seconds_is_not_slept()
    {
        using var h = new Harness();
        h.Api.Force("GET /v1/usage", 429, FakeApi.Error(429, "too_many_failed_keys", "Wait 15 minutes."), new() { ["Retry-After"] = "900" });
        var e = await Assert.ThrowsAsync<ZuvoSignRateLimitException>(() => h.Client.Usage.GetAsync());
        Assert.Empty(h.Sleeps);
        Assert.Equal(TimeSpan.FromSeconds(900), e.RetryAfter);
        Assert.Equal("too_many_failed_keys", e.Code);
    }

    [Fact]
    public async Task Wait_of_exactly_120_seconds_is_slept()
    {
        using var h = new Harness();
        h.Api.Force("GET /v1/usage", 503, FakeApi.Error(503, "sending_paused", "Paused."), new() { ["Retry-After"] = "120" });
        await h.Client.Usage.GetAsync();
        Assert.Equal(new[] { TimeSpan.FromSeconds(120) }, h.Sleeps);
    }

    [Fact]
    public async Task Polled_too_often_waits_for_retry_after()
    {
        using var h = new Harness();
        var e = await h.Client.Envelopes.CreateAsync(new EnvelopesCreateParams { Title = "Poll check" });
        h.Api.Force("GET /v1/envelopes/", 429, FakeApi.Error(429, "envelope_polled_too_often", "Use webhooks."), new() { ["Retry-After"] = "12" });
        Assert.Equal(e.Id, (await h.Client.Envelopes.GetAsync(e.Id)).Id);
        Assert.Equal(new[] { TimeSpan.FromSeconds(12) }, h.Sleeps);
    }

    [Theory]
    [InlineData(400)]
    [InlineData(401)]
    [InlineData(403)]
    [InlineData(404)]
    [InlineData(409)]
    [InlineData(413)]
    [InlineData(415)]
    [InlineData(422)]
    [InlineData(501)]
    public async Task No_retry_on_other_statuses(int status)
    {
        using var h = new Harness();
        h.Api.Force("GET /v1/usage", status, FakeApi.Error(status, "parameter_invalid", "Wrong."), new() { ["Retry-After"] = "1" }, times: 5);
        await Assert.ThrowsAnyAsync<ZuvoSignApiException>(() => h.Client.Usage.GetAsync());
        Assert.Empty(h.Sleeps);
        Assert.Single(h.Requests);
    }

    [Fact]
    public async Task Network_errors_retry_with_the_same_key()
    {
        using var h = new Harness();
        h.Api.Transport = (_, n, _) => n <= 2 ? throw new HttpRequestException("refused", new System.Net.Sockets.SocketException(111)) : Task.FromResult<HttpResponseMessage?>(null);
        var e = await h.Client.Envelopes.CreateAsync(new EnvelopesCreateParams { Title = "Network check" });
        Assert.Equal("envelope", e.Object);
        Assert.Equal(3, h.Requests.Count);
        Assert.Equal(2, h.Sleeps.Count);
        Assert.Single(h.Requests.Select(r => r.Header("idempotency-key")).Distinct());
    }

    [Fact]
    public async Task Network_error_final()
    {
        using var h = new Harness(maxRetries: 1);
        h.Api.Transport = (_, _, _) => throw new HttpRequestException("refused");
        var e = await Assert.ThrowsAsync<ZuvoSignConnectionException>(() => h.Client.Usage.GetAsync());
        Assert.IsNotType<ZuvoSignTimeoutException>(e);
        Assert.Equal("connection_error", e.Code);
        Assert.IsType<HttpRequestException>(e.InnerException);
        Assert.Single(h.Sleeps);
    }

    [Fact]
    public async Task Timeout_is_a_timeout_error_and_is_retried()
    {
        using var h = new Harness(maxRetries: 2, timeout: TimeSpan.FromMilliseconds(50));
        h.Api.Transport = async (_, _, ct) =>
        {
            await Task.Delay(TimeSpan.FromSeconds(5), ct);
            return null;
        };
        var e = await Assert.ThrowsAsync<ZuvoSignTimeoutException>(() => h.Client.Usage.GetAsync());
        Assert.Equal("timeout", e.Code);
        Assert.IsAssignableFrom<ZuvoSignConnectionException>(e);
        Assert.Equal(2, h.Sleeps.Count);
        Assert.Equal(3, h.Requests.Count);
    }

    [Fact]
    public async Task HttpClient_own_timeout_is_a_timeout_error()
    {
        var api = new FakeApi { Transport = async (_, _, ct) => { await Task.Delay(TimeSpan.FromSeconds(5), ct); return null; } };
        using var http = new HttpClient(api) { Timeout = TimeSpan.FromMilliseconds(50) };
        using var c = new ZuvoSignClient(new ZuvoSignClientOptions { ApiKey = TestKeys.Fake(), BaseUrl = "https://api.zuvosign.test", MaxRetries = 0, EnvironmentReader = _ => null }, http);
        await Assert.ThrowsAsync<ZuvoSignTimeoutException>(() => c.Usage.GetAsync());
    }

    [Fact]
    public async Task Caller_cancel_is_an_OperationCanceledException_not_a_timeout()
    {
        using var h = new Harness();
        var started = new TaskCompletionSource();
        h.Api.Transport = async (_, _, ct) =>
        {
            started.SetResult();
            await Task.Delay(TimeSpan.FromSeconds(30), ct);
            return null;
        };
        using var cts = new CancellationTokenSource();
        var call = h.Client.Usage.GetAsync(cancellationToken: cts.Token);
        await started.Task;
        await cts.CancelAsync();
        var e = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => call);
        Assert.IsNotAssignableFrom<ZuvoSignException>(e);
        Assert.Empty(h.Sleeps);
    }

    [Fact]
    public async Task Cancel_before_start_sends_nothing()
    {
        using var h = new Harness();
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => h.Client.Usage.GetAsync(cancellationToken: cts.Token));
        Assert.Empty(h.Requests);
    }

    [Fact]
    public async Task Cancel_during_the_wait_between_retries()
    {
        using var h = new Harness();
        using var cts = new CancellationTokenSource();
        h.Client.DelayAsync = async (d, ct) =>
        {
            await cts.CancelAsync();
            await Task.Delay(d, ct);
        };
        h.Api.Force("GET /v1/usage", 503, FakeApi.Error(503, "sending_paused", "Paused."), new() { ["Retry-After"] = "5" });
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => h.Client.Usage.GetAsync(cancellationToken: cts.Token));
        Assert.Single(h.Requests);
    }

    [Fact]
    public async Task Redirects_are_an_error_not_followed()
    {
        using var h = new Harness();
        h.Api.Force("GET /v1/usage", 302, "", new() { ["Location"] = "https://elsewhere.example.com/steal" });
        var e = await Assert.ThrowsAsync<ZuvoSignApiException>(() => h.Client.Usage.GetAsync());
        Assert.Equal(302, e.Status);
        Assert.Single(h.Requests);
    }

    [Theory]
    [InlineData("7", 7.0)]
    [InlineData(" 2.5 ", 2.5)]
    [InlineData("-3", 0.0)]
    public void Retry_after_numbers(string value, double seconds)
    {
        Assert.Equal(TimeSpan.FromSeconds(seconds), ZuvoSignClient.ParseRetryAfter(value, DateTimeOffset.UtcNow));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("soon")]
    [InlineData("NaN")]
    public void Retry_after_unreadable(string? value)
    {
        Assert.Null(ZuvoSignClient.ParseRetryAfter(value, DateTimeOffset.UtcNow));
    }
}

public class ErrorTests
{
    public static TheoryData<int, string, Type> Cases => new()
    {
        { 400, "parameter_invalid", typeof(ZuvoSignInvalidRequestException) },
        { 404, "resource_missing", typeof(ZuvoSignInvalidRequestException) },
        { 409, "not_open", typeof(ZuvoSignInvalidRequestException) },
        { 413, "file_too_large", typeof(ZuvoSignInvalidRequestException) },
        { 415, "unsupported_content_type", typeof(ZuvoSignInvalidRequestException) },
        { 422, "pdf_unreadable", typeof(ZuvoSignInvalidRequestException) },
        { 401, "invalid_api_key", typeof(ZuvoSignAuthenticationException) },
        { 403, "missing_scope", typeof(ZuvoSignPermissionDeniedException) },
        { 403, "monthly_document_limit", typeof(ZuvoSignPlanLimitException) },
        { 402, "balance_empty", typeof(ZuvoSignPlanLimitException) },
        { 429, "rate_limited", typeof(ZuvoSignRateLimitException) },
        { 409, "idempotency_key_reused", typeof(ZuvoSignIdempotencyException) },
        { 400, "idempotency_key_invalid", typeof(ZuvoSignIdempotencyException) },
        { 500, "server_error", typeof(ZuvoSignServerException) },
        { 503, "webhooks_paused", typeof(ZuvoSignServerException) },
    };

    [Theory]
    [MemberData(nameof(Cases))]
    public async Task Error_classes(int status, string code, Type type)
    {
        using var h = new Harness(maxRetries: 0);
        var body = FakeApi.Error(status, code, "Something is off.", "title", rid: "req_abc123");
        if (code == "monthly_document_limit")
        {
            body["error"]!["type"] = "plan_limit_error";
        }

        if (code == "balance_empty")
        {
            body["error"]!["type"] = "invalid_request_error"; // what the API sends today for 402
        }

        h.Api.Force("GET /v1/usage", status, body);
        var e = await Assert.ThrowsAnyAsync<ZuvoSignApiException>(() => h.Client.Usage.GetAsync());
        Assert.IsType(type, e);
        Assert.IsAssignableFrom<ZuvoSignException>(e);
        Assert.Equal(status, e.Status);
        Assert.Equal(code, e.Code);
        Assert.Equal($"[{status}] Something is off.", e.Message);
        Assert.Equal("title", e.Param);
        Assert.Equal("req_abc123", e.RequestId);
        Assert.EndsWith("#" + code, e.DocUrl, StringComparison.Ordinal);
        Assert.Equal(body.ToJsonString(), JsonSerializer.Serialize(e.BodyJson!.Value));
        Assert.Equal(body["error"]!["type"]!.GetValue<string>(), e.Type);
        Assert.Equal("application/json", e.Headers["content-type"]);
    }

    [Fact]
    public async Task Missing_object()
    {
        using var h = new Harness();
        var e = await Assert.ThrowsAsync<ZuvoSignInvalidRequestException>(() => h.Client.Envelopes.GetAsync("env_" + new string('0', 32)));
        Assert.Equal("resource_missing", e.Code);
        Assert.Equal(404, e.Status);
        Assert.Equal("[404] No envelope has that id.", e.Message);
    }

    [Fact]
    public async Task Non_json_error_page()
    {
        using var h = new Harness();
        h.Api.Force("GET /v1/usage", 403, "<html><body>Blocked by a proxy</body></html>");
        var e = await Assert.ThrowsAsync<ZuvoSignPermissionDeniedException>(() => h.Client.Usage.GetAsync());
        Assert.Equal("http_403", e.Code);
        Assert.StartsWith("[403] ", e.Message, StringComparison.Ordinal);
        Assert.Contains("(text/html)", e.Message, StringComparison.Ordinal);
        Assert.StartsWith("req_", e.RequestId, StringComparison.Ordinal); // from the Request-Id header
        Assert.Contains("Blocked", e.Body, StringComparison.Ordinal);
        Assert.Null(e.BodyJson);
    }

    [Fact]
    public async Task Long_non_json_body_is_cut_at_2000_characters()
    {
        using var h = new Harness(maxRetries: 0);
        h.Api.Force("GET /v1/usage", 500, new string('x', 5000));
        var e = await Assert.ThrowsAsync<ZuvoSignServerException>(() => h.Client.Usage.GetAsync());
        Assert.Equal(2000, e.Body!.Length);
    }

    [Fact]
    public async Task Unknown_error_type_falls_back_on_status()
    {
        using var h = new Harness();
        h.Api.Force("GET /v1/usage", 418, JsonNode.Parse("""{"error":{"type":"teapot_error","code":"teapot","message":"Short and stout."}}"""));
        var e = await Assert.ThrowsAsync<ZuvoSignInvalidRequestException>(() => h.Client.Usage.GetAsync());
        Assert.Equal("teapot", e.Code);
    }

    [Fact]
    public async Task Success_that_is_not_json()
    {
        using var h = new Harness();
        h.Api.Force("GET /v1/usage", 200, "<html>maintenance</html>");
        var e = await Assert.ThrowsAsync<ZuvoSignApiException>(() => h.Client.Usage.GetAsync());
        Assert.Equal("http_200", e.Code);
        Assert.Equal("[200] The API answered with something that is not JSON.", e.Message);
    }

    [Fact]
    public async Task Events_feed_not_open_is_a_clear_error()
    {
        using var h = new Harness();
        foreach (var (code, message) in new[] { ("not_found", "There is nothing at this path."), ("resource_missing", "There is nothing at this path."), ("route_not_found", "There is no GET /v1/events. See the reference.") })
        {
            h.Api.Force("GET /v1/events", 404, FakeApi.Error(404, code, message), times: 2);
            var e = await Assert.ThrowsAsync<ZuvoSignInvalidRequestException>(() => h.Client.Events.ListAsync(new EventsListParams { After = 0 }));
            Assert.Equal(404, e.Status);
            Assert.Equal("events_feed_off", e.Code);
            Assert.Equal("[404] The events feed is not open for your account yet. Webhooks still deliver every event. Write to ZuvoSign to have the feed opened.", e.Message);
            Assert.Equal("req_mock", e.RequestId);
            var e2 = await Assert.ThrowsAsync<ZuvoSignInvalidRequestException>(async () =>
            {
                await foreach (var x in h.Client.Events.ListAllAsync())
                {
                    Assert.Fail("no event expected");
                }
            });
            Assert.Equal("events_feed_off", e2.Code);
        }

        // Any other error on the feed is passed on unchanged.
        h.Api.Force("GET /v1/events", 401, FakeApi.Error(401, "api_key_revoked", "The key was revoked."));
        var e3 = await Assert.ThrowsAsync<ZuvoSignAuthenticationException>(() => h.Client.Events.ListAsync());
        Assert.Equal("api_key_revoked", e3.Code);
        // A 404 with another code is not the feed being off.
        h.Api.Force("GET /v1/events", 404, FakeApi.Error(404, "something_else", "Gone."));
        Assert.Equal("something_else", (await Assert.ThrowsAsync<ZuvoSignInvalidRequestException>(() => h.Client.Events.ListAsync())).Code);
    }

    [Fact]
    public void Exceptions_have_the_standard_constructors()
    {
        Assert.Equal("x", new ZuvoSignServerException("x").Message);
        var inner = new InvalidOperationException("inner");
        Assert.Same(inner, new ZuvoSignTimeoutException("x", inner).InnerException);
        Assert.NotNull(new ZuvoSignConfigurationException().Message);
        Assert.Empty(new ZuvoSignException("x").Headers);
    }
}

public class FileTests
{
    private static string TempPdf(string name = "supplier-agreement.pdf")
    {
        var dir = Directory.CreateTempSubdirectory("zs-dotnet-").FullName;
        var p = Path.Combine(dir, name);
        File.WriteAllBytes(p, "%PDF-1.7\n% invented test file\n%%EOF\n"u8.ToArray());
        return p;
    }

    [Fact]
    public async Task Multipart_shape()
    {
        using var h = new Harness();
        var path = TempPdf();
        await h.Client.Envelopes.CreateAsync(
            new EnvelopesCreateParams
            {
                Title = "Supplier agreement",
                Recipients = [new EnvelopesCreateParamsRecipient { Name = "Lena Ortiz", Email = "lena.ortiz+sign@example.com" }],
            },
            [
                FileUpload.FromPath(path),
                FileUpload.FromBytes("%PDF-1.4 bytes"u8.ToArray()),
                FileUpload.FromStream(new MemoryStream("%PDF annex"u8.ToArray()), "annex.pdf"),
                FileUpload.FromStream(new NonSeekable("%PDF stream"u8.ToArray())),
                FileUpload.FromBytes("png"u8.ToArray(), "seal \"x\"\r\n\\.PNG"),
            ]);
        var r = h.Last;
        Assert.Matches("^multipart/form-data; boundary=\"?zuvosign-[0-9a-f]{32}\"?$", r.Header("content-type"));
        var (data, files) = FakeApi.ParseMultipart(r.Header("content-type")!, r.Body);
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse("""{"title":"Supplier agreement","recipients":[{"name":"Lena Ortiz","email":"lena.ortiz+sign@example.com"}]}"""), data));
        Assert.Contains("lena.ortiz+sign@example.com", Encoding.UTF8.GetString(r.Body), StringComparison.Ordinal); // written as it is, not \u002B
        Assert.Equal(new[] { "file", "file", "file", "file", "file" }, files.Select(f => f.Name));
        Assert.Equal(new[] { "supplier-agreement.pdf", "document.pdf", "annex.pdf", "document.pdf", "seal x.PNG" }, files.Select(f => f.FileName));
        Assert.Equal(new[] { "application/pdf", "application/pdf", "application/pdf", "application/pdf", "image/png" }, files.Select(f => f.ContentType));
        Assert.Equal("%PDF annex"u8.ToArray(), files[2].Bytes);
        Assert.Equal("%PDF stream"u8.ToArray(), files[3].Bytes);
        Assert.Equal(File.ReadAllBytes(path), files[0].Bytes);
    }

    [Fact]
    public async Task Multipart_without_parameters_has_no_data_part()
    {
        using var h = new Harness();
        await h.Client.VerifyAsync(FileUpload.FromBytes("%PDF"u8.ToArray(), "signed.p7m"));
        var (data, files) = FakeApi.ParseMultipart(h.Last.Header("content-type")!, h.Last.Body);
        Assert.Null(data);
        Assert.Single(files);
        Assert.Equal("application/pkcs7-mime", files[0].ContentType);
    }

    [Fact]
    public async Task Seekable_stream_is_rewound_for_a_retry_and_left_open()
    {
        using var h = new Harness();
        h.Api.Force("POST /v1/verify", 503, FakeApi.Error(503, "sending_paused", "Paused."), new() { ["Retry-After"] = "1" });
        var stream = new MemoryStream("xx%PDF from position 2"u8.ToArray()) { Position = 2 };
        await h.Client.VerifyAsync(FileUpload.FromStream(stream, "a.pdf"));
        Assert.Equal(2, h.Requests.Count);
        foreach (var r in h.Requests)
        {
            var (_, files) = FakeApi.ParseMultipart(r.Header("content-type")!, r.Body);
            Assert.Equal("%PDF from position 2"u8.ToArray(), files[0].Bytes);
        }

        Assert.True(stream.CanRead); // not disposed: the caller owns it
    }

    [Fact]
    public async Task Owned_stream_is_disposed_after_the_request()
    {
        using var h = new Harness();
        var stream = new MemoryStream("%PDF"u8.ToArray());
        await h.Client.VerifyAsync(FileUpload.FromStream(stream, "a.pdf", ownsStream: true));
        Assert.False(stream.CanRead);
        var ns = new NonSeekable("%PDF"u8.ToArray());
        await h.Client.VerifyAsync(FileUpload.FromStream(ns, "b.pdf", ownsStream: true));
        Assert.True(ns.Disposed);
    }

    [Fact]
    public async Task Named_file_stream()
    {
        using var h = new Harness();
        var path = TempPdf();
        await using (var f = File.OpenRead(path))
        {
            await h.Client.Envelopes.CreateAsync(new EnvelopesCreateParams { Title = "From an open file" }, [FileUpload.FromStream(f)]);
        }

        var (_, files) = FakeApi.ParseMultipart(h.Last.Header("content-type")!, h.Last.Body);
        Assert.Equal("supplier-agreement.pdf", files[0].FileName);
    }

    [Fact]
    public async Task More_than_ten_files_refused()
    {
        using var h = new Harness();
        var e = await Assert.ThrowsAsync<ZuvoSignConfigurationException>(() => h.Client.Envelopes.CreateAsync(new EnvelopesCreateParams { Title = "x" }, Enumerable.Range(0, 11).Select(_ => FileUpload.FromBytes("%PDF"u8.ToArray())).ToList()));
        Assert.Equal("too_many_files", e.Code);
        Assert.Equal("file", e.Param);
        Assert.Empty(h.Requests);
        await h.Client.Envelopes.CreateAsync(new EnvelopesCreateParams { Title = "x" }, Enumerable.Range(0, 10).Select(_ => FileUpload.FromBytes("%PDF"u8.ToArray())).ToList());
        Assert.Single(h.Requests);
    }

    [Fact]
    public async Task File_over_50_mb_refused_before_sending()
    {
        using var h = new Harness();
        var big = new byte[FileUpload.MaxFileBytes + 1];
        var e = await Assert.ThrowsAsync<ZuvoSignConfigurationException>(() => h.Client.VerifyAsync(FileUpload.FromBytes(big)));
        Assert.Equal("file_too_large", e.Code);
        Assert.Contains("50.0 MB", e.Message, StringComparison.Ordinal);
        // A stream that cannot seek is checked while it is read.
        await Assert.ThrowsAsync<ZuvoSignConfigurationException>(() => h.Client.VerifyAsync(FileUpload.FromStream(new NonSeekable(big))));
        // A seekable stream by its length.
        await Assert.ThrowsAsync<ZuvoSignConfigurationException>(() => h.Client.VerifyAsync(FileUpload.FromStream(new MemoryStream(big))));
        // A file by its size on disk.
        var path = Path.Combine(Directory.CreateTempSubdirectory("zs-dotnet-").FullName, "big.pdf");
        await using (var f = File.Create(path))
        {
            f.SetLength(FileUpload.MaxFileBytes + 1);
        }

        await Assert.ThrowsAsync<ZuvoSignConfigurationException>(() => h.Client.VerifyAsync(FileUpload.FromPath(path)));
        Assert.Empty(h.Requests);
        // Exactly 50 MB is allowed.
        await h.Client.VerifyAsync(FileUpload.FromBytes(new byte[FileUpload.MaxFileBytes]));
        Assert.Single(h.Requests);
    }

    [Fact]
    public async Task Missing_path_refused()
    {
        using var h = new Harness();
        var e = await Assert.ThrowsAsync<ZuvoSignConfigurationException>(() => h.Client.VerifyAsync(FileUpload.FromPath(Path.Combine("no", "such", "file.pdf"))));
        Assert.Equal("invalid_file", e.Code);
        Assert.Empty(h.Requests);
    }

    [Fact]
    public async Task Verify_sends_one_file()
    {
        using var h = new Harness();
        var out1 = await h.Client.VerifyAsync(FileUpload.FromPath(TempPdf()));
        Assert.Equal("verification", out1.Object);
        Assert.Equal("not_signed", out1.Overall);
        var (_, files) = FakeApi.ParseMultipart(h.Last.Header("content-type")!, h.Last.Body);
        Assert.Single(files);
        Assert.Equal("file", files[0].Name);
    }

    [Fact]
    public async Task Verify_as_base64_json()
    {
        using var h = new Harness();
        await h.Client.VerifyAsync(new VerifyParams { FileName = "a.pdf", ContentBase64 = "JVBERi0=" });
        Assert.Equal("application/json", h.Last.Header("content-type"));
        Assert.Equal("""{"file_name":"a.pdf","content_base64":"JVBERi0="}""", Encoding.UTF8.GetString(h.Last.Body));
    }

    [Fact]
    public async Task Json_documents_without_files()
    {
        using var h = new Harness();
        await h.Client.Envelopes.CreateAsync(new EnvelopesCreateParams { Title = "Base64 route", Documents = [new EnvelopesCreateParamsDocument { FileName = "a.pdf", ContentBase64 = "JVBERi0=" }] });
        Assert.Equal("application/json", h.Last.Header("content-type"));
        Assert.Equal("a.pdf", JsonNode.Parse(h.Last.Body)!["documents"]![0]!["file_name"]!.GetValue<string>());
    }

    [Fact]
    public async Task Add_document_as_a_file_and_as_json()
    {
        using var h = new Harness();
        var e = await h.Client.Envelopes.CreateAsync(new EnvelopesCreateParams { Title = "Docs" });
        h.Api.Force("POST /v1/envelopes/", 201, JsonNode.Parse("""{"id":"env_1","object":"envelope"}"""), times: 2);
        await h.Client.Envelopes.AddDocumentAsync(e.Id, FileUpload.FromBytes("%PDF"u8.ToArray(), "price-list.pdf"));
        Assert.Equal($"/v1/envelopes/{e.Id}/documents", h.Last.Path);
        Assert.Equal("price-list.pdf", FakeApi.ParseMultipart(h.Last.Header("content-type")!, h.Last.Body).Files[0].FileName);
        await h.Client.Envelopes.AddDocumentAsync(e.Id, new EnvelopesAddDocumentParams { FileName = "a.pdf", ContentBase64 = "JVBERi0=" });
        Assert.Equal("application/json", h.Last.Header("content-type"));
    }

    [Fact]
    public async Task Only_set_properties_are_sent_and_unknown_ones_go_as_they_are()
    {
        using var h = new Harness();
        var p = new EnvelopesCreateParams { Title = "From params", Message = "Hello" };
        p.ExtensionData = new() { ["brand_new_field"] = JsonElement.Parse("[1,2]") };
        await h.Client.Envelopes.CreateAsync(p);
        Assert.Equal("""{"title":"From params","message":"Hello","brand_new_field":[1,2]}""", Encoding.UTF8.GetString(h.Last.Body));
    }

    [Fact]
    public async Task Explicit_null_with_WithNull()
    {
        using var h = new Harness();
        var e = await h.Client.Envelopes.CreateAsync(new EnvelopesCreateParams { Title = "Schedule" });
        await h.Client.Envelopes.ScheduleAsync(e.Id, new EnvelopesScheduleParams().WithNull("send_at"));
        Assert.Equal("""{"send_at":null}""", Encoding.UTF8.GetString(h.Last.Body));
        await h.Client.Envelopes.ScheduleAsync(e.Id, new EnvelopesScheduleParams { SendAt = "2027-01-04T09:00:00Z", SendZone = "Europe/Berlin" });
        Assert.Equal("""{"send_at":"2027-01-04T09:00:00Z","send_zone":"Europe/Berlin"}""", Encoding.UTF8.GetString(h.Last.Body));
    }

    [Fact]
    public async Task Optional_body_without_parameters_sends_an_empty_object()
    {
        using var h = new Harness();
        var e = await h.Client.Envelopes.CreateAsync(new EnvelopesCreateParams { Title = "Void" });
        h.Api.Force("POST /v1/envelopes/", 200, JsonNode.Parse("""{"id":"env_1","object":"envelope","status":"voided"}"""));
        await h.Client.Envelopes.VoidAsync(e.Id);
        Assert.Equal("{}", Encoding.UTF8.GetString(h.Last.Body));
        Assert.Equal("application/json", h.Last.Header("content-type"));
    }

    [Fact]
    public void File_upload_types_and_names()
    {
        Assert.Equal("application/vnd.openxmlformats-officedocument.wordprocessingml.document", FileUpload.FromBytes(new byte[1], "a.DOCX").ContentType);
        Assert.Equal("application/octet-stream", FileUpload.FromBytes(new byte[1], "a.bin").ContentType);
        Assert.Equal("text/plain", FileUpload.FromBytes(new byte[1], "a.bin", "text/plain").ContentType);
        Assert.Equal("document.pdf", FileUpload.FromBytes(new byte[1], "").FileName);
        Assert.Throws<ZuvoSignConfigurationException>(() => FileUpload.FromPath(""));
        Assert.Throws<ZuvoSignConfigurationException>(() => FileUpload.FromStream(null!));
    }
}

public class PagingAndDownloadTests
{
    [Fact]
    public async Task List_all_follows_cursors()
    {
        using var h = new Harness();
        var made = new List<string>();
        for (var i = 0; i < 7; i++)
        {
            made.Add((await h.Client.Envelopes.CreateAsync(new EnvelopesCreateParams { Title = $"Order {i}" })).Id);
        }

        h.Requests.Clear();
        var seen = new List<string>();
        await foreach (var e in h.Client.Envelopes.ListAllAsync(new EnvelopesListParams { Limit = 3 }))
        {
            seen.Add(e.Id);
        }

        made.Reverse();
        Assert.Equal(made, seen);
        Assert.Equal(new[] { true, false, false }, h.Requests.Select(r => !r.Query.ContainsKey("cursor")));
        Assert.All(h.Requests, r => Assert.Equal("3", r.Query["limit"]));
    }

    [Fact]
    public async Task List_all_does_not_change_the_callers_parameters()
    {
        using var h = new Harness();
        for (var i = 0; i < 3; i++)
        {
            await h.Client.Envelopes.CreateAsync(new EnvelopesCreateParams { Title = $"P{i}" });
        }

        var p = new EnvelopesListParams { Limit = 1 };
        var n = 0;
        await foreach (var _ in h.Client.Envelopes.ListAllAsync(p))
        {
            n++;
        }

        Assert.Equal(3, n);
        Assert.Null(p.Cursor);
    }

    [Fact]
    public async Task List_all_with_status_filter()
    {
        using var h = new Harness();
        await h.Client.Envelopes.CreateAsync(new EnvelopesCreateParams { Title = "Draft one" });
        await h.Client.Envelopes.CreateAsync(new EnvelopesCreateParams { Title = "Sent one", Send = true });
        var titles = new List<string>();
        await foreach (var e in h.Client.Envelopes.ListAllAsync(new EnvelopesListParams { Status = "sent" }))
        {
            titles.Add(e.Title);
        }

        Assert.Equal(new[] { "Sent one" }, titles);
    }

    [Fact]
    public async Task Paging_stops_when_the_next_value_repeats_or_is_missing()
    {
        using var h = new Harness();
        // has_more true but the same cursor again: stop instead of looping for ever.
        h.Api.Force("GET /v1/envelopes", 200, JsonNode.Parse("""{"object":"list","data":[{"id":"env_a"}],"has_more":true,"next_cursor":"env_a"}"""), times: 5);
        var ids = new List<string>();
        await foreach (var e in h.Client.Envelopes.ListAllAsync(new EnvelopesListParams { Cursor = "env_a" }))
        {
            ids.Add(e.Id);
        }

        Assert.Equal(new[] { "env_a" }, ids);
        Assert.Single(h.Requests);

        h.Api.ForcedAnswers.Clear();
        h.Requests.Clear();
        h.Api.Force("GET /v1/envelopes", 200, JsonNode.Parse("""{"object":"list","data":[{"id":"env_b"}],"has_more":true,"next_cursor":null}"""), times: 5);
        ids.Clear();
        await foreach (var e in h.Client.Envelopes.ListAllAsync())
        {
            ids.Add(e.Id);
        }

        Assert.Equal(new[] { "env_b" }, ids);
        Assert.Single(h.Requests);
    }

    [Fact]
    public async Task Events_after_and_next_after()
    {
        using var h = new Harness();
        var seqs = new List<long>();
        await foreach (var e in h.Client.Events.ListAllAsync(new EventsListParams { After = 1, Limit = 2 }))
        {
            seqs.Add(e.Sequence);
        }

        Assert.Equal(new long[] { 2, 3, 4, 5 }, seqs);
        Assert.Equal(new[] { "1", "3" }, h.Requests.Select(r => r.Query["after"]));
        var page = await h.Client.Events.ListAsync(new EventsListParams { After = 5 });
        Assert.Empty(page.Data);
        Assert.Equal(5, page.NextAfter);
    }

    [Fact]
    public async Task Paging_list_all_can_be_cancelled()
    {
        using var h = new Harness();
        for (var i = 0; i < 4; i++)
        {
            await h.Client.Envelopes.CreateAsync(new EnvelopesCreateParams { Title = $"C{i}" });
        }

        h.Requests.Clear();
        using var cts = new CancellationTokenSource();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
        {
            await foreach (var _ in h.Client.Envelopes.ListAllAsync(new EnvelopesListParams { Limit = 1 }).WithCancellation(cts.Token))
            {
                await cts.CancelAsync();
            }
        });
        Assert.Single(h.Requests);
    }

    [Fact]
    public async Task Download_stream_name_type_and_save()
    {
        using var h = new Harness();
        var e = await h.Client.Envelopes.CreateAsync(new EnvelopesCreateParams { Title = "Download check" });
        await using (var data = await h.Client.Envelopes.DownloadAsync(e.Id, new EnvelopesDownloadParams { File = "original" }))
        {
            Assert.Equal("original.pdf", data.FileName);
            Assert.Equal("application/pdf", data.ContentType);
            Assert.Equal(FakeApi.Pdf.Length, data.Length);
            Assert.Equal(FakeApi.Pdf, await data.ReadAllBytesAsync());
            await Assert.ThrowsAsync<ZuvoSignConfigurationException>(() => data.ReadAllBytesAsync());
        }

        Assert.Equal("*/*", h.Last.Header("accept"));
        Assert.Equal(new Dictionary<string, string> { ["file"] = "original" }, h.Last.Query);

        var dir = Directory.CreateTempSubdirectory("zs-dotnet-").FullName;
        var target = Path.Combine(dir, "out.pdf");
        await using (var d1 = await h.Client.Envelopes.DownloadAsync(e.Id, new EnvelopesDownloadParams { File = "original" }))
        {
            Assert.Equal(target, await d1.SaveToAsync(target));
        }

        Assert.Equal(FakeApi.Pdf, await File.ReadAllBytesAsync(target));
        await using (var d2 = await h.Client.Envelopes.DownloadAsync(e.Id))
        {
            var ex = await Assert.ThrowsAsync<ZuvoSignConfigurationException>(() => d2.SaveToAsync(target));
            Assert.Equal("file_exists", ex.Code);
            await d2.SaveToAsync(target, overwrite: true);
        }

        await using (var d3 = await h.Client.Envelopes.DownloadAsync(e.Id, new EnvelopesDownloadParams { File = "original" }))
        {
            Assert.Equal(Path.Combine(dir, "original.pdf"), await d3.SaveToAsync(dir));
        }
    }

    [Fact]
    public async Task Download_zip_and_unsafe_names()
    {
        using var h = new Harness();
        var e = await h.Client.Envelopes.CreateAsync(new EnvelopesCreateParams { Title = "Zip" });
        await using (var z = await h.Client.Envelopes.DownloadAsync(e.Id, new EnvelopesDownloadParams { File = "zip" }))
        {
            Assert.Equal("application/zip", z.ContentType);
            Assert.Equal("envelope.zip", z.FileName);
        }

        await using (var evil = await h.Client.Envelopes.DownloadAsync(e.Id, new EnvelopesDownloadParams { File = "evil" }))
        {
            Assert.Equal("passwd", evil.FileName);
        }

        Assert.Null(DownloadedFile.FileNameOf(null));
        Assert.Null(DownloadedFile.FileNameOf("attachment"));
        Assert.Equal("a b.pdf", DownloadedFile.FileNameOf("attachment; FileName=\"a b.pdf\""));
        Assert.Equal("x.pdf", DownloadedFile.FileNameOf("attachment; filename=..\\temp\\x.pdf"));
        Assert.Null(DownloadedFile.FileNameOf("attachment; filename=\"..\""));
    }

    [Fact]
    public async Task Download_without_disposition_is_named_download_and_errors_are_retried()
    {
        using var h = new Harness();
        h.Api.Force("GET /v1/envelopes/env_1/download", 503, FakeApi.Error(503, "sending_paused", "Paused."), new() { ["Retry-After"] = "1" });
        h.Api.Force("GET /v1/envelopes/env_1/download", 200, new byte[] { 1, 2, 3 }, new() { ["Content-Type"] = "application/octet-stream" });
        await using var d = await h.Client.Envelopes.DownloadAsync("env_1");
        Assert.Equal("download", d.FileName);
        Assert.Equal(new byte[] { 1, 2, 3 }, await d.ReadAllBytesAsync());
        Assert.Single(h.Sleeps);
    }

    [Fact]
    public async Task Set_fields_and_send()
    {
        using var h = new Harness();
        var e = await h.Client.Envelopes.CreateAsync(new EnvelopesCreateParams { Title = "Fields", Recipients = [new() { Name = "Omar Haddad", Email = "omar.haddad@example.com" }] });
        var rid = e.Recipients[0].Id;
        var e2 = await h.Client.Envelopes.SetFieldsAsync(e.Id, [new EnvelopesSetFieldsParamsField { RecipientId = rid, Type = "signature", Page = 1, X = 72, Y = 72 }]);
        Assert.Equal("PUT", h.Last.Method);
        Assert.Equal("""{"fields":[{"recipient_id":"__RID__","type":"signature","page":1,"x":72,"y":72}]}""".Replace("__RID__", rid, StringComparison.Ordinal), Encoding.UTF8.GetString(h.Last.Body));
        Assert.Equal(rid, e2.Fields[0].RecipientId);
        Assert.Equal("sent", (await h.Client.Envelopes.SendAsync(e.Id)).Status);
        Assert.Empty(h.Last.Body);
    }

    [Fact]
    public async Task Path_ids_are_escaped()
    {
        using var h = new Harness();
        await Assert.ThrowsAsync<ZuvoSignInvalidRequestException>(() => h.Client.Envelopes.GetAsync("../usage"));
        Assert.Equal("/v1/envelopes/..%2Fusage", h.Last.Path);
    }

    [Fact]
    public async Task Empty_id_refused()
    {
        using var h = new Harness();
        var e = await Assert.ThrowsAsync<ZuvoSignConfigurationException>(() => h.Client.Envelopes.GetAsync(""));
        Assert.Equal("parameter_missing", e.Code);
        Assert.Equal("id", e.Param);
        await Assert.ThrowsAsync<ZuvoSignConfigurationException>(() => h.Client.Recipients.RemoveAsync("env_1", null!));
        Assert.Empty(h.Requests);
    }

    [Fact]
    public async Task Index_paths_and_query_values()
    {
        using var h = new Harness();
        h.Api.Force("DELETE /v1/envelopes/env_1/documents/2", 200, JsonNode.Parse("""{"id":"env_1","object":"envelope"}"""));
        await h.Client.Envelopes.RemoveDocumentAsync("env_1", 2);
        Assert.Equal("/v1/envelopes/env_1/documents/2", h.Last.Path);
        h.Api.Force("GET /v1/team/activity", 200, JsonNode.Parse("""{"object":"list","data":[],"has_more":false,"next_before":null}"""));
        await h.Client.Team.ActivityAsync(new TeamActivityParams { From = "2026-12-01", To = "2026-12-31", Kind = "a&b c", Limit = 5 });
        Assert.Equal(new Dictionary<string, string> { ["kind"] = "a&b c", ["from"] = "2026-12-01", ["to"] = "2026-12-31", ["limit"] = "5" }, h.Last.Query);
    }

    [Fact]
    public async Task Generic_request()
    {
        using var h = new Harness();
        var made = await h.Client.RequestAsync("POST", "/v1/webhook-endpoints", body: new JsonObject { ["url"] = "https://hooks.example.com/zuvosign", ["events"] = new JsonArray("envelope.completed") });
        Assert.StartsWith("whsec_", made.GetProperty("secret").GetString(), StringComparison.Ordinal);
        Assert.StartsWith("zs-sdk-", h.Last.Header("idempotency-key"), StringComparison.Ordinal);
        var page = await h.Client.RequestAsync("get", "/v1/envelopes", new Dictionary<string, string?> { ["limit"] = "5", ["status"] = null });
        Assert.Equal("list", page.GetProperty("object").GetString());
        Assert.Equal(new Dictionary<string, string> { ["limit"] = "5" }, h.Last.Query);
        var typed = await h.Client.RequestAsync("GET", "/v1/usage", ZuvoSignJsonContext.Default.Usage);
        Assert.Equal(41, typed.Calls);
        Assert.Equal("invalid_path", (await Assert.ThrowsAsync<ZuvoSignConfigurationException>(() => h.Client.RequestAsync("GET", "v1/usage"))).Code);
        Assert.Equal("invalid_option", (await Assert.ThrowsAsync<ZuvoSignConfigurationException>(() => h.Client.RequestAsync("GE T", "/v1/usage"))).Code);
        var e = await h.Client.Envelopes.CreateAsync(new EnvelopesCreateParams { Title = "Raw file" });
        await using var file = await h.Client.RequestFileAsync("GET", $"/v1/envelopes/{e.Id}/download", new Dictionary<string, string?> { ["file"] = "zip" });
        Assert.Equal("envelope.zip", file.FileName);
        var withFile = await h.Client.RequestAsync("POST", "/v1/verify", files: [FileUpload.FromBytes("%PDF"u8.ToArray())]);
        Assert.Equal("verification", withFile.GetProperty("object").GetString());
    }

    [Fact]
    public async Task Empty_success_body_reads_as_an_empty_object()
    {
        using var h = new Harness();
        h.Api.Transport = (_, _, _) => Task.FromResult<HttpResponseMessage?>(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent([]) });
        var r = await h.Client.RequestAsync("DELETE", "/v1/test/data");
        Assert.Equal(JsonValueKind.Object, r.ValueKind);
        Assert.Empty(r.EnumerateObject());
    }

    [Fact]
    public async Task Unknown_answer_fields_are_kept()
    {
        using var h = new Harness();
        h.Api.Force("GET /v1/usage", 200, JsonNode.Parse("""{"object":"usage","mode":"test","month":"2026-12","documents":3,"calls":41,"limits":{"documents_per_month":100,"requests_per_minute":60,"concurrent":4,"file_mb":50,"webhook_endpoints":3,"log_days":30,"embedded":false},"plan_ends_at":null,"brand_new":{"a":1}}"""));
        var u = await h.Client.Usage.GetAsync();
        Assert.Equal(1, u.ExtensionData!["brand_new"].GetProperty("a").GetInt32());
        Assert.Equal(100, u.Limits.DocumentsPerMonth);
    }

    [Fact]
    public async Task Client_shared_between_tasks()
    {
        using var h = new Harness();
        var tasks = Enumerable.Range(0, 20).Select(i => h.Client.Envelopes.CreateAsync(new EnvelopesCreateParams { Title = $"Parallel {i}" })).ToList();
        var made = await Task.WhenAll(tasks);
        Assert.Equal(20, made.Select(m => m.Id).Distinct().Count());
        Assert.Equal(20, h.Requests.Select(r => r.Header("idempotency-key")).Distinct().Count());
    }

    [Fact]
    public async Task Dispose_leaves_a_given_HttpClient_alone()
    {
        var api = new FakeApi();
        using var http = new HttpClient(api) { BaseAddress = new Uri("https://unchanged.example.com/"), Timeout = TimeSpan.FromSeconds(42) };
        var c = new ZuvoSignClient(new ZuvoSignClientOptions { ApiKey = TestKeys.Fake(), EnvironmentReader = _ => null }, http);
        c.Dispose();
        Assert.Equal(new Uri("https://unchanged.example.com/"), http.BaseAddress);
        Assert.Equal(TimeSpan.FromSeconds(42), http.Timeout);
        Assert.Equal(TimeSpan.FromSeconds(42), http.Timeout); // still usable: the property reads without ObjectDisposedException
        using var again = new ZuvoSignClient(new ZuvoSignClientOptions { ApiKey = TestKeys.Fake(), BaseUrl = "https://api.zuvosign.test", EnvironmentReader = _ => null }, http);
        Assert.NotNull(await again.Usage.GetAsync());
    }
}

/// <summary>A stream that cannot seek, like a network stream.</summary>
internal sealed class NonSeekable : Stream
{
    private readonly MemoryStream _inner;

    public NonSeekable(byte[] data) => _inner = new MemoryStream(data);

    public bool Disposed { get; private set; }

    public override bool CanRead => !Disposed;

    public override bool CanSeek => false;

    public override bool CanWrite => false;

    public override long Length => throw new NotSupportedException();

    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

    public override void Flush()
    {
    }

    public override int Read(byte[] buffer, int offset, int count) => _inner.Read(buffer, offset, count);

    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

    public override void SetLength(long value) => throw new NotSupportedException();

    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    protected override void Dispose(bool disposing)
    {
        Disposed = true;
        base.Dispose(disposing);
    }
}
