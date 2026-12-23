using System;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Xunit;

namespace ZuvoSign.Tests;

public class WebhookTests
{
    // Invented secrets built from parts, so secret scanners stay quiet.
    private static readonly string Secret = "whsec_" + string.Concat(System.Linq.Enumerable.Repeat("ab12", 8));
    private static readonly string Other = "whsec_" + string.Concat(System.Linq.Enumerable.Repeat("cd34", 8));
    private const string Body = """{"id":"evt_eeeeeeeeeeeeeeeeeeeeeeeeeeeeeeee","object":"event","sequence":9,"type":"envelope.completed","created":"2026-12-20T10:00:00.000Z","mode":"test","api_version":"2026-12-17","data":{"envelope":{"id":"env_11111111111111111111111111111111","status":"completed","external_id":"PO-1182"}}}""";

    [Fact]
    public void Good_signature_bytes_string_and_span_give_the_typed_event()
    {
        var header = ZuvoSignWebhooks.Sign(Body, Secret);
        var evt = ZuvoSignWebhooks.Verify(Encoding.UTF8.GetBytes(Body), header, Secret);
        var done = Assert.IsType<EnvelopeCompletedEvent>(evt);
        Assert.Equal("envelope.completed", done.Type);
        Assert.Equal(9, done.Sequence);
        Assert.Equal("PO-1182", done.Data.Envelope.ExternalId);
        Assert.Equal("evt_" + new string('e', 32), ZuvoSignWebhooks.Verify(Body, header, Secret).Id);
        Assert.Equal(9, ZuvoSignWebhooks.Verify(Encoding.UTF8.GetBytes(Body).AsSpan(), header, Secret).Sequence);
        Assert.Equal("completed", evt.Raw.GetProperty("data").GetProperty("envelope").GetProperty("status").GetString());
    }

    [Fact]
    public void Signature_matches_the_api_formula()
    {
        const long t = 1766224800;
        var want = Convert.ToHexString(HMACSHA256.HashData(Encoding.UTF8.GetBytes(Secret), Encoding.UTF8.GetBytes($"{t}.{Body}"))).ToLowerInvariant();
        Assert.Equal($"t={t},v1={want}", ZuvoSignWebhooks.Sign(Body, Secret, DateTimeOffset.FromUnixTimeSeconds(t)));
        Assert.Equal($"t={t},v1={want}", ZuvoSignWebhooks.Sign(Encoding.UTF8.GetBytes(Body), Secret, DateTimeOffset.FromUnixTimeSeconds(t)));
    }

    [Fact]
    public void Tampered_body()
    {
        var header = ZuvoSignWebhooks.Sign(Body, Secret);
        var e = Assert.Throws<ZuvoSignSignatureVerificationException>(() => ZuvoSignWebhooks.Verify(Body.Replace("completed", "declined", StringComparison.Ordinal), header, Secret));
        Assert.Equal("signature_mismatch", e.Code);
        Assert.IsAssignableFrom<ZuvoSignException>(e);
    }

    [Fact]
    public void Wrong_secret()
    {
        Assert.Equal("signature_mismatch", Assert.Throws<ZuvoSignSignatureVerificationException>(() => ZuvoSignWebhooks.Verify(Body, ZuvoSignWebhooks.Sign(Body, Other), Secret)).Code);
    }

    [Fact]
    public void Old_and_future_times()
    {
        var now = DateTimeOffset.FromUnixTimeSeconds(DateTimeOffset.UtcNow.ToUnixTimeSeconds());
        var old = ZuvoSignWebhooks.Sign(Body, Secret, now.AddSeconds(-301));
        Assert.Equal("signature_too_old", Assert.Throws<ZuvoSignSignatureVerificationException>(() => ZuvoSignWebhooks.Verify(Body, old, Secret, now: now)).Code);
        Assert.Equal("signature_too_old", Assert.Throws<ZuvoSignSignatureVerificationException>(() => ZuvoSignWebhooks.Verify(Body, ZuvoSignWebhooks.Sign(Body, Secret, now.AddSeconds(400)), Secret, now: now)).Code);
        Assert.Equal("event", ZuvoSignWebhooks.Verify(Body, old, Secret, TimeSpan.FromSeconds(600), now).Object);
        // 300 seconds is still inside the default tolerance.
        Assert.Equal("event", ZuvoSignWebhooks.Verify(Body, ZuvoSignWebhooks.Sign(Body, Secret, now.AddSeconds(-300)), Secret, now: now).Object);
        // Zero turns the time check off.
        Assert.Equal("event", ZuvoSignWebhooks.Verify(Body, ZuvoSignWebhooks.Sign(Body, Secret, now.AddDays(-30)), Secret, TimeSpan.Zero, now).Object);
    }

    [Fact]
    public void Rolled_secret_two_v1()
    {
        var at = DateTimeOffset.UtcNow;
        var oldV1 = ZuvoSignWebhooks.Sign(Body, Other, at).Split("v1=")[1];
        var newV1 = ZuvoSignWebhooks.Sign(Body, Secret, at).Split("v1=")[1];
        var header = $"t={at.ToUnixTimeSeconds()},v1={oldV1},v1={newV1}";
        Assert.Equal("envelope.completed", ZuvoSignWebhooks.Verify(Body, header, Secret).Type);
        Assert.Equal("envelope.completed", ZuvoSignWebhooks.Verify(Body, header, Other).Type);
        Assert.Equal("event", ZuvoSignWebhooks.Verify(Body, ZuvoSignWebhooks.Sign(Body, Other, at), new[] { Secret, Other }).Object);
        Assert.Throws<ZuvoSignSignatureVerificationException>(() => ZuvoSignWebhooks.Verify(Body, header, "whsec_" + new string('0', 32)));
    }

    [Theory]
    [InlineData(null, "missing_signature")]
    [InlineData("", "missing_signature")]
    [InlineData("garbage", "invalid_signature")]
    [InlineData("t=abc,v1=00", "invalid_signature")]
    [InlineData("t=123", "invalid_signature")]
    [InlineData("v1=00", "invalid_signature")]
    [InlineData("t=1,v1=é", "invalid_signature")]
    public void Bad_headers(string? header, string code)
    {
        Assert.Equal(code, Assert.Throws<ZuvoSignSignatureVerificationException>(() => ZuvoSignWebhooks.Verify(Body, header, Secret)).Code);
    }

    [Fact]
    public void No_secret()
    {
        var header = ZuvoSignWebhooks.Sign(Body, Secret);
        Assert.Equal("missing_secret", Assert.Throws<ZuvoSignSignatureVerificationException>(() => ZuvoSignWebhooks.Verify(Body, header, "")).Code);
        Assert.Equal("missing_secret", Assert.Throws<ZuvoSignSignatureVerificationException>(() => ZuvoSignWebhooks.Verify(Body, header, Array.Empty<string>())).Code);
    }

    [Fact]
    public void Body_that_is_not_an_event_object()
    {
        foreach (var body in new[] { "not json", "[1,2]" })
        {
            Assert.Equal("invalid_body", Assert.Throws<ZuvoSignSignatureVerificationException>(() => ZuvoSignWebhooks.Verify(body, ZuvoSignWebhooks.Sign(body, Secret), Secret)).Code);
        }

        Assert.Equal("invalid_body", Assert.Throws<ZuvoSignSignatureVerificationException>(() => ZuvoSignWebhooks.Verify((string)null!, "t=1,v1=00", Secret)).Code);
    }

    [Fact]
    public void Unknown_type_and_unexpected_data_give_an_untyped_event()
    {
        const string future = """{"id":"evt_1","object":"event","sequence":1,"type":"envelope.teleported","created":"2026-12-20T10:00:00.000Z","mode":"test","api_version":"2026-12-17","data":{"to":"Mars"}}""";
        var u = Assert.IsType<UnknownWebhookEvent>(ZuvoSignWebhooks.Verify(future, ZuvoSignWebhooks.Sign(future, Secret), Secret));
        Assert.Equal("Mars", u.Data.GetProperty("to").GetString());
        const string odd = """{"id":"evt_2","object":"event","sequence":2,"type":"envelope.completed","created":"x","mode":"test","api_version":"x","data":{"envelope":"not an object"}}""";
        var u2 = Assert.IsType<UnknownWebhookEvent>(ZuvoSignWebhooks.Verify(odd, ZuvoSignWebhooks.Sign(odd, Secret), Secret));
        Assert.Equal("envelope.completed", u2.Type);
    }

    [Fact]
    public void Every_documented_event_type_has_a_class()
    {
        foreach (var type in WebhookEventTypes.All)
        {
            var body = JsonSerializer.Serialize(new Dictionary<string, object> { ["id"] = "evt_1", ["object"] = "event", ["sequence"] = 1, ["type"] = type, ["created"] = "2026-12-20T10:00:00.000Z", ["mode"] = "test", ["api_version"] = "2026-12-17", ["data"] = new Dictionary<string, object>() });
            var evt = ZuvoSignWebhooks.Verify(body, ZuvoSignWebhooks.Sign(body, Secret), Secret);
            Assert.IsNotType<UnknownWebhookEvent>(evt);
            Assert.Equal(type, evt.Type);
        }

        Assert.Equal(15, WebhookEventTypes.All.Count);
    }

    [Fact]
    public void Test_ping_and_recipient_replaced_shapes()
    {
        const string ping = """{"id":"evt_3","object":"event","sequence":3,"type":"test.ping","created":"2026-12-20T10:00:00.000Z","mode":"test","api_version":"2026-12-17","data":{"message":"hi"}}""";
        Assert.IsType<TestPingEvent>(ZuvoSignWebhooks.Verify(ping, ZuvoSignWebhooks.Sign(ping, Secret), Secret));
        const string replaced = """{"id":"evt_4","object":"event","sequence":4,"type":"recipient.replaced","created":"2026-12-20T10:00:00.000Z","mode":"test","api_version":"2026-12-17","data":{"envelope_id":"env_1","recipient_id":"rcp_2"}}""";
        var r = Assert.IsType<RecipientReplacedEvent>(ZuvoSignWebhooks.Verify(replaced, ZuvoSignWebhooks.Sign(replaced, Secret), Secret));
        Assert.Equal("rcp_2", r.Data.RecipientId);
    }

    [Fact]
    public void Verify_from_a_header_map()
    {
        var headers = new Dictionary<string, string> { ["content-type"] = "application/json", ["zuvosign-signature"] = ZuvoSignWebhooks.Sign(Body, Secret) };
        Assert.IsType<EnvelopeCompletedEvent>(ZuvoSignWebhooks.VerifyFromHeaders(Encoding.UTF8.GetBytes(Body), headers, new[] { Secret }));
        Assert.Equal("missing_signature", Assert.Throws<ZuvoSignSignatureVerificationException>(() => ZuvoSignWebhooks.VerifyFromHeaders(Encoding.UTF8.GetBytes(Body), new Dictionary<string, string>(), new[] { Secret })).Code);
    }

    [Fact]
    public void Parse_header_spaces_and_case()
    {
        var (t, v1) = ZuvoSignWebhooks.ParseHeader(" t=5 , v1=AB ,v1=cd");
        Assert.Equal(5, t);
        Assert.Equal(new[] { "ab", "cd" }, v1);
    }
}
