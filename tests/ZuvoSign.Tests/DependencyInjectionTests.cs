using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Threading.Tasks;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Xunit;

namespace ZuvoSign.Tests;

public class DependencyInjectionTests
{
    [Fact]
    public void From_code()
    {
        var key = TestKeys.Fake("live");
        var services = new ServiceCollection();
        services.AddZuvoSign(o =>
        {
            o.ApiKey = key;
            o.BaseUrl = "https://api.zuvosign.test";
            o.MaxRetries = 1;
        });
        using var provider = services.BuildServiceProvider();
        var client = provider.GetRequiredService<ZuvoSignClient>();
        Assert.Equal("live", client.ApiKeyMode);
        Assert.Equal("https://api.zuvosign.test", client.BaseUrl);
        Assert.Equal(1, client.MaxRetries);
        // A typed client: a new one each time, over handlers the factory pools.
        Assert.NotSame(client, provider.GetRequiredService<ZuvoSignClient>());
    }

    [Fact]
    public void From_the_ZuvoSign_configuration_section()
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ZuvoSign:ApiKey"] = TestKeys.Fake(),
            ["ZuvoSign:BaseUrl"] = "http://localhost:4000",
            ["ZuvoSign:MaxRetries"] = "0",
            ["ZuvoSign:Timeout"] = "12.5",
            ["ZuvoSign:ApiVersion"] = "2026-12-17",
        }).Build();
        var services = new ServiceCollection();
        services.AddZuvoSign(config);
        using var provider = services.BuildServiceProvider();
        var client = provider.GetRequiredService<ZuvoSignClient>();
        Assert.Equal("test", client.ApiKeyMode);
        Assert.Equal("http://localhost:4000", client.BaseUrl);
        Assert.Equal(0, client.MaxRetries);
        Assert.Equal(TimeSpan.FromSeconds(12.5), client.Timeout);
        Assert.Equal("2026-12-17", client.ApiVersion);
    }

    [Fact]
    public void Timeout_as_a_time_and_bad_values()
    {
        var good = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Sign:ApiKey"] = TestKeys.Fake(), ["Sign:Timeout"] = "00:01:30" }).Build();
        var s1 = new ServiceCollection();
        s1.AddZuvoSign(good, "Sign");
        using (var p1 = s1.BuildServiceProvider())
        {
            Assert.Equal(TimeSpan.FromSeconds(90), p1.GetRequiredService<ZuvoSignClient>().Timeout);
        }

        var bad = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["ZuvoSign:ApiKey"] = TestKeys.Fake(), ["ZuvoSign:MaxRetries"] = "many" }).Build();
        var s2 = new ServiceCollection();
        s2.AddZuvoSign(bad);
        using var p2 = s2.BuildServiceProvider();
        Assert.Throws<ZuvoSignConfigurationException>(() => p2.GetRequiredService<ZuvoSignClient>());
    }

    [Fact]
    public async Task The_primary_handler_does_not_follow_redirects_and_the_HttpClient_has_no_timeout_of_its_own()
    {
        var services = new ServiceCollection();
        HttpMessageHandler? primary = null;
        services.AddZuvoSign(o => o.ApiKey = TestKeys.Fake())
            .ConfigureAdditionalHttpMessageHandlers((handlers, _) => { })
            .ConfigureHttpClient(http => Assert.Equal(System.Threading.Timeout.InfiniteTimeSpan, http.Timeout));
        services.Configure<Microsoft.Extensions.Http.HttpClientFactoryOptions>(nameof(ZuvoSignClient), o => o.HttpMessageHandlerBuilderActions.Add(b => primary = b.PrimaryHandler));
        using var provider = services.BuildServiceProvider();
        _ = provider.GetRequiredService<ZuvoSignClient>();
        var sockets = Assert.IsType<SocketsHttpHandler>(primary);
        Assert.False(sockets.AllowAutoRedirect);
        await Task.CompletedTask;
    }

    [Fact]
    public void Missing_key_fails_when_the_client_is_made()
    {
        var services = new ServiceCollection();
        services.AddZuvoSign();
        services.Configure<ZuvoSignClientOptions>(o => { });
        using var provider = services.BuildServiceProvider();
        var env = Environment.GetEnvironmentVariable("ZUVOSIGN_API_KEY") ?? Environment.GetEnvironmentVariable("ZUVOSIGN_KEY");
        if (string.IsNullOrEmpty(env))
        {
            Assert.Equal("missing_api_key", Assert.Throws<ZuvoSignConfigurationException>(() => provider.GetRequiredService<ZuvoSignClient>()).Code);
        }

        Assert.NotNull(provider.GetRequiredService<IOptions<ZuvoSignClientOptions>>().Value);
    }
}
