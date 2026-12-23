using System;
using System.Globalization;
using System.Net.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Options;
using ZuvoSign;

namespace Microsoft.Extensions.DependencyInjection;

/// <summary>Registers <see cref="ZuvoSignClient"/> as a typed client through IHttpClientFactory.</summary>
public static class ZuvoSignServiceCollectionExtensions
{
    /// <summary>The configuration section read by default: "ZuvoSign" (ApiKey, BaseUrl, MaxRetries, Timeout, ApiVersion).</summary>
    public const string DefaultSectionName = "ZuvoSign";

    /// <summary>
    /// Registers <see cref="ZuvoSignClient"/>, set up in code. Settings you leave null come from the environment
    /// (ZUVOSIGN_API_KEY, ZUVOSIGN_BASE_URL), as with <c>new ZuvoSignClient()</c>.
    /// <code>builder.Services.AddZuvoSign(o => o.ApiKey = builder.Configuration["ZuvoSign:ApiKey"]);</code>
    /// </summary>
    /// <param name="services">The service collection.</param>
    /// <param name="configure">Sets the options.</param>
    /// <returns>The HttpClient builder, to add your own handlers. Do not add another retry handler: the client retries already.</returns>
    public static IHttpClientBuilder AddZuvoSign(this IServiceCollection services, Action<ZuvoSignClientOptions>? configure = null)
    {
        NotNull(services, nameof(services));

        var options = services.AddOptions<ZuvoSignClientOptions>();
        if (configure is not null)
        {
            options.Configure(configure);
        }

        return Register(services);
    }

    /// <summary>
    /// Registers <see cref="ZuvoSignClient"/> with its options read from a configuration section (by default
    /// "ZuvoSign"): ApiKey, BaseUrl, MaxRetries, Timeout (seconds, or a time like 00:01:00) and ApiVersion.
    /// <code>builder.Services.AddZuvoSign(builder.Configuration);</code>
    /// Keep the key out of appsettings.json: put it in user secrets or an environment variable (ZuvoSign__ApiKey).
    /// </summary>
    /// <param name="services">The service collection.</param>
    /// <param name="configuration">The app's configuration (the section is looked up in it).</param>
    /// <param name="sectionName">The section's name.</param>
    /// <returns>The HttpClient builder.</returns>
    public static IHttpClientBuilder AddZuvoSign(this IServiceCollection services, IConfiguration configuration, string sectionName = DefaultSectionName)
    {
        NotNull(services, nameof(services));

        NotNull(configuration, nameof(configuration));

        var section = configuration.GetSection(sectionName);
        services.AddOptions<ZuvoSignClientOptions>().Configure(o => Bind(section, o));
        return Register(services);
    }

    private static IHttpClientBuilder Register(IServiceCollection services)
    {
        return services
            .AddHttpClient(nameof(ZuvoSignClient))
            // The client keeps its own timeout per try; the HttpClient's must not cut it short.
            .ConfigureHttpClient(http => http.Timeout = System.Threading.Timeout.InfiniteTimeSpan)
            // Never follow a redirect: the key would go with it.
            .ConfigurePrimaryHttpMessageHandler(CreateHandler)
            .AddTypedClient((http, provider) => new ZuvoSignClient(provider.GetRequiredService<IOptions<ZuvoSignClientOptions>>().Value, http));
    }

    private static void NotNull(object? value, string name)
    {
#if NETSTANDARD2_0
        if (value is null)
        {
            throw new ArgumentNullException(name);
        }
#else
        ArgumentNullException.ThrowIfNull(value, name);
#endif
    }

#if NETSTANDARD2_0
    private static HttpClientHandler CreateHandler() => new() { AllowAutoRedirect = false };
#else
    private static SocketsHttpHandler CreateHandler() => new() { AllowAutoRedirect = false, AutomaticDecompression = System.Net.DecompressionMethods.All };
#endif

    private static void Bind(IConfigurationSection section, ZuvoSignClientOptions o)
    {
        if (!string.IsNullOrEmpty(section["ApiKey"]))
        {
            o.ApiKey = section["ApiKey"];
        }

        if (!string.IsNullOrEmpty(section["BaseUrl"]))
        {
            o.BaseUrl = section["BaseUrl"];
        }

        if (!string.IsNullOrEmpty(section["ApiVersion"]))
        {
            o.ApiVersion = section["ApiVersion"];
        }

        var retries = section["MaxRetries"];
        if (!string.IsNullOrEmpty(retries))
        {
            o.MaxRetries = int.TryParse(retries, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n)
                ? n
                : throw new ZuvoSignConfigurationException($"{section.Path}:MaxRetries is a whole number, not \"{retries}\".");
        }

        var timeout = section["Timeout"];
        if (!string.IsNullOrEmpty(timeout))
        {
            if (double.TryParse(timeout, NumberStyles.Float, CultureInfo.InvariantCulture, out var seconds))
            {
                o.Timeout = TimeSpan.FromSeconds(seconds);
            }
            else if (TimeSpan.TryParse(timeout, CultureInfo.InvariantCulture, out var span))
            {
                o.Timeout = span;
            }
            else
            {
                throw new ZuvoSignConfigurationException($"{section.Path}:Timeout is seconds (60) or a time (00:01:00), not \"{timeout}\".");
            }
        }
    }
}
