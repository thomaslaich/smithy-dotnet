using System.Xml;
using NSmithy.Codecs.Xml;
using NSmithy.Core;
using NSmithy.Core.Serde;
using NSmithy.Http;

namespace NSmithy.Protocols.AwsQuery;

public sealed class AwsQueryProtocol : QueryProtocol
{
    public AwsQueryProtocol()
        : base(ec2Query: false) { }
}

public sealed class Ec2QueryProtocol : QueryProtocol
{
    public Ec2QueryProtocol()
        : base(ec2Query: true) { }
}

public abstract class QueryProtocol(bool ec2Query) : IProtocol
{
    private const string FormContentType = "application/x-www-form-urlencoded";
    private static readonly ShapeId AwsQueryError = ShapeId.Parse("aws.protocols#awsQueryError");
    private static readonly XmlCodecFactory CodecFactory = XmlCodecFactory.Default;

    // A client fills a required member the service left out rather than failing the call.
    private static readonly CodecFactoryOptions ClientRead = new()
    {
        ReadMode = WireReadMode.Lenient,
    };

    public IServiceProtocol ForService(ServiceSchema service)
    {
        ArgumentNullException.ThrowIfNull(service);
        if (string.IsNullOrWhiteSpace(service.Version))
        {
            throw new ArgumentException(
                "AWS Query protocols require a service schema with a Smithy version.",
                nameof(service)
            );
        }
        return new ServiceProtocol(
            service,
            ec2Query ? QueryProtocolKind.Ec2Query : QueryProtocolKind.AwsQuery
        );
    }

    private sealed class ServiceProtocol(ServiceSchema service, QueryProtocolKind kind)
        : IServiceProtocol
    {
        public IClientOperationProtocol<TInput, TOutput> ForClientOperation<TInput, TOutput>(
            OperationSchema<TInput, TOutput> operation
        )
        {
            ArgumentNullException.ThrowIfNull(operation);
            return new OperationProtocol<TInput, TOutput>(service, operation, kind);
        }

        public IServerOperationProtocol<TInput, TOutput> ForServerOperation<TInput, TOutput>(
            OperationSchema<TInput, TOutput> operation
        ) =>
            throw new NotSupportedException(
                "AWS Query protocols do not support serving operations."
            );
    }

    private sealed class OperationProtocol<TInput, TOutput>
        : IClientOperationProtocol<TInput, TOutput>
    {
        private readonly string action;
        private readonly QueryFormSerializer<TInput> requestSerializer;
        private readonly Schema<TOutput> outputSchema;
        private readonly IXmlCodec<TOutput> responseCodec;
        private readonly bool outputIsSmithyUnit;
        private readonly bool outputIsUnit;
        private readonly QueryProtocolKind kind;
        private readonly Action<SmithyHttpRequest>? requestTransform;
        private readonly ModeledErrorDeserializer errors;

        public OperationProtocol(
            ServiceSchema service,
            OperationSchema<TInput, TOutput> operation,
            QueryProtocolKind kind
        )
        {
            action = operation.Id.Name;
            requestSerializer = new QueryFormSerializer<TInput>(
                kind,
                action,
                service.Version,
                operation.Input
            );
            outputSchema = operation.Output;
            responseCodec = CodecFactory.FromSchema(operation.Output, ClientRead);
            outputIsSmithyUnit = typeof(TOutput) == typeof(SmithyUnit);
            outputIsUnit = outputIsSmithyUnit || Schemas.IsSyntheticUnit(operation.Output);
            this.kind = kind;
            requestTransform = SmithyRequestModifiers.Compile(operation);
            errors = ModeledErrorDeserializer.Compile(
                [
                    .. service
                        .ErrorsOf(operation)
                        .Select(error => error.Accept(QueryStatus.Instance)),
                ],
                new ErrorReader(kind),
                response => response.Content.Length == 0 ? null : ReadCode(response.Content, kind),
                ModeledErrorPolicy.DiscriminatorOrHttpStatus,
                error => QueryErrorCode(QueryErrorTrait(error.UntypedSchema))
            );
        }

        public SmithyHttpRequest SerializeRequest(
            TInput input,
            CancellationToken cancellationToken = default
        )
        {
            var request = new SmithyHttpRequest(HttpMethod.Post, "/")
            {
                Body = new SmithyHttpBody.Bytes(requestSerializer.Serialize(input)),
                ContentType = FormContentType,
            };
            request.Headers["Accept"] = ["text/xml"];
            requestTransform?.Invoke(request);
            return request;
        }

        public ValueTask<TOutput> DeserializeResponseAsync(
            SmithyHttpClientResponse response,
            CancellationToken cancellationToken = default
        )
        {
            ArgumentNullException.ThrowIfNull(response);
            if (outputIsSmithyUnit)
            {
                return ValueTask.FromResult((TOutput)(object)SmithyUnit.Value);
            }
            if (response.Content.Length == 0 || outputIsUnit)
            {
                return ValueTask.FromResult(CreateEmptyOutput(outputSchema));
            }

            using var reader = OpenDocument(response.Content);
            if (
                kind == QueryProtocolKind.AwsQuery
                && !XmlPayload.MoveToChild(reader, action + "Result")
            )
            {
                XmlPayload.ReadToEnd(reader);
                return ValueTask.FromResult(CreateEmptyOutput(outputSchema));
            }

            var output = responseCodec.Deserialize(reader);
            XmlPayload.ReadToEnd(reader);
            return ValueTask.FromResult(output);
        }

        // A query error without a body names no error and resolves to none, whatever its status.
        public ValueTask<ResponseError?> ReadErrorAsync(
            SmithyHttpClientResponse response,
            CancellationToken cancellationToken = default
        )
        {
            ArgumentNullException.ThrowIfNull(response);
            return ValueTask.FromResult(
                !ModeledErrorDeserializer.IsHttpError(response) ? null
                : response.Content.Length == 0 ? new ResponseError(null, null)
                : errors.Read(response)
            );
        }

        /// <summary>An error's status code, as its <c>awsQueryError</c> trait overrides it.</summary>
        private sealed class QueryStatus : IOperationErrorSchemaVisitor<IOperationErrorSchema>
        {
            public static QueryStatus Instance { get; } = new();

            public IOperationErrorSchema Visit<TError>(OperationErrorSchema<TError> error)
                where TError : Exception =>
                QueryErrorStatusCode(QueryErrorTrait(error.Schema)) is { } status
                && status != error.HttpStatusCode
                    ? new OperationErrorSchema<TError>(error.Id, error.Schema, status)
                    : error;
        }

        /// <summary>Reads a modeled error from the response's query error element.</summary>
        private sealed class ErrorReader(QueryProtocolKind kind) : IErrorReaderCompiler
        {
            public Func<SmithyHttpClientResponse, TError> Compile<TError>(
                OperationErrorSchema<TError> schema
            )
                where TError : Exception
            {
                var codec = CodecFactory.FromSchema(schema.Schema, ClientRead);
                return response =>
                {
                    using var reader = OpenErrorElement(response.Content, kind);
                    var error = codec.Deserialize(reader);
                    XmlPayload.ReadToEnd(reader);
                    return error;
                };
            }
        }

        private static IReadOnlyDictionary<string, Document>? QueryErrorTrait(Schema schema) =>
            schema.GetTrait(AwsQueryError)?.Value is { Kind: DocumentKind.Object } value
                ? value.AsObject()
                : null;

        private static string? QueryErrorCode(IReadOnlyDictionary<string, Document>? trait) =>
            trait is not null
            && trait.TryGetValue("code", out var code)
            && code.Kind == DocumentKind.String
                ? code.AsString()
                : null;

        private static int? QueryErrorStatusCode(IReadOnlyDictionary<string, Document>? trait) =>
            trait is not null
            && trait.TryGetValue("httpResponseCode", out var status)
            && status.Kind == DocumentKind.Number
                ? (int)status.AsNumber()
                : null;
    }

    // Whitespace-only text reads as empty in query responses.
    private static XmlReader OpenDocument(ReadOnlyMemory<byte> content)
    {
        var reader = XmlPayload.CreateReader(content, ignoreWhitespace: true);
        reader.MoveToContent();
        return reader;
    }

    private static XmlReader OpenErrorElement(ReadOnlyMemory<byte> content, QueryProtocolKind kind)
    {
        var reader = OpenDocument(content);
        var found =
            kind == QueryProtocolKind.AwsQuery
                ? XmlPayload.MoveToChild(reader, "Error")
                : XmlPayload.MoveToChild(reader, "Errors")
                    && XmlPayload.MoveToChild(reader, "Error");
        if (!found)
        {
            reader.Dispose();
            throw new InvalidOperationException(
                "Response body was missing its query error element."
            );
        }

        return reader;
    }

    private static string? ReadCode(ReadOnlyMemory<byte> content, QueryProtocolKind kind)
    {
        using var reader = OpenErrorElement(content, kind);
        var code = XmlPayload.MoveToChild(reader, "Code") ? XmlPayload.ReadText(reader) : null;
        XmlPayload.ReadToEnd(reader);
        return code;
    }

    private static T CreateEmptyOutput<T>(Schema<T> schema) =>
        schema.Resolved is IStructSchema<T> structure ? structure.BuildZeroValue() : default!;
}
