// Writes src/ZuvoSign/Generated/*.g.cs from the API's OpenAPI document.
//
//   dotnet run --project tools/ZuvoSign.Generator              write the files
//   dotnet run --project tools/ZuvoSign.Generator -- --check   exit 1 when a file is not what the document gives
//
// The document is web/lib/devdocs/openapi.json in the main repository when it exists, else the openapi.json copy in
// this folder (give another one with --spec <path>). The copy travels with the package's own public repository; inside
// the ZuvoSign repository it is refreshed from the upstream document first (written, or compared with --check).

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json.Nodes;

namespace ZuvoSign.Generator;

internal static class Program
{
    private static int Main(string[] args)
    {
        string? spec = null;
        string? root = null;
        var check = false;
        for (var i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--check": check = true; break;
                case "--spec": spec = args[++i]; break;
                case "--root": root = args[++i]; break;
                case "-h":
                case "--help":
                    Console.WriteLine("Usage: dotnet run --project tools/ZuvoSign.Generator -- [--check] [--spec <openapi.json>] [--root <package folder>]");
                    return 0;
                default:
                    Console.Error.WriteLine($"Unknown argument {args[i]}.");
                    return 2;
            }
        }

        root ??= FindRoot();
        var copy = Path.Combine(root, "openapi.json");
        var upstream = Path.GetFullPath(Path.Combine(root, "..", "..", "web", "lib", "devdocs", "openapi.json"));
        spec ??= File.Exists(upstream) ? upstream : copy;
        var specText = File.ReadAllText(spec);

        Dictionary<string, string> files;
        try
        {
            files = new Emitter(JsonNode.Parse(specText)!.AsObject()).Build();
        }
        catch (GeneratorException e)
        {
            Console.Error.WriteLine(e.Message);
            return 1;
        }

        var outputs = files.ToDictionary(kv => Path.Combine(root, "src", "ZuvoSign", "Generated", kv.Key), kv => kv.Value);
        if (!string.Equals(Path.GetFullPath(spec), Path.GetFullPath(copy), StringComparison.Ordinal))
        {
            outputs[copy] = specText;
        }

        var stale = new List<string>();
        foreach (var (path, text) in outputs)
        {
            var now = File.Exists(path) ? File.ReadAllText(path) : null;
            if (now == text)
            {
                continue;
            }

            stale.Add(Path.GetRelativePath(root, path));
            if (!check)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.WriteAllText(path, text, new UTF8Encoding(false));
            }
        }

        // A generated file the document no longer gives is stale too.
        var genDir = Path.Combine(root, "src", "ZuvoSign", "Generated");
        if (Directory.Exists(genDir))
        {
            foreach (var f in Directory.GetFiles(genDir, "*.g.cs"))
            {
                if (!outputs.ContainsKey(f))
                {
                    stale.Add(Path.GetRelativePath(root, f));
                    if (!check)
                    {
                        File.Delete(f);
                    }
                }
            }
        }

        if (check)
        {
            if (stale.Count > 0)
            {
                Console.Error.WriteLine("Stale, run dotnet run --project tools/ZuvoSign.Generator: " + string.Join(", ", stale));
                return 1;
            }

            Console.WriteLine("Generated files match the OpenAPI document.");
            return 0;
        }

        Console.WriteLine(stale.Count > 0 ? "Wrote " + string.Join(", ", stale) : "Wrote nothing (already fresh)");
        return 0;
    }

    private static string FindRoot()
    {
        foreach (var start in new[] { Directory.GetCurrentDirectory(), AppContext.BaseDirectory })
        {
            for (var d = new DirectoryInfo(start); d is not null; d = d.Parent)
            {
                if (File.Exists(Path.Combine(d.FullName, "tools", "ZuvoSign.Generator", "ZuvoSign.Generator.csproj")))
                {
                    return d.FullName;
                }
            }
        }

        throw new InvalidOperationException("Run this from the package folder (the one with tools/ZuvoSign.Generator), or give --root.");
    }
}

internal sealed class GeneratorException(string message) : Exception(message);

/// <summary>A C# type for a schema.</summary>
internal sealed record TypeRef(string Cs, bool IsValue, bool Nullable, string Kind)
{
    // Kind: string, value, list, dict, class, json
    public string Decl(bool forceNullable) => Cs + (Nullable || forceNullable ? "?" : "");
}

internal sealed record Prop(string Wire, string Name, TypeRef Type, bool Required, string Doc);

internal sealed class Model
{
    public required string Name { get; init; }
    public required string Doc { get; init; }
    public required bool Input { get; init; }
    public List<Prop> Props { get; } = [];
    public string? Base { get; set; }
    public bool Query { get; set; }
}

internal sealed class Emitter
{
    // operationId -> (resource, method): the same table as NAMES in integrations/sdk-python/scripts/generate.py.
    // Every operation of the document must be here: a new route gets a name first.
    private static readonly Dictionary<string, (string Resource, string Method)> Names = new()
    {
        ["postEnvelopes"] = ("envelopes", "create"),
        ["getEnvelopes"] = ("envelopes", "list"),
        ["getEnvelopesById"] = ("envelopes", "get"),
        ["patchEnvelopesById"] = ("envelopes", "update"),
        ["deleteEnvelopesById"] = ("envelopes", "delete"),
        ["postEnvelopesByIdDocuments"] = ("envelopes", "add_document"),
        ["deleteEnvelopesByIdDocumentsByIndex"] = ("envelopes", "remove_document"),
        ["putEnvelopesByIdFields"] = ("envelopes", "set_fields"),
        ["postEnvelopesByIdDocumentsByIndexUseFormFields"] = ("envelopes", "use_form_fields"),
        ["postEnvelopesByIdSend"] = ("envelopes", "send"),
        ["postEnvelopesByIdSchedule"] = ("envelopes", "schedule"),
        ["postEnvelopesByIdVoid"] = ("envelopes", "void"),
        ["postEnvelopesByIdRemind"] = ("envelopes", "remind"),
        ["postEnvelopesByIdCorrect"] = ("envelopes", "correct"),
        ["getEnvelopesByIdEvents"] = ("envelopes", "events"),
        ["getEnvelopesByIdDownload"] = ("envelopes", "download"),
        ["postEnvelopesByIdRecipientsByRecipientIdEmbeddedSigning"] = ("envelopes", "embedded_signing"),
        ["postEnvelopesByIdRecipients"] = ("recipients", "add"),
        ["patchEnvelopesByIdRecipientsByRecipientId"] = ("recipients", "update"),
        ["deleteEnvelopesByIdRecipientsByRecipientId"] = ("recipients", "remove"),
        ["postEnvelopesByIdRecipientsByRecipientIdReplace"] = ("recipients", "replace"),
        ["getTemplates"] = ("templates", "list"),
        ["getTemplatesById"] = ("templates", "get"),
        ["postTemplates"] = ("templates", "create"),
        ["postTemplatesByIdSend"] = ("templates", "send"),
        ["postTemplatesByIdBulkSend"] = ("templates", "bulk_send"),
        ["postTemplatesByIdShareLinks"] = ("templates", "create_share_link"),
        ["postVerify"] = ("client", "verify"),
        ["getEvents"] = ("events", "list"),
        ["postWebhookEndpoints"] = ("webhook_endpoints", "create"),
        ["getWebhookEndpoints"] = ("webhook_endpoints", "list"),
        ["getWebhookEndpointsById"] = ("webhook_endpoints", "get"),
        ["patchWebhookEndpointsById"] = ("webhook_endpoints", "update"),
        ["deleteWebhookEndpointsById"] = ("webhook_endpoints", "delete"),
        ["postWebhookEndpointsByIdRollSecret"] = ("webhook_endpoints", "roll_secret"),
        ["postWebhookEndpointsByIdTest"] = ("webhook_endpoints", "test"),
        ["getWebhookEndpointsByIdDeliveries"] = ("webhook_endpoints", "deliveries"),
        ["postWebhookDeliveriesByIdResend"] = ("webhook_endpoints", "resend_delivery"),
        ["getTestMail"] = ("test_mode", "mail"),
        ["postTestClock"] = ("test_mode", "clock"),
        ["deleteTestData"] = ("test_mode", "delete_data"),
        ["getUsage"] = ("usage", "get"),
        ["getTeam"] = ("team", "get"),
        ["getTeamActivity"] = ("team", "activity"),
        ["getContacts"] = ("contacts", "list"),
        ["postContacts"] = ("contacts", "create"),
        ["deleteContactsById"] = ("contacts", "delete"),
        ["getBrand"] = ("brand", "get"),
        // Documents organiser (23 Dec 2026): labels, turned on per account (joined in zs-join-dec23).
        ["getLabels"] = ("labels", "list"),
        ["postLabels"] = ("labels", "create"),
        ["patchLabelsById"] = ("labels", "update"),
        ["deleteLabelsById"] = ("labels", "delete"),
        ["postEnvelopesByIdLabels"] = ("envelopes", "set_labels"),
    };

    // Operations whose methods are written by hand (files, downloads, the events feed's own error); their types,
    // their table entries and their every-page methods are still generated here.
    private static readonly HashSet<string> Hand = ["postEnvelopes", "postEnvelopesByIdDocuments", "postVerify", "getEnvelopesByIdDownload", "getEvents"];

    // The C# name of a path parameter, where "id" means something more precise.
    private static readonly Dictionary<(string Op, string Param), string> PathNames = new()
    {
        [("postEnvelopesByIdRecipients", "id")] = "envelopeId",
        [("patchEnvelopesByIdRecipientsByRecipientId", "id")] = "envelopeId",
        [("deleteEnvelopesByIdRecipientsByRecipientId", "id")] = "envelopeId",
        [("postEnvelopesByIdRecipientsByRecipientIdReplace", "id")] = "envelopeId",
        [("postWebhookDeliveriesByIdResend", "id")] = "deliveryId",
    };

    private static readonly string[] EventBase = ["id", "object", "sequence", "type", "created", "mode", "api_version"];

    private readonly JsonObject _doc;
    private readonly Dictionary<string, Model?> _done = new(StringComparer.Ordinal);
    private readonly List<Model> _models = [];

    public Emitter(JsonObject doc) => _doc = doc;

    // ------------------------------------------------------------------ names

    public static string Pascal(string s)
    {
        var sb = new StringBuilder();
        foreach (var p in System.Text.RegularExpressions.Regex.Split(s, "[^A-Za-z0-9]+"))
        {
            if (p.Length > 0)
            {
                sb.Append(char.ToUpperInvariant(p[0])).Append(p.AsSpan(1));
            }
        }

        return sb.ToString();
    }

    private static string Camel(string s)
    {
        var p = Pascal(s);
        return char.ToLowerInvariant(p[0]) + p[1..];
    }

    private static string Singular(string s)
    {
        if (s.EndsWith("ies", StringComparison.Ordinal))
        {
            return s[..^3] + "y";
        }

        if (s.EndsWith('s') && !s.EndsWith("ss", StringComparison.Ordinal))
        {
            return s[..^1];
        }

        return s + "Item";
    }

    private static string OneLine(string? s) => string.Join(' ', (s ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    private static string Xml(string s) => s.Replace("&", "&amp;", StringComparison.Ordinal).Replace("<", "&lt;", StringComparison.Ordinal).Replace(">", "&gt;", StringComparison.Ordinal);

    private static string Lit(string s) => "\"" + s.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal) + "\"";

    // ------------------------------------------------------------------ schemas

    private (string Name, JsonObject Schema) Resolve(string reference)
    {
        var name = reference[(reference.LastIndexOf('/') + 1)..];
        return (name, _doc["components"]!["schemas"]![name]!.AsObject());
    }

    private JsonObject MergeAllOf(JsonArray parts)
    {
        var props = new JsonObject();
        var required = new JsonArray();
        foreach (var raw in parts)
        {
            var sub = raw!.AsObject();
            if (sub["$ref"] is JsonNode r)
            {
                sub = Resolve(r.GetValue<string>()).Schema;
            }

            if (sub["properties"] is JsonObject p)
            {
                foreach (var (k, v) in p)
                {
                    props[k] = v?.DeepClone();
                }
            }

            if (sub["required"] is JsonArray req)
            {
                foreach (var x in req)
                {
                    if (!required.Any(y => y!.GetValue<string>() == x!.GetValue<string>()))
                    {
                        required.Add(x!.GetValue<string>());
                    }
                }
            }
        }

        return new JsonObject { ["type"] = "object", ["properties"] = props, ["required"] = required };
    }

    /// <summary>Several object shapes in one class: every property, required only where every shape requires it.</summary>
    private JsonObject MergeShapes(List<JsonObject> shapes, string? description)
    {
        var props = new JsonObject();
        HashSet<string>? required = null;
        foreach (var s0 in shapes)
        {
            var s = s0["allOf"] is JsonArray a ? MergeAllOf(a) : s0;
            if (s["properties"] is JsonObject p)
            {
                foreach (var (k, v) in p)
                {
                    if (!props.ContainsKey(k))
                    {
                        props[k] = v?.DeepClone();
                    }
                }
            }

            var req = (s["required"] as JsonArray)?.Select(x => x!.GetValue<string>()).ToHashSet() ?? [];
            required = required is null ? req : required.Intersect(req).ToHashSet();
        }

        var o = new JsonObject { ["type"] = "object", ["properties"] = props, ["required"] = new JsonArray((required ?? []).Order(StringComparer.Ordinal).Select(x => (JsonNode)x).ToArray()) };
        if (description is not null)
        {
            o["description"] = description;
        }

        return o;
    }

    private static readonly TypeRef JsonType = new("JsonElement", true, false, "json");

    private TypeRef Ann(JsonNode? node, string name, bool input)
    {
        if (node is not JsonObject schema || schema.Count == 0 || (schema.Count == 1 && schema.ContainsKey("description")))
        {
            return JsonType;
        }

        if (schema["$ref"] is JsonNode r)
        {
            var (refName, target) = Resolve(r.GetValue<string>());
            if (target["properties"] is null && target["allOf"] is null)
            {
                // A named schema that is not an object (ErrorCode): its own type.
                return Ann(new JsonObject(target.Where(kv => kv.Key != "description").Select(kv => KeyValuePair.Create(kv.Key, kv.Value?.DeepClone()))), refName + "Value", input);
            }

            Define(refName, target, input);
            return new TypeRef(refName, false, false, "class");
        }

        if (schema.ContainsKey("const"))
        {
            var c = schema["const"];
            if (c is null)
            {
                return JsonType with { Nullable = true };
            }

            return ScalarOf(c.GetValueKind() switch
            {
                System.Text.Json.JsonValueKind.String => "string",
                System.Text.Json.JsonValueKind.True or System.Text.Json.JsonValueKind.False => "boolean",
                System.Text.Json.JsonValueKind.Number => "number",
                _ => "",
            });
        }

        if (schema["enum"] is JsonArray en)
        {
            var nullable = en.Any(v => v is null);
            var kinds = en.Where(v => v is not null).Select(v => v!.GetValueKind()).Distinct().ToList();
            var t = kinds.Count == 1 && kinds[0] == System.Text.Json.JsonValueKind.String ? ScalarOf("string") : JsonType;
            return t with { Nullable = nullable || t.Nullable };
        }

        foreach (var key in new[] { "anyOf", "oneOf" })
        {
            if (schema[key] is JsonArray parts)
            {
                var nullable = false;
                var rest = new List<JsonObject>();
                foreach (var p in parts)
                {
                    if (p is JsonObject po && po["type"]?.GetValueKind() == System.Text.Json.JsonValueKind.String && po["type"]!.GetValue<string>() == "null")
                    {
                        nullable = true;
                        continue;
                    }

                    rest.Add(p!.AsObject());
                }

                if (rest.Count == 0)
                {
                    return JsonType with { Nullable = true };
                }

                if (rest.Count == 1)
                {
                    var one = Ann(rest[0], name, input);
                    return one with { Nullable = one.Nullable || nullable };
                }

                bool IsObject(JsonObject o) => o["properties"] is not null || o["allOf"] is not null;
                if (rest.All(IsObject))
                {
                    var merged = MergeShapes(rest, schema["description"]?.GetValue<string>());
                    var t = Ann(merged, name, input);
                    return t with { Nullable = t.Nullable || nullable };
                }

                var types = rest.Select(x => Ann(x, name, input)).Select(t => t.Cs).Distinct().ToList();
                if (types.Count == 1)
                {
                    var t = Ann(rest[0], name, input);
                    return t with { Nullable = t.Nullable || nullable };
                }

                return JsonType with { Nullable = nullable };
            }
        }

        if (schema["allOf"] is JsonArray all)
        {
            var merged = MergeAllOf(all);
            if (schema["description"] is JsonNode d)
            {
                merged["description"] = d.GetValue<string>();
            }

            return Ann(merged, name, input);
        }

        var type = schema["type"];
        if (type is JsonArray list)
        {
            var names = list.Select(x => x!.GetValue<string>()).ToList();
            var nullable = names.Contains("null");
            var rest = names.Where(x => x != "null").ToList();
            if (rest.Count != 1)
            {
                return JsonType with { Nullable = nullable };
            }

            var copy = schema.DeepClone().AsObject();
            copy["type"] = rest[0];
            var one = Ann(copy, name, input);
            return one with { Nullable = one.Nullable || nullable };
        }

        var tn = type?.GetValue<string>();
        switch (tn)
        {
            case "string":
            case "integer":
            case "number":
            case "boolean":
                return ScalarOf(tn);
            case "null":
                return JsonType with { Nullable = true };
            case "array":
                var item = Ann(schema["items"], Singular(name), input);
                return new TypeRef($"List<{item.Decl(false)}>", false, false, "list");
        }

        if (tn == "object" || schema["properties"] is not null)
        {
            if (schema["properties"] is JsonObject props && props.Count > 0)
            {
                Define(name, schema, input);
                return new TypeRef(name, false, false, "class");
            }

            var extra = schema["additionalProperties"];
            if (extra is JsonObject eo && eo.Count > 0)
            {
                var v = Ann(eo, name + "Value", input);
                return new TypeRef($"Dictionary<string, {v.Decl(false)}>", false, false, "dict");
            }

            return new TypeRef("Dictionary<string, JsonElement>", false, false, "dict");
        }

        return JsonType;
    }

    private static TypeRef ScalarOf(string t) => t switch
    {
        "string" => new TypeRef("string", false, false, "string"),
        "integer" => new TypeRef("long", true, false, "value"),
        "number" => new TypeRef("double", true, false, "value"),
        "boolean" => new TypeRef("bool", true, false, "value"),
        _ => JsonType,
    };

    private void Define(string name, JsonObject schema, bool input, string? baseClass = null, string[]? skip = null)
    {
        if (_done.ContainsKey(name))
        {
            return;
        }

        _done[name] = null; // marked first, so a cycle stops
        if (schema["allOf"] is JsonArray all)
        {
            var merged = MergeAllOf(all);
            if (schema["description"] is JsonNode d)
            {
                merged["description"] = d.GetValue<string>();
            }

            schema = merged;
        }

        var model = new Model
        {
            Name = name,
            Input = input,
            Doc = schema["description"] is JsonNode doc ? OneLine(doc.GetValue<string>()) : $"The {name} object of the ZuvoSign API.",
            Base = baseClass,
        };
        _models.Add(model);
        _done[name] = model;

        var required = (schema["required"] as JsonArray)?.Select(x => x!.GetValue<string>()).ToHashSet() ?? [];
        foreach (var (key, sub) in schema["properties"]?.AsObject() ?? [])
        {
            if (skip is not null && skip.Contains(key))
            {
                continue;
            }

            var t = Ann(sub, name + Pascal(key), input);
            var propName = Pascal(key);
            if (propName == name)
            {
                propName += "Value";
            }

            model.Props.Add(new Prop(key, propName, t, required.Contains(key), PropDoc(key, sub as JsonObject)));
        }
    }

    private string PropDoc(string key, JsonObject? s)
    {
        var parts = new List<string>();
        if (s?["description"] is JsonNode d)
        {
            parts.Add(OneLine(d.GetValue<string>()));
        }
        else
        {
            parts.Add($"The {key} field.");
        }

        var target = s;
        if (target?["$ref"] is JsonNode r)
        {
            target = Resolve(r.GetValue<string>()).Schema;
        }

        if (target?["const"] is JsonNode c && c.GetValueKind() == System.Text.Json.JsonValueKind.String)
        {
            parts.Add($"Always \"{c.GetValue<string>()}\".");
        }

        if (target?["enum"] is JsonArray en)
        {
            parts.Add("One of: " + string.Join(", ", en.Select(v => v is null ? "null" : "\"" + v.ToJsonString().Trim('"') + "\"")) + ".");
        }

        return string.Join(" ", parts);
    }

    // ------------------------------------------------------------------ operations

    private sealed record Op(string Id, string Method, string Path, JsonObject Node, string Resource, string Name);

    private List<Op> Operations()
    {
        var ops = new List<Op>();
        foreach (var (path, item) in _doc["paths"]!.AsObject())
        {
            foreach (var (method, op) in item!.AsObject())
            {
                if (method is not ("get" or "post" or "put" or "patch" or "delete"))
                {
                    continue;
                }

                var id = op!["operationId"]?.GetValue<string>() ?? "";
                ops.Add(new Op(id, method.ToUpperInvariant(), path, op.AsObject(), "", ""));
            }
        }

        var missing = ops.Where(o => !Names.ContainsKey(o.Id)).Select(o => o.Id == "" ? $"{o.Method} {o.Path} (no operationId)" : o.Id).ToList();
        if (missing.Count > 0)
        {
            throw new GeneratorException("These operations have no SDK name yet; add them to Names in tools/ZuvoSign.Generator/Program.cs: " + string.Join(", ", missing));
        }

        var gone = Names.Keys.Except(ops.Select(o => o.Id)).Order(StringComparer.Ordinal).ToList();
        if (gone.Count > 0)
        {
            throw new GeneratorException("Names lists operations the document no longer has: " + string.Join(", ", gone));
        }

        return ops.Select(o => o with { Resource = Names[o.Id].Resource, Name = Names[o.Id].Method }).ToList();
    }

    private static string BaseName(Op o) => (o.Resource == "client" ? "" : Pascal(o.Resource)) + Pascal(o.Name);

    private static string ResourceClass(string resource) => Pascal(resource) + "Resource";

    // ------------------------------------------------------------------ output

    public Dictionary<string, string> Build()
    {
        var version = _doc["info"]?["version"]?.GetValue<string>() ?? "";
        foreach (var (name, schema) in _doc["components"]!["schemas"]!.AsObject())
        {
            var s = schema!.AsObject();
            if (s["properties"] is not null || s["allOf"] is not null)
            {
                Define(name, s, false);
            }
        }

        var ops = Operations();
        var info = new List<(Op Op, string? Query, string? Body, bool BodyOptional, TypeRef? Response, bool Multipart, bool Binary, JsonObject? Pagination)>();
        foreach (var o in ops)
        {
            var baseName = BaseName(o);
            string? query = null;
            string? body = null;
            var bodyOptional = true;
            var queryParams = (o.Node["parameters"] as JsonArray)?.Select(p => p!.AsObject()).Where(p => p["in"]?.GetValue<string>() == "query").ToList() ?? [];
            if (queryParams.Count > 0)
            {
                var props = new JsonObject();
                foreach (var p in queryParams)
                {
                    var s = p["schema"]?.DeepClone().AsObject() ?? [];
                    if (p["description"] is JsonNode d)
                    {
                        s["description"] = d.GetValue<string>();
                    }

                    props[p["name"]!.GetValue<string>()] = s;
                }

                query = baseName + "Params";
                Define(query, new JsonObject { ["type"] = "object", ["description"] = $"The query of {o.Method} {o.Path}.", ["properties"] = props }, true);
                ((Model)_done[query]!).Query = true;
            }

            var content = o.Node["requestBody"]?["content"]?.AsObject();
            if (content?["application/json"]?["schema"] is JsonObject js)
            {
                body = baseName + "Params";
                var copy = js.DeepClone().AsObject();
                copy["description"] = $"The body of {o.Method} {o.Path}.";
                Define(body, copy, true);
                bodyOptional = !(js["required"] is JsonArray req && req.Count > 0);
            }

            var responses = o.Node["responses"]!.AsObject();
            var ok = responses["200"] ?? responses["201"];
            var rs = ok?["content"]?["application/json"]?["schema"] as JsonObject;
            TypeRef? response = rs is null ? null : Ann(rs, baseName + "Response", false);
            var multipart = content?.ContainsKey("multipart/form-data") == true;
            var binary = ok?["content"] is JsonObject oc && oc.Count > 0 && !oc.ContainsKey("application/json");
            info.Add((o, query, body, bodyOptional, response, multipart, binary, o.Node["x-pagination"] as JsonObject));
        }

        // Webhook events: one class per event type, on the shared WebhookEvent base.
        var hooks = _doc["webhooks"]?.AsObject() ?? [];
        var eventClasses = new List<(string Type, string Class)>();
        var eventSchema = _doc["components"]!["schemas"]!["Event"]!.AsObject();
        Define("WebhookEvent", new JsonObject { ["type"] = "object", ["description"] = "What every webhook event has. Switch on the type of the object (EnvelopeCompletedEvent and the others) or on Type.", ["properties"] = eventSchema["properties"]!.DeepClone(), ["required"] = eventSchema["required"]!.DeepClone() }, false, null, ["data"]);
        foreach (var (etype, item) in hooks)
        {
            var schema = item?["post"]?["requestBody"]?["content"]?["application/json"]?["schema"] as JsonObject;
            if (schema is null)
            {
                continue;
            }

            var cls = Pascal(etype) + "Event";
            var merged = schema["allOf"] is JsonArray a ? MergeAllOf(a) : schema;
            var summary = item!["post"]?["summary"]?.GetValue<string>();
            merged["description"] = $"The {etype} event" + (summary is null ? "." : ": " + OneLine(summary));
            Define(cls, merged, false, "WebhookEvent", EventBase);
            eventClasses.Add((etype, cls));
        }

        var errorCodes = (_doc["x-error-codes"] as JsonArray)?.Select(e => (Code: e!["code"]!.GetValue<string>(), Status: e["status"]?.GetValue<int>(), Meaning: e["meaning"]?.GetValue<string>())).ToList() ?? [];

        return new Dictionary<string, string>
        {
            ["Models.g.cs"] = EmitModels(version),
            ["Operations.g.cs"] = EmitOperations(version, info.Select(i => (i.Op, i.Multipart, i.Binary, i.Pagination)).ToList(), hooks.Select(h => h.Key).ToList(), eventClasses, errorCodes),
            ["Resources.g.cs"] = EmitResources(version, info.Select(i => (i.Op, i.Query, i.Body, i.BodyOptional, i.Response, i.Pagination)).ToList()),
            ["JsonContext.g.cs"] = EmitContext(version),
        };
    }

    private static string Header(string version) =>
        "// <auto-generated>\n" +
        $"// GENERATED by tools/ZuvoSign.Generator from the API's OpenAPI document ({version}). Do not edit by hand.\n" +
        "// </auto-generated>\n\n#nullable enable\n\n";

    private string EmitModels(string version)
    {
        var sb = new StringBuilder(Header(version));
        sb.Append("using System.Collections.Generic;\nusing System.Globalization;\nusing System.Text.Json;\nusing System.Text.Json.Serialization;\n\nnamespace ZuvoSign;\n");
        foreach (var m in _models)
        {
            sb.Append('\n');
            sb.Append($"/// <summary>{Xml(m.Doc)}</summary>\n");
            var kind = m.Name == "WebhookEvent" ? "abstract partial class" : "sealed partial class";
            sb.Append($"public {kind} {m.Name}{(m.Base is null ? "" : " : " + m.Base)}\n{{\n");
            foreach (var p in m.Props)
            {
                var nullable = m.Input || !p.Required || p.Type.Nullable;
                var decl = p.Type.Decl(nullable);
                var init = "";
                if (!nullable)
                {
                    init = p.Type.Kind switch
                    {
                        "string" => " = \"\";",
                        "list" or "dict" or "class" => " = new();",
                        _ => "",
                    };
                }

                sb.Append($"    /// <summary>{Xml(p.Doc)}</summary>\n");
                sb.Append($"    [JsonPropertyName({Lit(p.Wire)})]\n");
                sb.Append($"    public {decl} {p.Name} {{ get; set; }}{init}\n\n");
            }

            if (m.Base is null)
            {
                sb.Append("    /// <summary>Fields this version of the library does not name yet: kept as they came, and sent as they are.</summary>\n");
                sb.Append("    [JsonExtensionData]\n");
                sb.Append("    public Dictionary<string, JsonElement>? ExtensionData { get; set; }\n");
            }

            if (m.Input && m.Base is null && !m.Query)
            {
                sb.Append("\n    /// <summary>Sends <paramref name=\"field\"/> as JSON null, for a field where null has a meaning (for example send_at: null cancels a scheduled send). Leave the property itself unset.</summary>\n");
                sb.Append("    /// <param name=\"field\">The field's name as the API spells it, for example send_at.</param>\n");
                sb.Append("    /// <returns>This object, to chain calls.</returns>\n");
                sb.Append($"    public {m.Name} WithNull(string field)\n    {{\n        (ExtensionData ??= new Dictionary<string, JsonElement>())[field] = JsonValues.Null;\n        return this;\n    }}\n");
            }

            if (m.Query)
            {
                sb.Append("\n    internal List<KeyValuePair<string, string>> ToQuery()\n    {\n        var query = new List<KeyValuePair<string, string>>();\n");
                foreach (var p in m.Props)
                {
                    var value = p.Type.Cs switch
                    {
                        "string" => p.Name,
                        "bool" => $"({p.Name}.Value ? \"true\" : \"false\")",
                        "long" => $"{p.Name}.Value.ToString(CultureInfo.InvariantCulture)",
                        "double" => $"{p.Name}.Value.ToString(\"R\", CultureInfo.InvariantCulture)",
                        _ => $"{p.Name}.Value.ToString()",
                    };
                    sb.Append($"        if ({p.Name} is not null)\n        {{\n            query.Add(new KeyValuePair<string, string>({Lit(p.Wire)}, {value}));\n        }}\n\n");
                }

                sb.Append("        QueryValues.AppendExtension(query, ExtensionData);\n        return query;\n    }\n\n");
                sb.Append($"    internal {m.Name} Copy()\n    {{\n        var copy = ({m.Name})MemberwiseClone();\n        copy.ExtensionData = ExtensionData is null ? null : new Dictionary<string, JsonElement>(ExtensionData);\n        return copy;\n    }}\n");
            }
            else
            {
                // Remove the blank line left before the closing brace when the last member is a property.
                if (sb[^1] == '\n' && sb[^2] == '\n')
                {
                    sb.Length -= 1;
                }
            }

            sb.Append("}\n");
        }

        return sb.ToString();
    }

    private static string EmitOperations(string version, List<(Op Op, bool Multipart, bool Binary, JsonObject? Pagination)> ops, List<string> eventTypes, List<(string Type, string Class)> eventClasses, List<(string Code, int? Status, string? Meaning)> errorCodes)
    {
        var sb = new StringBuilder(Header(version));
        sb.Append("using System;\nusing System.Collections.Generic;\nusing System.Text.Json;\n\nnamespace ZuvoSign;\n\n");
        sb.Append("internal static partial class Operations\n{\n");
        sb.Append($"    public const string ApiVersion = {Lit(version)};\n\n");
        foreach (var (o, multipart, binary, pag) in ops)
        {
            var resource = o.Resource == "client" ? "" : Pascal(o.Resource);
            sb.Append($"    public static readonly Operation {Pascal(o.Id)} = new({Lit(o.Id)}, {Lit(o.Method)}, {Lit(o.Path)}, {Lit(o.Resource)}, {Lit(o.Name)}, {Lit(resource)}, {Lit(Pascal(o.Name) + "Async")}, multipart: {(multipart ? "true" : "false")}, binary: {(binary ? "true" : "false")}, cursorParam: {(pag is null ? "null" : Lit(pag["cursor_param"]!.GetValue<string>()))}, nextField: {(pag is null ? "null" : Lit(pag["next_field"]!.GetValue<string>()))});\n");
        }

        sb.Append("\n    public static readonly IReadOnlyList<Operation> All = new[]\n    {\n");
        foreach (var (o, _, _, _) in ops)
        {
            sb.Append($"        {Pascal(o.Id)},\n");
        }

        sb.Append("    };\n}\n\n");

        sb.Append("/// <summary>The type of every webhook event the API sends.</summary>\npublic static class WebhookEventTypes\n{\n");
        var seen = new HashSet<string>();
        foreach (var t in eventTypes)
        {
            var n = Pascal(t);
            if (!seen.Add(n))
            {
                throw new GeneratorException($"Two webhook event types make the same name {n}.");
            }

            sb.Append($"    /// <summary>The {Xml(t)} event.</summary>\n    public const string {n} = {Lit(t)};\n\n");
        }

        sb.Append("    /// <summary>Every event type, in the order of the API document.</summary>\n    public static IReadOnlyList<string> All { get; } = new[]\n    {\n");
        foreach (var t in eventTypes)
        {
            sb.Append($"        {Pascal(t)},\n");
        }

        sb.Append("    };\n}\n\n");

        sb.Append("/// <summary>Every error code the API documents (the Code of a ZuvoSignApiException).</summary>\npublic static class ErrorCodes\n{\n");
        seen.Clear();
        foreach (var (code, status, meaning) in errorCodes)
        {
            var n = Pascal(code);
            if (!seen.Add(n))
            {
                throw new GeneratorException($"Two error codes make the same name {n}.");
            }

            var doc = (status is null ? "" : $"HTTP {status}. ") + OneLine(meaning ?? code);
            sb.Append($"    /// <summary>{Xml(doc)}</summary>\n    public const string {n} = {Lit(code)};\n\n");
        }

        sb.Append("    /// <summary>Every documented code, in the order of the API document.</summary>\n    public static IReadOnlyList<string> All { get; } = new[]\n    {\n");
        foreach (var (code, _, _) in errorCodes)
        {
            sb.Append($"        {Pascal(code)},\n");
        }

        sb.Append("    };\n}\n\n");

        sb.Append("public static partial class ZuvoSignWebhooks\n{\n");
        sb.Append("    private static WebhookEvent? Deserialize(string? type, ReadOnlySpan<byte> json) => type switch\n    {\n");
        foreach (var (t, cls) in eventClasses)
        {
            sb.Append($"        {Lit(t)} => JsonSerializer.Deserialize(json, ZuvoSignJson.Context.{cls}),\n");
        }

        sb.Append("        _ => JsonSerializer.Deserialize(json, ZuvoSignJson.Context.UnknownWebhookEvent),\n    };\n}\n");
        return sb.ToString();
    }

    private string EmitResources(string version, List<(Op Op, string? Query, string? Body, bool BodyOptional, TypeRef? Response, JsonObject? Pagination)> ops)
    {
        var sb = new StringBuilder(Header(version));
        sb.Append("using System.Collections.Generic;\nusing System.Runtime.CompilerServices;\nusing System.Text.Json;\nusing System.Threading;\nusing System.Threading.Tasks;\n\nnamespace ZuvoSign;\n");

        var resources = ops.Select(o => o.Op.Resource).Where(r => r != "client").Distinct().ToList();

        // The client's resource properties.
        sb.Append("\npublic sealed partial class ZuvoSignClient\n{\n");
        sb.Append($"    /// <summary>The API version this library was made from ({Xml(version)}).</summary>\n    public const string BuiltForApiVersion = {Lit(version)};\n");
        foreach (var r in resources)
        {
            var field = "_" + Camel(r);
            sb.Append($"\n    private {ResourceClass(r)}? {field};\n");
            sb.Append($"\n    /// <summary>{Xml(ResourceDoc(r))}</summary>\n    public {ResourceClass(r)} {Pascal(r)} => {field} ??= new {ResourceClass(r)}(this);\n");
        }

        EmitMethods(sb, ops.Where(o => o.Op.Resource == "client").ToList(), "this");
        sb.Append("}\n");

        foreach (var r in resources)
        {
            sb.Append($"\n/// <summary>{Xml(ResourceDoc(r))}</summary>\npublic sealed partial class {ResourceClass(r)}\n{{\n");
            sb.Append($"    private readonly ZuvoSignClient _client;\n\n    internal {ResourceClass(r)}(ZuvoSignClient client) => _client = client;\n");
            EmitMethods(sb, ops.Where(o => o.Op.Resource == r).ToList(), "_client");
            sb.Append("}\n");
        }

        return sb.ToString();
    }

    private static string ResourceDoc(string r) => r switch
    {
        "envelopes" => "Envelopes: documents, the people who sign them and their fields.",
        "recipients" => "The people on an envelope.",
        "templates" => "Templates: documents with roles and fields, sent again and again.",
        "events" => "Events in sequence order, to catch up on missed webhook deliveries.",
        "webhook_endpoints" => "Webhook endpoints and their deliveries.",
        "test_mode" => "Calls for test keys only: the test inbox, the test clock and clearing test data.",
        "usage" => "This month's documents and calls, and the plan's limits.",
        "team" => "The team and its activity log.",
        "contacts" => "The address book.",
        "brand" => "The team's brand as signers see it.",
        _ => $"The {r} routes.",
    };

    private void EmitMethods(StringBuilder sb, List<(Op Op, string? Query, string? Body, bool BodyOptional, TypeRef? Response, JsonObject? Pagination)> ops, string client)
    {
        foreach (var (o, query, body, bodyOptional, response, pag) in ops)
        {
            var pathParams = System.Text.RegularExpressions.Regex.Matches(o.Path, @"\{([a-z_]+)\}").Select(m => m.Groups[1].Value).ToList();
            var args = new List<string>();
            var argDocs = new List<(string Name, string Doc)>();
            foreach (var p in pathParams)
            {
                var n = PathNames.TryGetValue((o.Id, p), out var special) ? special : Camel(p);
                var t = p == "index" ? "int" : "string";
                args.Add($"{t} {n}");
                argDocs.Add((n, p == "index" ? "The document's index (0 is the first)." : $"The {Xml(p)} in the path."));
            }

            var paramsType = query ?? body;
            if (paramsType is not null)
            {
                var optional = query is not null || bodyOptional;
                args.Add(optional ? $"{paramsType}? parameters = null" : $"{paramsType} parameters");
                argDocs.Add(("parameters", query is not null ? "The query: only the properties you set are sent." : "The body: only the properties you set are sent."));
            }

            var method = Pascal(o.Name) + "Async";
            var summary = OneLine(o.Node["summary"]?.GetValue<string>() ?? o.Id);
            var pathExpr = PathExpr(o, pathParams);
            var bodyExpr = body is null ? "null" : $"JsonBody.From(parameters, ZuvoSignJson.Context.{body})";
            var queryExpr = query is null ? "null" : "parameters?.ToQuery()";

            if (!Hand.Contains(o.Id))
            {
                if (response is null || response.Kind != "class")
                {
                    throw new GeneratorException($"{o.Id}: the answer is not an object; give it a hand written method.");
                }

                sb.Append('\n');
                sb.Append($"    /// <summary>{Xml(summary)} ({o.Method} {Xml(o.Path)}).</summary>\n");
                foreach (var (n, d) in argDocs)
                {
                    sb.Append($"    /// <param name=\"{n}\">{d}</param>\n");
                }

                sb.Append("    /// <param name=\"options\">Per request options: the Idempotency-Key of a write, a timeout, the number of retries.</param>\n");
                sb.Append("    /// <param name=\"cancellationToken\">Stops the request and any wait between retries.</param>\n");
                sb.Append($"    /// <returns>The API's answer.</returns>\n");
                sb.Append($"    public Task<{response.Cs}> {method}({string.Join(", ", args.Append("RequestOptions? options = null").Append("CancellationToken cancellationToken = default"))})\n");
                sb.Append($"        => {client}.SendJsonAsync(Operations.{Pascal(o.Id)}, {pathExpr}, {queryExpr}, {bodyExpr}, ZuvoSignJson.Context.{response.Cs}, options, cancellationToken);\n");
            }

            if (pag is not null)
            {
                EmitAll(sb, o, query!, response!, pag, args, argDocs, method);
            }
        }
    }

    private void EmitAll(StringBuilder sb, Op o, string query, TypeRef response, JsonObject pag, List<string> args, List<(string Name, string Doc)> argDocs, string method)
    {
        var page = (Model)_done[response.Cs]!;
        var data = page.Props.Single(p => p.Wire == "data");
        var item = data.Type.Cs["List<".Length..^1];
        var cursorWire = pag["cursor_param"]!.GetValue<string>();
        var nextWire = pag["next_field"]!.GetValue<string>();
        var hasMoreWire = pag["has_more_field"]?.GetValue<string>() ?? "has_more";
        var q = (Model)_done[query]!;
        var cursor = q.Props.Single(p => p.Wire == cursorWire);
        var next = page.Props.Single(p => p.Wire == nextWire);
        var hasMore = page.Props.Single(p => p.Wire == hasMoreWire);
        if (cursor.Type.Cs != next.Type.Cs)
        {
            throw new GeneratorException($"{o.Id}: {cursorWire} is {cursor.Type.Cs} but {nextWire} is {next.Type.Cs}.");
        }

        var allName = o.Name == "list" ? "ListAllAsync" : Pascal(o.Name) + "AllAsync";
        var pathArgs = args.Take(args.Count - 1).Select(a => a.Split(' ')[1]).ToList();
        var nextNullable = !next.Required || next.Type.Nullable;
        var hasMoreNullable = !hasMore.Required || hasMore.Type.Nullable;
        sb.Append('\n');
        sb.Append($"    /// <summary>Every item of {Xml(method)} across all pages: it follows {Xml(nextWire)} until has_more is false, the next value is missing, or it repeats.</summary>\n");
        foreach (var (n, d) in argDocs)
        {
            sb.Append($"    /// <param name=\"{n}\">{(n == "parameters" ? "The query of the first page (filters and limit)." : d)}</param>\n");
        }

        sb.Append("    /// <param name=\"options\">Per request options for every page.</param>\n");
        sb.Append("    /// <param name=\"cancellationToken\">Stops the walk.</param>\n");
        sb.Append("    /// <returns>The items, one page after the other.</returns>\n");
        var sig = args.Take(args.Count - 1).Append($"{query}? parameters = null").Append("RequestOptions? options = null").Append("[EnumeratorCancellation] CancellationToken cancellationToken = default");
        sb.Append($"    public async IAsyncEnumerable<{item}> {allName}({string.Join(", ", sig)})\n    {{\n");
        sb.Append($"        var query = parameters?.Copy() ?? new {query}();\n");
        sb.Append("        while (true)\n        {\n");
        sb.Append($"            var page = await {method}({string.Join(", ", pathArgs.Append("query").Append("options").Append("cancellationToken"))}).ConfigureAwait(false);\n");
        sb.Append($"            foreach (var item in page.{data.Name})\n            {{\n                yield return item;\n            }}\n\n");
        var nextValue = nextNullable ? $"page.{next.Name}" : $"({next.Type.Cs}?)page.{next.Name}";
        sb.Append($"            var next = {nextValue};\n");
        var hasMoreExpr = hasMoreNullable ? $"page.{hasMore.Name} != true" : $"!page.{hasMore.Name}";
        sb.Append($"            if ({hasMoreExpr} || next is null || Equals(next, query.{cursor.Name}))\n            {{\n                yield break;\n            }}\n\n");
        sb.Append($"            query.{cursor.Name} = next;\n        }}\n    }}\n");
    }

    private static string PathExpr(Op o, List<string> pathParams)
    {
        var parts = new List<string>();
        var rest = o.Path;
        foreach (var p in pathParams)
        {
            var i = rest.IndexOf("{" + p + "}", StringComparison.Ordinal);
            if (i > 0)
            {
                parts.Add(Lit(rest[..i]));
            }

            var n = PathNames.TryGetValue((o.Id, p), out var special) ? special : Camel(p);
            parts.Add(p == "index" ? $"Paths.Segment({Lit(p)}, {n})" : $"Paths.Segment({Lit(p)}, {n})");
            rest = rest[(i + p.Length + 2)..];
        }

        if (rest.Length > 0)
        {
            parts.Add(Lit(rest));
        }

        return string.Join(" + ", parts);
    }

    private string EmitContext(string version)
    {
        var sb = new StringBuilder(Header(version));
        sb.Append("using System.Collections.Generic;\nusing System.Text.Json;\nusing System.Text.Json.Serialization;\n\nnamespace ZuvoSign;\n\n");
        sb.Append("/// <summary>The System.Text.Json metadata for every type of this library, made at build time (no reflection, so it trims and works ahead of time).</summary>\n");
        sb.Append("[JsonSourceGenerationOptions(DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull, UseStringEnumConverter = false)]\n");
        sb.Append("[JsonSerializable(typeof(JsonElement))]\n");
        sb.Append("[JsonSerializable(typeof(UnknownWebhookEvent))]\n");
        foreach (var m in _models.Where(m => m.Name != "WebhookEvent"))
        {
            sb.Append($"[JsonSerializable(typeof({m.Name}))]\n");
        }

        sb.Append("public sealed partial class ZuvoSignJsonContext : JsonSerializerContext\n{\n}\n");
        return sb.ToString();
    }
}
