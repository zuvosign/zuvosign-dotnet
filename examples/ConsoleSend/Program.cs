// Sends a PDF for signature, then lists the drafts and downloads the original back.
//
//   export ZUVOSIGN_API_KEY=zs_test_...
//   dotnet run --project examples/ConsoleSend -- supplier-agreement.pdf
//
// A test key never emails anyone. The people here are invented; "+sign" makes test mode sign by itself.
using System;
using System.IO;
using System.Threading.Tasks;
using ZuvoSign;

if (args.Length != 1 || !File.Exists(args[0]))
{
    Console.Error.WriteLine("Usage: ConsoleSend <file.pdf>");
    return 2;
}

using var client = new ZuvoSignClient(); // the key from ZUVOSIGN_API_KEY

try
{
    var draft = await client.Envelopes.CreateAsync(
        new EnvelopesCreateParams
        {
            Title = "Supplier agreement",
            Recipients = [new EnvelopesCreateParamsRecipient { Name = "Lena Ortiz", Email = "lena.ortiz+sign@example.com" }],
            ExternalId = "PO-1182",
        },
        [FileUpload.FromPath(args[0])]);

    var pages = (int)draft.Documents[0].PageCount;
    await client.Envelopes.SetFieldsAsync(draft.Id,
    [
        new EnvelopesSetFieldsParamsField { RecipientId = draft.Recipients[0].Id, Type = "signature", Page = pages, X = 72, Y = 96, Width = 180, Height = 44 },
        new EnvelopesSetFieldsParamsField { RecipientId = draft.Recipients[0].Id, Type = "date", Page = pages, X = 72, Y = 72 },
    ]);

    var sent = await client.Envelopes.SendAsync(draft.Id);
    Console.WriteLine($"{sent.Id} {sent.Status} (request {client.LastResponse?.RequestId})");

    await foreach (var envelope in client.Envelopes.ListAllAsync(new EnvelopesListParams { ExternalId = "PO-1182" }))
    {
        Console.WriteLine($"{envelope.Id} {envelope.Title} {envelope.Status}");
    }

    await using var original = await client.Envelopes.DownloadAsync(sent.Id, new EnvelopesDownloadParams { File = "original" });
    var saved = await original.SaveToAsync(Path.Combine(Path.GetTempPath(), original.FileName), overwrite: true);
    Console.WriteLine($"Saved {saved}");
    return 0;
}
catch (ZuvoSignRateLimitException e)
{
    Console.Error.WriteLine($"Slow down: try again in {e.RetryAfter?.TotalSeconds} seconds.");
    return 1;
}
catch (ZuvoSignApiException e)
{
    Console.Error.WriteLine($"{e.Message} (code {e.Code}, request {e.RequestId})");
    return 1;
}
