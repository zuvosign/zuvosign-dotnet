// Receives ZuvoSign webhooks and checks their signature before trusting them.
//
//   ZUVOSIGN_WEBHOOK_SECRET=whsec_... ZUVOSIGN_API_KEY=zs_test_... dotnet run --project examples/AspNetCoreWebhook
//
// Then add https://<your host>/zuvosign/webhooks as an endpoint under Developers, Webhooks (or with
// client.WebhookEndpoints.CreateAsync) and press Send test event.
using System;
using System.IO;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using ZuvoSign;

var builder = WebApplication.CreateBuilder(args);

// The API client for the rest of the app (options from the "ZuvoSign" section, or ZUVOSIGN_API_KEY).
builder.Services.AddZuvoSign(builder.Configuration);

var app = builder.Build();
var secret = builder.Configuration["ZUVOSIGN_WEBHOOK_SECRET"]
    ?? throw new InvalidOperationException("Set ZUVOSIGN_WEBHOOK_SECRET to the endpoint's secret (whsec_...).");

app.MapPost("/zuvosign/webhooks", async (HttpRequest request, ILogger<Program> log) =>
{
    // The signature covers the exact bytes: read the raw body before anything parses it.
    using var buffer = new MemoryStream();
    await request.Body.CopyToAsync(buffer, request.HttpContext.RequestAborted);

    WebhookEvent evt;
    try
    {
        evt = ZuvoSignWebhooks.Verify(buffer.ToArray(), request.Headers[ZuvoSignWebhooks.SignatureHeader], secret);
    }
    catch (ZuvoSignSignatureVerificationException e)
    {
        log.LogWarning("Webhook refused: {Code}", e.Code);
        return Results.BadRequest();
    }

    // The same event can come more than once: skip an id you have already handled.
    switch (evt)
    {
        case EnvelopeCompletedEvent done:
            log.LogInformation("Envelope {Id} ({ExternalId}) is signed by everyone.", done.Data.Envelope.Id, done.Data.Envelope.ExternalId);
            break;
        case EnvelopeDeclinedEvent declined:
            log.LogInformation("Envelope {Id} was declined.", declined.Data.Envelope.Id);
            break;
        case TestPingEvent:
            log.LogInformation("Test event received.");
            break;
        default:
            log.LogInformation("Event {Type} ({Id}).", evt.Type, evt.Id);
            break;
    }

    // Answer within 10 seconds; do slow work after answering.
    return Results.Ok();
});

app.MapGet("/zuvosign/usage", async (ZuvoSignClient client) =>
{
    var usage = await client.Usage.GetAsync();
    return Results.Ok(new { usage.Month, usage.Documents, usage.Calls });
});

await app.RunAsync();
