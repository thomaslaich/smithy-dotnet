using System.Text;
using System.Xml.Linq;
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
        private readonly ICodec<TOutput> responseCodec;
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
                response =>
                    response.Content.Length == 0
                        ? null
                        : Child(ExtractErrorElement(response.Content, kind), "Code")?.Value,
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

            var payload = ExtractResultPayload(response.Content, action, kind);
            if (payload.Length == 0)
            {
                return ValueTask.FromResult(CreateEmptyOutput(outputSchema));
            }
            return ValueTask.FromResult(responseCodec.Deserialize(payload));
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
                    codec.Deserialize(ElementBytes(ExtractErrorElement(response.Content, kind)));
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

    private static byte[] ExtractResultPayload(
        ReadOnlyMemory<byte> content,
        string operationName,
        QueryProtocolKind kind
    )
    {
        var root = XElement.Parse(Encoding.UTF8.GetString(content.Span));
        if (kind == QueryProtocolKind.Ec2Query)
        {
            return ElementBytes(root);
        }

        var result = Child(root, operationName + "Result");
        return result is null ? [] : ElementBytes(result);
    }

    private static XElement ExtractErrorElement(
        ReadOnlyMemory<byte> content,
        QueryProtocolKind kind
    )
    {
        var root = XElement.Parse(Encoding.UTF8.GetString(content.Span));
        var error =
            kind == QueryProtocolKind.AwsQuery
                ? Child(root, "Error")
                : Child(Child(root, "Errors"), "Error");
        return error
            ?? throw new InvalidOperationException(
                "Response body was missing its query error element."
            );
    }

    private static XElement? Child(XElement? parent, string localName) =>
        parent
            ?.Elements()
            .FirstOrDefault(element =>
                string.Equals(element.Name.LocalName, localName, StringComparison.Ordinal)
            );

    private static byte[] ElementBytes(XElement element) =>
        Encoding.UTF8.GetBytes(element.ToString(SaveOptions.DisableFormatting));

    private static T CreateEmptyOutput<T>(Schema<T> schema) =>
        schema.Resolved is IStructSchema<T> structure ? structure.BuildZeroValue() : default!;
}
