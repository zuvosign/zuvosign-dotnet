using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;

namespace ZuvoSign;

/// <summary>One route of the API, as the generator read it from the OpenAPI document.</summary>
internal sealed class Operation
{
    public Operation(string id, string method, string path, string resource, string name, string clientResource, string clientMethod, bool multipart, bool binary, string? cursorParam, string? nextField)
    {
        Id = id;
        Method = method;
        Path = path;
        Resource = resource;
        Name = name;
        ClientResource = clientResource;
        ClientMethod = clientMethod;
        Multipart = multipart;
        Binary = binary;
        CursorParam = cursorParam;
        NextField = nextField;
    }

    public string Id { get; }

    public string Method { get; }

    public string Path { get; }

    /// <summary>The resource in the shared NAMES table (snake case, "client" for a method on the client).</summary>
    public string Resource { get; }

    /// <summary>The method in the shared NAMES table (snake case).</summary>
    public string Name { get; }

    /// <summary>The client property that holds the method ("" for the client itself).</summary>
    public string ClientResource { get; }

    /// <summary>The .NET method name.</summary>
    public string ClientMethod { get; }

    public bool Multipart { get; }

    public bool Binary { get; }

    public string? CursorParam { get; }

    public string? NextField { get; }
}

/// <summary>Path segments, escaped so an id can never reach another route.</summary>
internal static class Paths
{
    public static string Segment(string name, string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            throw new ZuvoSignConfigurationException($"{name} is required.", "parameter_missing", name);
        }

        return Uri.EscapeDataString(value);
    }

    public static string Segment(string name, int value) => Segment(name, value.ToString(CultureInfo.InvariantCulture));
}

/// <summary>Query values that are not named yet (a params object's ExtensionData).</summary>
internal static class QueryValues
{
    public static void AppendExtension(List<KeyValuePair<string, string>> query, Dictionary<string, JsonElement>? extra)
    {
        if (extra is null)
        {
            return;
        }

        foreach (var kv in extra)
        {
            switch (kv.Value.ValueKind)
            {
                case JsonValueKind.Null:
                case JsonValueKind.Undefined:
                    break;
                case JsonValueKind.String:
                    query.Add(new KeyValuePair<string, string>(kv.Key, kv.Value.GetString()!));
                    break;
                case JsonValueKind.True:
                    query.Add(new KeyValuePair<string, string>(kv.Key, "true"));
                    break;
                case JsonValueKind.False:
                    query.Add(new KeyValuePair<string, string>(kv.Key, "false"));
                    break;
                default:
                    query.Add(new KeyValuePair<string, string>(kv.Key, kv.Value.GetRawText()));
                    break;
            }
        }
    }
}

/// <summary>JSON values the library needs as JsonElement.</summary>
internal static class JsonValues
{
    public static JsonElement Null { get; } = Parse("null");

    public static JsonElement EmptyObject { get; } = Parse("{}");

    public static JsonElement Parse(string json)
    {
        using var doc = JsonDocument.Parse(json);
        return doc.RootElement.Clone();
    }
}

/// <summary>A JSON request body, serialized once and sent the same on every try.</summary>
internal sealed class JsonBody
{
    private static readonly byte[] EmptyObjectBytes = "{}"u8.ToArray();

    private JsonBody(byte[] utf8) => Utf8 = utf8;

    public byte[] Utf8 { get; }

    /// <summary>True for an empty object: a multipart request then has no "data" part.</summary>
    public bool IsEmpty => Utf8.Length == 2 && Utf8[0] == (byte)'{' && Utf8[1] == (byte)'}';

    public static JsonBody Empty { get; } = new(EmptyObjectBytes);

    public static JsonBody From<T>(T? value, JsonTypeInfo<T> typeInfo)
        where T : class
        => value is null ? Empty : new JsonBody(JsonSerializer.SerializeToUtf8Bytes(value, typeInfo));

    public static JsonBody FromUtf8(byte[] utf8) => new(utf8);
}

/// <summary>The serializer settings of the wire: only set properties are sent, and text is written as it is (no \u002B for a plus sign).</summary>
internal static class ZuvoSignJson
{
    public static ZuvoSignJsonContext Context { get; } = new(new JsonSerializerOptions
    {
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    });
}
