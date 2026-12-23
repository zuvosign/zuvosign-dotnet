# ZuvoSign.Extensions.DependencyInjection

Registers the [ZuvoSign](https://zuvosign.com/developers) .NET client (`ZuvoSignClient`, package `ZuvoSign`) as a
typed client of `IHttpClientFactory`.

```bash
dotnet add package ZuvoSign.Extensions.DependencyInjection
```

```csharp
builder.Services.AddZuvoSign(builder.Configuration);          // the "ZuvoSign" section
// or
builder.Services.AddZuvoSign(o => o.ApiKey = builder.Configuration["ZuvoSign:ApiKey"]);
```

```json
{
  "ZuvoSign": {
    "BaseUrl": "https://api.zuvosign.com",
    "MaxRetries": 3,
    "Timeout": 60
  }
}
```

Keep `ApiKey` in user secrets or an environment variable (`ZuvoSign__ApiKey`), not in `appsettings.json`. Settings you
leave out come from the environment (`ZUVOSIGN_API_KEY`, `ZUVOSIGN_BASE_URL`) or their defaults.

Then take `ZuvoSignClient` in any constructor or endpoint:

```csharp
app.MapGet("/usage", async (ZuvoSignClient client) => await client.Usage.GetAsync());
```

The primary handler does not follow redirects, and the `HttpClient` has no timeout of its own: the client's
`Timeout` applies to each try. Do not add another retry handler: the client retries already.

The full guide is in the `ZuvoSign` package's README. Support: hello@zuvosign.com. Licence: MIT.
