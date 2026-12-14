using System.Net.Http;
using NSmithy.Core;
using NSmithy.Core.Serde;

namespace NSmithy.Protocols.Rest;

/// <summary>
/// Everything a REST client or server operation needs to (de)serialize one operation, derived once
/// from the operation's <c>@http</c> trait. Every HTTP binding plan and body codec is
/// <em>compiled here</em> and reused for every call — nothing is recompiled per request. Each side
/// compiles its own plan, with its own read mode.
/// </summary>
internal sealed class RestOperationPlan<TInput, TOutput, TInputBuilder, TOutputBuilder>
{
    public required HttpMethod HttpMethod { get; init; }
    public required string UriTemplate { get; init; }

    /// <summary>Default success status from the operation's <c>@http(code)</c> (200 when absent).</summary>
    public required int SuccessStatusCode { get; init; }

    /// <summary>True when the operation has no modeled output (<c>Unit</c>); such responses carry no body.</summary>
    public required bool OutputIsUnit { get; init; }

    /// <summary>Content-Type emitted for a structured (projection) body.</summary>
    public required string BodyContentType { get; init; }

    /// <summary>Pre-resolved value for the request's <c>Accept</c> header.</summary>
    public required string AcceptType { get; init; }

    /// <summary>
    /// The <c>Content-Type</c> a request body must carry, or null when the operation models no
    /// request body at all — in which case a request that sends one is rejected rather than ignored.
    /// </summary>
    public required string? RequestContentType { get; init; }

    /// <summary>
    /// True when the request body is an opaque blob payload, whose <c>Content-Type</c> the protocol
    /// therefore does not constrain. See <see cref="PayloadMediaType.IsOpaque"/>.
    /// </summary>
    public required bool RequestMediaTypeIsOpaque { get; init; }

    /// <summary>The same for the response, which is what an <c>Accept</c> header is matched against.</summary>
    public required bool ResponseMediaTypeIsOpaque { get; init; }

    /// <summary>True when the response payload is a streaming blob and must not be buffered.</summary>
    public required bool OutputHasStreamingPayload { get; init; }

    public required RestStructPlan<TInput, TInputBuilder> Input { get; init; }

    public required RestStructPlan<TOutput, TOutputBuilder> Output { get; init; }

    internal static RestOperationPlan<TInput, TOutput, TInputBuilder, TOutputBuilder> Compile(
        OperationSchema<TInput, TOutput> operation,
        StructSchema<TInput, TInputBuilder> inputSchema,
        StructSchema<TOutput, TOutputBuilder> outputSchema,
        IRestBodyCodecFactory codecFactory,
        bool stringPayloadsAsText
    )
    {
        ArgumentNullException.ThrowIfNull(operation);
        ArgumentNullException.ThrowIfNull(inputSchema);
        ArgumentNullException.ThrowIfNull(outputSchema);
        ArgumentNullException.ThrowIfNull(codecFactory);

        var httpTrait =
            operation.GetTrait(RestTraits.Http)
            ?? throw new InvalidOperationException(
                $"Operation '{operation.Id}' is missing the @http trait."
            );
        var http = httpTrait.Value.AsObject();
        var httpMethod = ResolveHttpMethod(http["method"].AsString());
        var uriTemplate = http["uri"].AsString();
        var successStatusCode = http.TryGetValue("code", out var codeDoc)
            ? (int)codeDoc.AsNumber()
            : 200;
        // A synthetic unit models no body at all, which is not the same as a structure the model
        // declares with no members: that one still has a body, an empty object.
        var outputIsUnit =
            typeof(TOutput) == typeof(SmithyUnit)
            || operation.Output.Resolved is UnitSchema
            || Schemas.IsSyntheticUnit(operation.Output);
        var inputIsUnit =
            typeof(TInput) == typeof(SmithyUnit)
            || operation.Input.Resolved is UnitSchema
            || Schemas.IsSyntheticUnit(operation.Input);

        var input = RestStructPlan<TInput, TInputBuilder>.Compile(
            inputSchema,
            HttpBindingSide.Request,
            codecFactory,
            stringPayloadsAsText,
            emptyStructOnNullPayload: true,
            uriTemplate
        );
        var output = RestStructPlan<TOutput, TOutputBuilder>.Compile(
            outputSchema,
            HttpBindingSide.Response,
            codecFactory,
            stringPayloadsAsText,
            emptyStructOnNullPayload: false
        );

        // A structure the model declares still has a body when every member is bound elsewhere —
        // an empty object — but a synthetic unit has none, and an input whose members are all bound
        // to the URI or headers leaves nothing for the body to carry.
        var inputHasBody =
            input.PayloadMember is null
            && !inputIsUnit
            && (input.BodyMemberNames.Count > 0 || input.MemberCount == 0);

        // Request bodies don't materialize top-level defaults (the client sends only what was set).
        if (input.PayloadMember is null && input.BodyMemberNames.Count > 0)
        {
            input.BodyCodec = input.CompileBodyCodec(
                codecFactory,
                new CodecFactoryOptions
                {
                    MaterializeTopLevelDefaults = false,
                    DefaultRootName = operation.Id.Name + "Request",
                }
            );
        }

        // A modeled (non-Unit) structure output always serializes a body — at minimum `{}` — even
        // when every member is bound to a header/status, so build the codec regardless of member
        // count. Unit outputs and payload-bound outputs are handled separately. Responses
        // materialize top-level defaults. Only a client reads an output, and it fills a required
        // member the service left out rather than failing.
        if (output.PayloadMember is null && !outputIsUnit)
        {
            output.BodyCodec = output.CompileBodyCodec(
                codecFactory,
                new CodecFactoryOptions
                {
                    MaterializeTopLevelDefaults = true,
                    ReadMode = WireReadMode.Lenient,
                    DefaultRootName = operation.Id.Name + "Response",
                }
            );
        }

        var inputPayload = input.PayloadMember;
        var outputPayload = output.PayloadMember;

        return new RestOperationPlan<TInput, TOutput, TInputBuilder, TOutputBuilder>
        {
            HttpMethod = httpMethod,
            UriTemplate = uriTemplate,
            SuccessStatusCode = successStatusCode,
            OutputIsUnit = outputIsUnit,
            BodyContentType = codecFactory.ContentType,
            AcceptType = outputPayload is null
                ? codecFactory.ContentType
                : PayloadMediaType.Of(
                    outputPayload.Target,
                    outputPayload.MemberTraits,
                    codecFactory,
                    stringPayloadsAsText
                ),
            RequestContentType =
                inputPayload is not null
                    ? PayloadMediaType.Of(
                        inputPayload.Target,
                        inputPayload.MemberTraits,
                        codecFactory,
                        stringPayloadsAsText
                    )
                : inputHasBody ? codecFactory.ContentType
                : null,
            RequestMediaTypeIsOpaque =
                inputPayload is not null
                && PayloadMediaType.IsOpaque(inputPayload.Target, inputPayload.MemberTraits),
            ResponseMediaTypeIsOpaque =
                outputPayload is not null
                && PayloadMediaType.IsOpaque(outputPayload.Target, outputPayload.MemberTraits),
            OutputHasStreamingPayload =
                outputPayload is not null
                && (
                    outputPayload.Target.Resolved is IEventStreamSchema
                    || outputPayload.MemberTraits.ContainsKey(RestTraits.Streaming)
                ),
            Input = input,
            Output = output,
        };
    }

    private static HttpMethod ResolveHttpMethod(string method) =>
        method.ToUpperInvariant() switch
        {
            "GET" => HttpMethod.Get,
            "POST" => HttpMethod.Post,
            "PUT" => HttpMethod.Put,
            "DELETE" => HttpMethod.Delete,
            "PATCH" => HttpMethod.Patch,
            "HEAD" => HttpMethod.Head,
            "OPTIONS" => HttpMethod.Options,
            _ => new HttpMethod(method),
        };
}

/// <summary>
/// Receives a compiled plan with the input and output builder types in scope, which a REST client
/// or server operation needs to read into a builder.
/// </summary>
internal interface IRestOperationPlanVisitor<TInput, TOutput, out TResult>
{
    TResult Visit<TInputBuilder, TOutputBuilder>(
        RestOperationPlan<TInput, TOutput, TInputBuilder, TOutputBuilder> plan
    );
}

internal static class RestOperationPlan
{
    /// <summary>
    /// Compiles the plan for an operation, recovering its input and output builder types from the
    /// structure schemas, and hands it to <paramref name="visitor"/>. Runs once per operation and
    /// side; the per-call path never recompiles a codec.
    /// </summary>
    public static TResult Compile<TInput, TOutput, TResult>(
        OperationSchema<TInput, TOutput> operation,
        IRestBodyCodecFactory codecFactory,
        bool stringPayloadsAsText,
        IRestOperationPlanVisitor<TInput, TOutput, TResult> visitor
    )
    {
        ArgumentNullException.ThrowIfNull(operation);
        var inputSchema =
            operation.Input.Resolved as IStructSchema<TInput>
            ?? throw new InvalidOperationException(
                $"Operation '{operation.Id}' input must be a structure schema."
            );
        var outputSchema =
            operation.Output.Resolved as IStructSchema<TOutput>
            ?? throw new InvalidOperationException(
                $"Operation '{operation.Id}' output must be a structure schema."
            );
        return inputSchema.Accept(
            new InputCompiler<TInput, TOutput, TResult>(
                operation,
                outputSchema,
                codecFactory,
                stringPayloadsAsText,
                visitor
            )
        );
    }

    private sealed class InputCompiler<TInput, TOutput, TResult>(
        OperationSchema<TInput, TOutput> operation,
        IStructSchema<TOutput> outputSchema,
        IRestBodyCodecFactory codecFactory,
        bool stringPayloadsAsText,
        IRestOperationPlanVisitor<TInput, TOutput, TResult> visitor
    ) : IStructSchemaVisitor<TInput, TResult>
    {
        public TResult Visit<TInputBuilder>(StructSchema<TInput, TInputBuilder> inputSchema) =>
            outputSchema.Accept(
                new OutputCompiler<TInput, TOutput, TInputBuilder, TResult>(
                    operation,
                    inputSchema,
                    codecFactory,
                    stringPayloadsAsText,
                    visitor
                )
            );
    }

    private sealed class OutputCompiler<TInput, TOutput, TInputBuilder, TResult>(
        OperationSchema<TInput, TOutput> operation,
        StructSchema<TInput, TInputBuilder> inputSchema,
        IRestBodyCodecFactory codecFactory,
        bool stringPayloadsAsText,
        IRestOperationPlanVisitor<TInput, TOutput, TResult> visitor
    ) : IStructSchemaVisitor<TOutput, TResult>
    {
        public TResult Visit<TOutputBuilder>(StructSchema<TOutput, TOutputBuilder> outputSchema) =>
            visitor.Visit(
                RestOperationPlan<TInput, TOutput, TInputBuilder, TOutputBuilder>.Compile(
                    operation,
                    inputSchema,
                    outputSchema,
                    codecFactory,
                    stringPayloadsAsText
                )
            );
    }
}
