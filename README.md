# ZuvoSign for .NET

The official .NET client for the [ZuvoSign](https://zuvosign.com/developers) e-signature API. Send documents for
signature, follow them, download the signed files and verify signed PDFs, from a web app, a worker or a console tool.

- Async methods with a `CancellationToken` on every call, typed requests and answers
- Retries with backoff that honour `Retry-After`, and an `Idempotency-Key` on every write
- Files from a path, a stream or bytes, streamed as multipart
- Every page of a list with one `await foreach`
- Webhook signature checks with a typed class per event
- `HttpClient` made by the library or given by you; `services.AddZuvoSign()` for IHttpClientFactory
- Trimming and native AOT friendly (System.Text.Json source generation, no reflection)

.NET 10 and .NET 11, and .NET Standard 2.0 (so .NET Framework 4.6.2 and later). No dependencies on .NET 10 and 11.

## Install

```bash
dotnet add package ZuvoSign
```

## Your first request

Make a test key (it starts with `zs_test_`) under Developers on zuvosign.com. Give the key the
Download files permission too if you want to get the signed PDF. Then:

```bash
export ZUVOSIGN_API_KEY=zs_test_...
```

```csharp
using ZuvoSign;

using var client = new ZuvoSignClient(); // reads ZUVOSIGN_API_KEY

var envelope = await client.Envelopes.CreateAsync(
    new EnvelopesCreateParams
    {
        Title = "Supplier agreement",
        Recipients = [new() { Name = "Lena Ortiz", Email = "lena.ortiz+sign@example.com" }],
        Fields = [new() { Recipient = 0, Type = "signature", Page = 1, X = 72, Y = 96, Width = 180, Height = 44 }],
        Send = true,
    },
    [FileUpload.FromPath("supplier-agreement.pdf")]);

Console.WriteLine($"{envelope.Id} {envelope.Status}");
```

You can also pass the key and other settings yourself:

```csharp
using var client = new ZuvoSignClient(new ZuvoSignClientOptions
{
    ApiKey = "zs_test_...",
    MaxRetries = 3,                       // the default
    Timeout = TimeSpan.FromSeconds(60),   // per try, the default
    ApiVersion = "2026-12-17",            // sent as ZuvoSign-Version; leave it null for your account's version
});
```

Keep the key on your server: never put it in a browser or a mobile app. Make one client and keep it: it is safe to
share between threads.

### Test mode

A test key never emails anyone, and test keys are free with any account. People act by themselves when their address
has a tag before the @:

| Address | What happens |
|---|---|
| `lena.ortiz+sign@example.com` | signs |
| `lena.ortiz+decline@example.com` | declines |
| `lena.ortiz+bounce@example.com` | the email bounces |

Read the emails test mode would have sent, move the test clock, and clear your test data:

```csharp
var inbox = await client.TestMode.MailAsync(new TestModeMailParams { Limit = 10 });
foreach (var mail in inbox.Data)
{
    Console.WriteLine($"{mail.To} {mail.Subject}");
}

await client.TestMode.ClockAsync(new TestModeClockParams { Hours = 72 }); // reminders and expiry happen now
await client.TestMode.DeleteDataAsync();
```

## Envelopes step by step

```csharp
var draft = await client.Envelopes.CreateAsync(
    new EnvelopesCreateParams
    {
        Title = "Office lease",
        Recipients =
        [
            new() { Name = "Omar Haddad", Email = "omar.haddad@example.com" },
            new() { Name = "Mia Chen", Email = "mia.chen@example.com", Role = "cc" },
        ],
    },
    [FileUpload.FromPath("office-lease.pdf")]);

var signer = draft.Recipients[0];
var pages = (int)draft.Documents[0].PageCount;
await client.Envelopes.SetFieldsAsync(draft.Id,
[
    new() { RecipientId = signer.Id, Type = "signature", Page = pages, X = 72, Y = 96, Width = 180, Height = 44 },
    new() { RecipientId = signer.Id, Type = "date", Page = pages, X = 72, Y = 72 },
]);
await client.Envelopes.SendAsync(draft.Id);

var now = await client.Envelopes.GetAsync(draft.Id);
Console.WriteLine($"{now.Status}: {string.Join(", ", now.Recipients.Select(r => r.Status))}");
```

Every method has the same shape: the ids in the path, then a parameters object, then `RequestOptions? options` and a
`CancellationToken`. Only the properties you set are sent. A field this version does not name yet goes in
`ExtensionData`, and a field you must send as `null` goes with `WithNull`:

```csharp
await client.Envelopes.ScheduleAsync(draft.Id, new EnvelopesScheduleParams().WithNull("send_at")); // cancel a scheduled send
```

Answers keep fields this version does not know in their `ExtensionData` too. Method names follow the API reference:
`client.Envelopes.CreateAsync`, `client.Recipients.ReplaceAsync`, `client.Templates.BulkSendAsync`,
`client.WebhookEndpoints.RollSecretAsync` and so on.

## Files

A file is a `FileUpload`: from a path, a stream or bytes.

```csharp
await client.Envelopes.CreateAsync(new EnvelopesCreateParams { Title = "Two files" },
[
    FileUpload.FromPath("contract.pdf"),
    FileUpload.FromStream(annexStream, "annex-a.pdf"),
]);
await client.Envelopes.AddDocumentAsync(draft.Id, FileUpload.FromBytes(priceList, "price-list.pdf"));
```

Files go as `multipart/form-data`: each file in a part named `file`, the rest of the request as JSON in a part named
`data`. At most 10 files of 50 MB each; the client refuses bigger ones before it sends anything. A path or a stream
that can seek is streamed, not read into memory, and sent again from the start on a retry. A stream that cannot seek
is read once into memory. Streams stay open unless you pass `ownsStream: true`.

### Downloads

A download is a stream with the file name the API gave and its type. `SaveToAsync` does not replace a file unless you
ask:

```csharp
await using var signed = await client.Envelopes.DownloadAsync(envelope.Id, new EnvelopesDownloadParams { File = "signed" }); // or original, audit_trail, zip
await signed.SaveToAsync("office-lease-signed.pdf");
await signed.SaveToAsync("downloads/");                  // a folder: the API's file name
```

`ReadAllBytesAsync()` reads it into memory instead, and `Content` is the stream itself. A downloaded file can be read
once.

### Verify a signed PDF

```csharp
var result = await client.VerifyAsync(FileUpload.FromPath("signed.pdf"));
Console.WriteLine(result.Overall); // the overall answer; result.Report has every detail
```

## Every page of a list

`ListAsync` returns one page (`Data`, `HasMore`, `NextCursor`). `ListAllAsync` walks every page for you:

```csharp
await foreach (var e in client.Envelopes.ListAllAsync(new EnvelopesListParams { Status = "completed" }))
{
    Console.WriteLine($"{e.Id} {e.Title}");
}
```

Webhook deliveries and the test inbox have `DeliveriesAllAsync` and `MailAllAsync`. Events use `After` and
`NextAfter` the same way:

```csharp
await foreach (var evt in client.Events.ListAllAsync(new EventsListParams { After = lastSequenceSeen }))
{
    Handle(evt);
}
```

The walk stops when `HasMore` is false, when the next value is missing, or when it repeats. The events feed is
opened account by account. Until it is open for yours, `Events.ListAsync` throws a `ZuvoSignInvalidRequestException`
with the code `events_feed_off`, and webhooks still deliver every event.

## Errors

Every exception is a `ZuvoSignException`. An answer from the API throws a subclass of `ZuvoSignApiException`, picked
by the error's type:

| Class | When |
|---|---|
| `ZuvoSignInvalidRequestException` | 400, 404, 409, 413, 415, 422 |
| `ZuvoSignAuthenticationException` | 401: the key is missing, wrong, revoked or expired |
| `ZuvoSignPermissionDeniedException` | 403 |
| `ZuvoSignPlanLimitException` | a plan limit (403), or a balance that cannot pay (402) |
| `ZuvoSignRateLimitException` | 429 |
| `ZuvoSignIdempotencyException` | an `Idempotency-Key` problem |
| `ZuvoSignServerException` | 5xx |
| `ZuvoSignConnectionException`, `ZuvoSignTimeoutException` | no answer |
| `ZuvoSignConfigurationException` | a wrong key, base URL or argument, found before sending |

```csharp
try
{
    await client.Envelopes.GetAsync("env_00000000000000000000000000000000");
}
catch (ZuvoSignInvalidRequestException e)
{
    Console.WriteLine(e.Message); // [404] No envelope has that id.
    Console.WriteLine($"{e.Status} {e.Code} {e.Param} {e.RequestId} {e.DocUrl}");
}
catch (ZuvoSignRateLimitException e)
{
    Console.WriteLine($"wait {e.RetryAfter}");
}
```

Every exception has `Status`, `Type`, `Code`, `Message`, `Param`, `RequestId`, `DocUrl`, `RetryAfter`, `Body`,
`BodyJson` and `Headers`. `ErrorCodes` lists every documented code. Give us the `RequestId` when you write about a
problem. An answer that is not the API's error shape (a proxy's page, for example) still throws a
`ZuvoSignApiException`, with the code `http_<status>`.

The raw answer of the last call is on `client.LastResponse` (`Status`, `Headers`, `RequestId`, `IdempotentReplayed`).

## Retries, timeouts and idempotency

The client retries network errors, timeouts, 429, 500, 502, 503 and 504, up to 3 times (`MaxRetries`). It waits as
long as `Retry-After` says (seconds or a date); without it, 0.5 s doubling to at most 30 s, a little less at random.
A wait over 120 seconds is not slept: the exception is thrown with `RetryAfter` set. Other 4xx answers are never
retried. Redirects are never followed, so the key never goes to another host.

`Timeout` (60 seconds by default) is the longest wait for one try. When it runs out you get a
`ZuvoSignTimeoutException`. When your own `CancellationToken` is cancelled you get an `OperationCanceledException`,
never a timeout, and no retry follows.

Every write (POST, PUT, PATCH, DELETE) carries an `Idempotency-Key`, the same on every retry, so a retry never sends a
document twice. Pass your own to make a write safe across restarts of your program too:

```csharp
var once = new RequestOptions { IdempotencyKey = "invoice-1182" };
await client.Envelopes.CreateAsync(invoice, [FileUpload.FromPath("invoice-1182.pdf")], once);
await client.Envelopes.CreateAsync(invoice, [FileUpload.FromPath("invoice-1182.pdf")], once);
Console.WriteLine(client.LastResponse!.IdempotentReplayed); // True: the first answer, not a second envelope
```

`RequestOptions` can also set `Timeout` and `MaxRetries` for one call.

## Webhooks

Add an endpoint once and keep its secret (it is shown only in this answer):

```csharp
var endpoint = await client.WebhookEndpoints.CreateAsync(new WebhookEndpointsCreateParams
{
    Url = "https://hooks.example.com/zuvosign",
    Events = [WebhookEventTypes.EnvelopeCompleted, WebhookEventTypes.EnvelopeDeclined],
});
Console.WriteLine(endpoint.Secret); // whsec_..., store it with your other secrets
```

Check every request with `ZuvoSignWebhooks.Verify` before you trust it. Give it the raw body exactly as received.

### ASP.NET Core

```csharp
app.MapPost("/zuvosign/webhooks", async (HttpRequest request) =>
{
    using var body = new MemoryStream();
    await request.Body.CopyToAsync(body); // the raw bytes, before anything parses them

    WebhookEvent evt;
    try
    {
        evt = ZuvoSignWebhooks.Verify(body.ToArray(), request.Headers[ZuvoSignWebhooks.SignatureHeader], webhookSecret);
    }
    catch (ZuvoSignSignatureVerificationException)
    {
        return Results.BadRequest();
    }

    if (evt is EnvelopeCompletedEvent done)
    {
        Console.WriteLine($"signed: {done.Data.Envelope.Id}");
    }

    return Results.Ok();
});
```

The whole app is in `examples/AspNetCoreWebhook`.

`Verify` returns a typed event: `EnvelopeCompletedEvent`, `EnvelopeDeclinedEvent`, `TestPingEvent` and one class for
every other type, or `UnknownWebhookEvent` for a type this version does not know yet. Every event has `Raw`, the JSON
as it came. `Verify` refuses a signature more than 5 minutes from now (`tolerance`). While you roll a secret the
header holds one signature per secret, and either matches; you can also pass both:
`ZuvoSignWebhooks.Verify(body, header, new[] { oldSecret, newSecret })`. The same event can arrive more than once:
skip an `evt.Id` you have already handled. Missed some? Read them again with `client.Events.ListAllAsync`.

For your tests, `ZuvoSignWebhooks.Sign(body, secret)` makes a valid header.

## Dependency injection

```bash
dotnet add package ZuvoSign.Extensions.DependencyInjection
```

```csharp
builder.Services.AddZuvoSign(builder.Configuration);          // the "ZuvoSign" section
// or
builder.Services.AddZuvoSign(o => o.ApiKey = builder.Configuration["ZuvoSign:ApiKey"]);
```

Then take `ZuvoSignClient` in any constructor or endpoint. It is a typed client of `IHttpClientFactory`, with a handler
that does not follow redirects. The section takes `ApiKey`, `BaseUrl`, `MaxRetries`, `Timeout` (seconds, or a time
like `00:01:00`) and `ApiVersion`. Keep the key in user secrets or an environment variable (`ZuvoSign__ApiKey`),
not in `appsettings.json`. Do not add another retry handler: the client retries already.

### Your own HttpClient

```csharp
using var client = new ZuvoSignClient(options, httpClient);
```

The library never disposes an `HttpClient` you give it and never changes its `BaseAddress` or `Timeout`. Give it a
handler with `AllowAutoRedirect = false`.

## Any other route

```csharp
var page = await client.RequestAsync("GET", "/v1/envelopes", new Dictionary<string, string?> { ["limit"] = "5" });
var made = await client.RequestAsync("POST", "/v1/contacts", body: new JsonObject { ["name"] = "Mia Chen", ["email"] = "mia.chen@example.com" });
```

`RequestAsync` returns a `JsonElement`; pass a `JsonTypeInfo` (for example `ZuvoSignJsonContext.Default.Envelope`) for
a typed answer, and use `RequestFileAsync` for a route that answers with a file.

## Native AOT and trimming

The library reads and writes JSON with source generated System.Text.Json metadata (`ZuvoSignJsonContext`), so it
builds with `PublishAot` and `PublishTrimmed` without warnings. `examples/ConsoleSend` publishes as a native binary.

## Supported .NET

| Target | For |
|---|---|
| `net10.0` | .NET 10 (LTS) |
| `net11.0` | .NET 11 (STS) |
| `netstandard2.0` | .NET Framework 4.6.2 and later, and older .NET |

Both .NET 10 and .NET 11 are supported by Microsoft until 14 November 2028. .NET 8 and 9 reached their end of support
on 10 November 2026; they can use the `netstandard2.0` build.

## Links

- API reference and guides: https://zuvosign.com/developers/docs
- Support: hello@zuvosign.com
- Security: see SECURITY.md
- Licence: MIT
