using System.Text.Json;
using System.Text.Json.Nodes;

namespace Conformance.Shared;

/// <summary>
/// Minimal reader over the assembled Smithy AST (model.json) — exposes operation traits used by
/// the conformance suite (httpRequestTests, httpResponseTests, httpMalformedRequestTests). We
/// deliberately don't model the
/// full AST; we only project the bits the runner needs.
/// </summary>
internal sealed class SmithyTestModel
{
    private readonly JsonObject shapes;

    private SmithyTestModel(JsonObject shapes)
    {
        this.shapes = shapes;
    }

    public JsonObject RawShapes => shapes;

    public static SmithyTestModel Load()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "smithy-model.json");
        if (!File.Exists(path))
        {
            throw new FileNotFoundException(
                $"smithy-model.json not found beside test assembly at {path}. "
                    + "Make sure the suite copies it to output (tests/Conformance/Directory.Build.targets)."
            );
        }
        var root = JsonNode.Parse(File.ReadAllText(path))!.AsObject();
        return new SmithyTestModel(root["shapes"]!.AsObject());
    }

    public IEnumerable<HttpRequestTestCase> EnumerateHttpRequestTests(string protocol)
    {
        foreach (var (id, shape) in shapes)
        {
            if (shape is not JsonObject obj || (string?)obj["type"] != "operation")
                continue;
            var traits = obj["traits"] as JsonObject;
            var arr = traits?["smithy.test#httpRequestTests"] as JsonArray;
            if (arr is null)
                continue;
            foreach (var node in arr)
            {
                if (node is not JsonObject c || (string?)c["protocol"] != protocol)
                    continue;
                yield return HttpRequestTestCase.From(id, c, traits);
            }
        }
    }

    /// <summary>
    /// Malformed-request cases, already expanded: a case carrying <c>testParameters</c> stands for
    /// one run per value, so expansion belongs here rather than in every caller.
    /// </summary>
    public IEnumerable<HttpMalformedRequestTestCase> EnumerateHttpMalformedRequestTests(
        string protocol
    )
    {
        foreach (var (id, shape) in shapes)
        {
            if (shape is not JsonObject obj || (string?)obj["type"] != "operation")
                continue;
            var arr =
                (obj["traits"] as JsonObject)?["smithy.test#httpMalformedRequestTests"]
                as JsonArray;
            if (arr is null)
                continue;
            foreach (var node in arr)
            {
                if (node is not JsonObject c || (string?)c["protocol"] != protocol)
                    continue;
                foreach (var expanded in HttpMalformedRequestTestCase.Expand(id, c))
                    yield return expanded;
            }
        }
    }

    public IEnumerable<HttpResponseTestCase> EnumerateHttpResponseTests(string protocol)
    {
        foreach (var (id, shape) in shapes)
        {
            if (shape is not JsonObject obj)
                continue;
            var type = (string?)obj["type"];
            if (type != "operation" && type != "structure")
                continue;
            var traits = obj["traits"] as JsonObject;
            var arr = traits?["smithy.test#httpResponseTests"] as JsonArray;
            if (arr is null)
                continue;
            foreach (var node in arr)
            {
                if (node is not JsonObject c || (string?)c["protocol"] != protocol)
                    continue;
                yield return HttpResponseTestCase.From(id, c);
            }
        }
    }
}

internal sealed record HttpRequestTestCase(
    string ShapeId,
    string Id,
    string Method,
    string Uri,
    IReadOnlyList<string> QueryParams,
    IReadOnlyList<string> RequireQueryParams,
    IReadOnlyList<string> ForbidQueryParams,
    IReadOnlyDictionary<string, string> Headers,
    IReadOnlyList<string> RequireHeaders,
    IReadOnlyList<string> ForbidHeaders,
    string? Body,
    string? BodyMediaType,
    string? Host,
    string? ResolvedHost,
    JsonNode? Params,
    string AppliesTo,
    string Protocol
)
{
    /// <summary>The expected body's bytes; see <see cref="FixtureBody"/>.</summary>
    public byte[] BodyBytes => FixtureBody.Decode(Protocol, Body);

    /// <summary>Operation local name (e.g. "Health" for "alloy.test#Health").</summary>
    public string OperationName => ShapeId.Split('#')[^1];

    public bool AppliesToClient => AppliesTo is "client" or "both";

    public bool AppliesToServer => AppliesTo is "server" or "both";

    public static HttpRequestTestCase From(
        string shapeId,
        JsonObject c,
        JsonObject? operationTraits
    ) =>
        new(
            shapeId,
            (string)c["id"]!,
            (string)c["method"]!,
            (string)c["uri"]!,
            ReadStringList(c, "queryParams"),
            ReadStringList(c, "requireQueryParams"),
            ReadStringList(c, "forbidQueryParams"),
            ReadStringMap(c, "headers"),
            ReadStringList(c, "requireHeaders"),
            ReadStringList(c, "forbidHeaders"),
            (string?)c["body"],
            (string?)c["bodyMediaType"],
            (string?)c["host"],
            (string?)c["resolvedHost"],
            c["params"],
            ResolveAppliesTo(c, operationTraits),
            (string)c["protocol"]!
        );

    private static string ResolveAppliesTo(JsonObject testCase, JsonObject? operationTraits)
    {
        if ((string?)testCase["appliesTo"] is { } appliesTo)
            return appliesTo;

        // Some upstream fixtures predate appliesTo but describe behavior that only an outgoing
        // client request can observe. An omitted empty query list is indistinguishable from null
        // to a server, and request-compression fixtures intentionally omit the wire body because
        // they assert SDK-side compression behavior.
        if (
            operationTraits?["smithy.api#tags"] is JsonArray tags
            && tags.Any(tag => (string?)tag == "client-only")
        )
        {
            return "client";
        }
        if (operationTraits?.ContainsKey("smithy.api#requestCompression") == true)
            return "client";

        return "both";
    }

    private static IReadOnlyList<string> ReadStringList(JsonObject c, string key) =>
        c[key] is JsonArray a ? [.. a.Select(n => (string)n!)] : [];

    private static Dictionary<string, string> ReadStringMap(JsonObject c, string key) =>
        c[key] is JsonObject o ? o.ToDictionary(kv => kv.Key, kv => (string)kv.Value!) : [];
}

internal sealed record HttpResponseTestCase(
    string ShapeId,
    string Id,
    int Code,
    IReadOnlyDictionary<string, string> Headers,
    string? Body,
    string? BodyMediaType,
    JsonNode? Params,
    string AppliesTo,
    string Protocol,
    JsonObject? VendorParams = null,
    string? VendorParamsShape = null
)
{
    /// <summary>The response body's bytes; see <see cref="FixtureBody"/>.</summary>
    public byte[] BodyBytes => FixtureBody.Decode(Protocol, Body);

    public string OperationOrErrorName => ShapeId.Split('#')[^1];

    public bool AppliesToClient => AppliesTo is "client" or "both";

    public bool AppliesToServer => AppliesTo is "server" or "both";

    public static HttpResponseTestCase From(string shapeId, JsonObject c)
    {
        var headers = c["headers"] is JsonObject h
            ? h.ToDictionary(kv => kv.Key, kv => (string)kv.Value!)
            : new Dictionary<string, string>();
        return new HttpResponseTestCase(
            shapeId,
            (string)c["id"]!,
            (int)c["code"]!,
            headers,
            (string?)c["body"],
            (string?)c["bodyMediaType"],
            c["params"],
            (string?)c["appliesTo"] ?? "both",
            (string)c["protocol"]!,
            c["vendorParams"] as JsonObject,
            (string?)c["vendorParamsShape"]
        );
    }
}

/// <summary>
/// A fixture body as bytes. A binary protocol's fixtures give the body in base64; every other
/// protocol's give it as text. The protocol decides, not the media type: an rpcv2Cbor fixture may
/// carry a body without one.
/// </summary>
internal static class FixtureBody
{
    public static byte[] Decode(string protocol, string? body) =>
        string.IsNullOrEmpty(body) ? []
        : protocol == "smithy.protocols#rpcv2Cbor" ? Convert.FromBase64String(body)
        : System.Text.Encoding.UTF8.GetBytes(body);
}
