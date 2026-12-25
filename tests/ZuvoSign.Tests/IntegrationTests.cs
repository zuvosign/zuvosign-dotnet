using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using Xunit;

namespace ZuvoSign.Tests;

/// <summary>
/// Against a real ZuvoSign API in test mode. Runs only when these are set (the ZuvoSign repository's API tests start a
/// local API and set them); without them every test here is skipped with the reason.
///
///   ZUVOSIGN_TEST_BASE_URL   for example http://127.0.0.1:4000
///   ZUVOSIGN_TEST_KEY        a test key (zs_test_...) with the read, files, write, send, templates and webhooks scopes
///   ZUVOSIGN_TEST_PDF        a path to a PDF (one page or more)
///   ZUVOSIGN_TEST_OUT        optional: a folder where the webhook secret is written for the harness
///
/// Invented people at example.com only.
/// </summary>
public class IntegrationTests
{
    private static readonly string? BaseUrl = Environment.GetEnvironmentVariable("ZUVOSIGN_TEST_BASE_URL");
    private static readonly string? Key = Environment.GetEnvironmentVariable("ZUVOSIGN_TEST_KEY");
    private static readonly string? Pdf = Environment.GetEnvironmentVariable("ZUVOSIGN_TEST_PDF");
    private static readonly bool Ready = !string.IsNullOrEmpty(BaseUrl) && !string.IsNullOrEmpty(Key) && !string.IsNullOrEmpty(Pdf) && File.Exists(Pdf);
    private const string Why = "set ZUVOSIGN_TEST_BASE_URL, ZUVOSIGN_TEST_KEY and ZUVOSIGN_TEST_PDF to run against a real API";

    private static ZuvoSignClient Client(int maxRetries = 1) => new(new ZuvoSignClientOptions { ApiKey = Key, BaseUrl = BaseUrl, MaxRetries = maxRetries });

    private static EnvelopesCreateParams Lease(string externalId) => new()
    {
        Title = "Lease for Unit 4B",
        ExternalId = externalId,
        Metadata = new Dictionary<string, string> { ["unit"] = "4B" },
        Recipients = [new EnvelopesCreateParamsRecipient { Name = "Lena Ortiz", Email = "lena.ortiz@example.com" }],
        Fields = [new EnvelopesCreateParamsField { Recipient = 0, Type = "signature", Page = 1, X = 72, Y = 120, Width = 180, Height = 44 }],
        Send = false,
    };

    [Fact]
    public async Task Usage_is_test_mode()
    {
        Assert.SkipUnless(Ready, Why);
        using var z = Client();
        var usage = await z.Usage.GetAsync(cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal("usage", usage.Object);
        Assert.Equal("test", usage.Mode);
    }

    [Fact]
    public async Task The_whole_life_of_an_envelope()
    {
        Assert.SkipUnless(Ready, Why);
        var ct = TestContext.Current.CancellationToken;
        using var z = Client();
        var suffix = Guid.NewGuid().ToString("N");
        var externalId = "sdk-dotnet-" + suffix;
        var idem = new RequestOptions { IdempotencyKey = "sdk-dotnet-create-" + suffix };

        var made = await z.Envelopes.CreateAsync(Lease(externalId), [FileUpload.FromPath(Pdf!)], idem, ct);
        Assert.Equal("envelope", made.Object);
        Assert.Equal("draft", made.Status);
        Assert.Equal("test", made.Mode);
        Assert.Equal(Path.GetFileName(Pdf), made.Documents[0].FileName);
        Assert.True(made.Documents[0].PageCount >= 1);
        Assert.Single(made.Fields);
        Assert.Equal(201, z.LastResponse!.Status);
        Assert.False(z.LastResponse.IdempotentReplayed);

        // The same Idempotency-Key and body give the stored answer.
        var again = await z.Envelopes.CreateAsync(Lease(externalId), [FileUpload.FromPath(Pdf!)], idem, ct);
        Assert.Equal(made.Id, again.Id);
        Assert.True(z.LastResponse!.IdempotentReplayed);
        Assert.Equal("true", z.LastResponse.Headers["Idempotent-Replayed"]);

        try
        {
            var got = await z.Envelopes.GetAsync(made.Id, cancellationToken: ct);
            Assert.Equal("lena.ortiz@example.com", got.Recipients[0].Email);
            Assert.Equal("4B", got.Metadata["unit"]);

            var updated = await z.Envelopes.UpdateAsync(made.Id, new EnvelopesUpdateParams { Title = "Lease for Unit 4B (2027)" }, cancellationToken: ct);
            Assert.Equal("Lease for Unit 4B (2027)", updated.Title);

            // Every page, one envelope per page, filtered by external_id: proves the paging with limit 1.
            var found = new List<string>();
            await foreach (var e in z.Envelopes.ListAllAsync(new EnvelopesListParams { ExternalId = externalId, Limit = 1 }, cancellationToken: ct))
            {
                found.Add(e.Id);
            }

            Assert.Equal(new[] { made.Id }, found);
            var drafts = new List<string>();
            await foreach (var e in z.Envelopes.ListAllAsync(new EnvelopesListParams { Status = "draft" }, cancellationToken: ct))
            {
                drafts.Add(e.Id);
            }

            Assert.Contains(made.Id, drafts);

            await using (var original = await z.Envelopes.DownloadAsync(made.Id, new EnvelopesDownloadParams { File = "original" }, cancellationToken: ct))
            {
                var bytes = await original.ReadAllBytesAsync(ct);
                Assert.Equal("%PDF-", Encoding.ASCII.GetString(bytes, 0, 5));
            }

            var sent = await z.Envelopes.SendAsync(made.Id, cancellationToken: ct);
            Assert.Equal("sent", sent.Status);
            var events = await z.Envelopes.EventsAsync(made.Id, cancellationToken: ct);
            Assert.Equal("list", events.Object);
            var mail = await z.TestMode.MailAsync(new TestModeMailParams { Limit = 5 }, cancellationToken: ct);
            Assert.Equal("list", mail.Object);

            var v = await z.VerifyAsync(FileUpload.FromPath(Pdf!), cancellationToken: ct);
            Assert.Equal("verification", v.Object);

            // A sent envelope is voided before it can be deleted (the signer has no +sign, so it waits).
            Assert.Equal("voided", (await z.Envelopes.VoidAsync(made.Id, new EnvelopesVoidParams { Reason = "Wrong unit number" }, cancellationToken: ct)).Status);
        }
        finally
        {
            var gone = await z.Envelopes.DeleteAsync(made.Id, cancellationToken: ct);
            Assert.Equal(made.Id, gone.Id);
            Assert.Equal("envelope", gone.Object);
            Assert.True(gone.Deleted);
        }
    }

    [Fact]
    public async Task Errors_from_the_real_api_come_as_the_right_classes()
    {
        Assert.SkipUnless(Ready, Why);
        var ct = TestContext.Current.CancellationToken;
        using var z = Client();
        var missing = await Assert.ThrowsAsync<ZuvoSignInvalidRequestException>(() => z.Envelopes.GetAsync("env_" + new string('0', 32), cancellationToken: ct));
        Assert.Equal(404, missing.Status);
        Assert.Equal("resource_missing", missing.Code);
        Assert.StartsWith("req_", missing.RequestId, StringComparison.Ordinal);
        Assert.StartsWith("[404] ", missing.Message, StringComparison.Ordinal);

        var typo = new EnvelopesCreateParams { Title = "Typo" };
        typo.ExtensionData = new() { ["recipents"] = JsonElement.Parse("[]") };
        Assert.Equal("parameter_invalid", (await Assert.ThrowsAsync<ZuvoSignInvalidRequestException>(() => z.Envelopes.CreateAsync(typo, cancellationToken: ct))).Code);

        using var wrong = new ZuvoSignClient(new ZuvoSignClientOptions { ApiKey = "zs_test_" + new string('x', 40), BaseUrl = BaseUrl, MaxRetries = 0 });
        Assert.Equal("invalid_api_key", (await Assert.ThrowsAsync<ZuvoSignAuthenticationException>(() => wrong.Usage.GetAsync(cancellationToken: ct))).Code);

        var activity = await Assert.ThrowsAnyAsync<ZuvoSignApiException>(() => z.Team.ActivityAsync(new TeamActivityParams { After = 1, Before = 2 }, cancellationToken: ct));
        Assert.True(activity is ZuvoSignInvalidRequestException or ZuvoSignPermissionDeniedException, activity.ToString());
    }

    [Fact]
    public async Task Events_feed_page_or_events_feed_off()
    {
        Assert.SkipUnless(Ready, Why);
        using var z = Client();
        try
        {
            var page = await z.Events.ListAsync(new EventsListParams { After = 0, Limit = 1 }, cancellationToken: TestContext.Current.CancellationToken);
            Assert.Equal("list", page.Object);
        }
        catch (ZuvoSignInvalidRequestException e)
        {
            Assert.Equal("events_feed_off", e.Code);
            Assert.Equal(404, e.Status);
            Assert.StartsWith("[404] The events feed is not open", e.Message, StringComparison.Ordinal);
            Assert.StartsWith("req_", e.RequestId, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task Webhook_endpoint_secret_ping_and_delete()
    {
        Assert.SkipUnless(Ready, Why);
        var ct = TestContext.Current.CancellationToken;
        using var z = Client();
        WebhookEndpoint ep;
        try
        {
            ep = await z.WebhookEndpoints.CreateAsync(new WebhookEndpointsCreateParams { Url = "https://hooks.example.com/zuvosign", Events = ["envelope.completed", "envelope.declined"], Description = "Lumen payroll" }, cancellationToken: ct);
        }
        catch (ZuvoSignInvalidRequestException e) when (e.Code == "webhook_url_refused")
        {
            // The API resolves the host before it accepts an address; where hooks.example.com has no DNS record, use
            // example.com itself, which resolves to a public address.
            Assert.Equal("url", e.Param);
            ep = await z.WebhookEndpoints.CreateAsync(new WebhookEndpointsCreateParams { Url = "https://example.com/zuvosign", Events = ["envelope.completed"] }, cancellationToken: ct);
        }

        try
        {
            Assert.StartsWith("whsec_", ep.Secret, StringComparison.Ordinal);
            var list = await z.WebhookEndpoints.ListAsync(cancellationToken: ct);
            Assert.Contains(list.Data, x => x.Id == ep.Id && x.Secret is null); // the secret is shown once

            const string body = """{"id":"evt_x","object":"event","sequence":1,"type":"test.ping","created":"2026-12-23T00:00:00.000Z","mode":"test","api_version":"2026-12-17","data":{"message":"hi"}}""";
            Assert.IsType<TestPingEvent>(ZuvoSignWebhooks.Verify(body, ZuvoSignWebhooks.Sign(body, ep.Secret!), ep.Secret!));

            // A real delivery: the API sends test.ping now and reports the receiving server's answer.
            var ping = await z.WebhookEndpoints.TestAsync(ep.Id, cancellationToken: ct);
            Assert.Equal("webhook_delivery", ping.Object);
            Assert.Equal("succeeded", ping.Status);
            var log = await z.WebhookEndpoints.DeliveriesAsync(ep.Id, cancellationToken: ct);
            Assert.Contains(log.Data, d => d.Id == ping.Id);

            // The test harness checks the signed request it recorded with this secret.
            var outDir = Environment.GetEnvironmentVariable("ZUVOSIGN_TEST_OUT");
            if (!string.IsNullOrEmpty(outDir))
            {
                await File.WriteAllTextAsync(Path.Combine(outDir, "dotnet-secret.txt"), ep.Secret, ct);
            }
        }
        finally
        {
            var del = await z.WebhookEndpoints.DeleteAsync(ep.Id, cancellationToken: ct);
            Assert.True(del.Deleted);
            Assert.Equal(ep.Id, del.Id);
        }
    }

    [Fact]
    public async Task Test_mail_inbox()
    {
        Assert.SkipUnless(Ready, Why);
        using var z = Client();
        var inbox = await z.TestMode.MailAsync(new TestModeMailParams { Limit = 5 }, cancellationToken: TestContext.Current.CancellationToken);
        Assert.NotNull(inbox.Data);
        var all = 0;
        await foreach (var _ in z.TestMode.MailAllAsync(new TestModeMailParams { Limit = 2 }, cancellationToken: TestContext.Current.CancellationToken))
        {
            all++;
        }

        Assert.True(all >= inbox.Data.Count);
    }
}
