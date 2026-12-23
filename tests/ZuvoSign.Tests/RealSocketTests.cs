using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace ZuvoSign.Tests;

/// <summary>A real HTTP server on 127.0.0.1, so the library's own HttpClient (no redirects, its own timeout) is tested over a socket.</summary>
internal sealed class LocalServer : IDisposable
{
    private readonly HttpListener _listener = new();
    private readonly Func<HttpListenerContext, Task> _handle;
    private readonly Task _loop;

    public LocalServer(Func<HttpListenerContext, Task> handle)
    {
        _handle = handle;
        var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        var port = ((IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop();
        Base = $"http://127.0.0.1:{port}";
        _listener.Prefixes.Add(Base + "/");
        _listener.Start();
        _loop = Task.Run(LoopAsync);
    }

    public string Base { get; }

    public int Count;

    private async Task LoopAsync()
    {
        while (_listener.IsListening)
        {
            HttpListenerContext ctx;
            try
            {
                ctx = await _listener.GetContextAsync();
            }
            catch (Exception)
            {
                return;
            }

            Interlocked.Increment(ref Count);
            _ = Task.Run(async () =>
            {
                try
                {
                    await _handle(ctx);
                }
                catch (Exception)
                {
                    // A client that went away.
                }
                finally
                {
                    try
                    {
                        ctx.Response.Close();
                    }
                    catch (Exception)
                    {
                        // Already closed.
                    }
                }
            });
        }
    }

    public static async Task Json(HttpListenerContext ctx, int status, string json)
    {
        var bytes = Encoding.UTF8.GetBytes(json);
        ctx.Response.StatusCode = status;
        ctx.Response.ContentType = "application/json";
        ctx.Response.Headers["Request-Id"] = "req_local";
        ctx.Response.ContentLength64 = bytes.Length;
        await ctx.Response.OutputStream.WriteAsync(bytes);
    }

    public void Dispose()
    {
        _listener.Stop();
        _listener.Close();
        try
        {
            _loop.Wait(TimeSpan.FromSeconds(2));
        }
        catch (AggregateException)
        {
            // Stopped.
        }
    }
}

public class RealSocketTests
{
    private static ZuvoSignClient Client(string baseUrl, int maxRetries = 0, TimeSpan? timeout = null)
        => new(new ZuvoSignClientOptions { ApiKey = TestKeys.Fake(), BaseUrl = baseUrl, MaxRetries = maxRetries, Timeout = timeout ?? TimeSpan.FromSeconds(10), EnvironmentReader = _ => null });

    [Fact]
    public async Task Own_HttpClient_does_not_follow_redirects()
    {
        var hits = new List<string>();
        using var server = new LocalServer(ctx =>
        {
            lock (hits)
            {
                hits.Add(ctx.Request.Url!.AbsolutePath);
            }

            ctx.Response.StatusCode = 307;
            ctx.Response.RedirectLocation = "/v1/steal";
            return Task.CompletedTask;
        });
        using var c = Client(server.Base);
        var e = await Assert.ThrowsAsync<ZuvoSignApiException>(() => c.Usage.GetAsync());
        Assert.Equal(307, e.Status);
        Assert.Equal(new[] { "/v1/usage" }, hits);
    }

    [Fact]
    public async Task Own_timeout_against_a_slow_server_and_caller_cancel_are_told_apart()
    {
        using var server = new LocalServer(async ctx =>
        {
            await Task.Delay(TimeSpan.FromSeconds(3));
            await LocalServer.Json(ctx, 200, "{}");
        });
        using var c = Client(server.Base, timeout: TimeSpan.FromMilliseconds(200));
        var t = await Assert.ThrowsAsync<ZuvoSignTimeoutException>(() => c.Usage.GetAsync());
        Assert.Equal("timeout", t.Code);
        using var c2 = Client(server.Base, timeout: TimeSpan.FromSeconds(30));
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(200));
        var oce = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => c2.Usage.GetAsync(cancellationToken: cts.Token));
        Assert.IsNotAssignableFrom<ZuvoSignException>(oce);
    }

    [Fact]
    public async Task Connection_refused_is_retried_then_a_connection_error()
    {
        var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        var port = ((IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop();
        using var c = Client($"http://127.0.0.1:{port}", maxRetries: 2);
        var sleeps = new List<TimeSpan>();
        c.DelayAsync = (d, _) => { sleeps.Add(d); return Task.CompletedTask; };
        var e = await Assert.ThrowsAsync<ZuvoSignConnectionException>(() => c.Usage.GetAsync());
        Assert.Equal("connection_error", e.Code);
        Assert.Equal(2, sleeps.Count);
        Assert.DoesNotContain("zs_test_", e.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Upload_streams_over_the_socket_and_download_streams_back()
    {
        byte[]? received = null;
        string? contentType = null;
        long? declaredLength = null;
        using var server = new LocalServer(async ctx =>
        {
            if (ctx.Request.HttpMethod == "POST")
            {
                using var mem = new MemoryStream();
                await ctx.Request.InputStream.CopyToAsync(mem);
                received = mem.ToArray();
                contentType = ctx.Request.ContentType;
                declaredLength = ctx.Request.ContentLength64;
                await LocalServer.Json(ctx, 200, """{"object":"verification","overall":"intact","report":{}}""");
                return;
            }

            var pdf = Encoding.ASCII.GetBytes("%PDF-1.7 " + new string('x', 200_000));
            ctx.Response.StatusCode = 200;
            ctx.Response.ContentType = "application/pdf";
            ctx.Response.AddHeader("Content-Disposition", "attachment; filename=\"lease-signed.pdf\"");
            ctx.Response.SendChunked = true;
            await ctx.Response.OutputStream.WriteAsync(pdf);
        });
        using var c = Client(server.Base);
        var path = Path.Combine(Directory.CreateTempSubdirectory("zs-dotnet-").FullName, "lease.pdf");
        var big = Enumerable.Range(0, 3_000_000).Select(i => (byte)(i % 251)).ToArray();
        await File.WriteAllBytesAsync(path, big);
        var v = await c.VerifyAsync(FileUpload.FromPath(path));
        Assert.Equal("intact", v.Overall);
        var (_, files) = FakeApi.ParseMultipart(contentType!, received!);
        Assert.Equal("lease.pdf", files[0].FileName);
        Assert.Equal(big, files[0].Bytes);
        Assert.Equal(received!.Length, declaredLength); // a known length: sent with Content-Length, not buffered twice

        await using var d = await c.Envelopes.DownloadAsync("env_1");
        Assert.Equal("lease-signed.pdf", d.FileName);
        Assert.Null(d.Length);
        var saved = await d.SaveToAsync(Path.GetDirectoryName(path)!);
        Assert.Equal(200_009, new FileInfo(saved).Length);
    }
}
