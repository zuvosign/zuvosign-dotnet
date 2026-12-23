#:project ../../src/ZuvoSign/ZuvoSign.csproj
#:property TargetFramework=net10.0
#:property PublishAot=false

// Checks one recorded webhook request with the library's own ZuvoSignWebhooks.Verify, for the ZuvoSign repository's
// API tests (sdkIntegrationDotnet.db.test.ts):
//
//   dotnet run --file tests/scripts/webhook-check.cs -- <body file> <ZuvoSign-Signature header> <secret file>
//
// Prints "ok <event type> <event class>" and exits 0 when the signature matches, else prints the error code and exits 1.
using System;
using System.IO;
using ZuvoSign;

if (args.Length != 3)
{
    Console.Error.WriteLine("Usage: webhook-check <body file> <header> <secret file>");
    return 2;
}

var body = File.ReadAllBytes(args[0]);
var secret = File.ReadAllText(args[2]).Trim();
try
{
    var evt = ZuvoSignWebhooks.Verify(body, args[1], secret);
    Console.WriteLine($"ok {evt.Type} {evt.GetType().Name}");
    return 0;
}
catch (ZuvoSignSignatureVerificationException e)
{
    Console.WriteLine($"refused {e.Code}");
    return 1;
}
