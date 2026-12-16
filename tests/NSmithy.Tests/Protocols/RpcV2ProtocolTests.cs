using NSmithy.Codecs.Json;
using NSmithy.Core;
using NSmithy.Core.Serde;
using NSmithy.Protocols.RpcV2;
using Nsmithy.Tests.Grpc.Schemas;
using Cbor = Nsmithy.Tests.Rpcv2cbor.Schemas;

namespace NSmithy.Tests.Protocols;

public sealed class RpcV2ProtocolTests
{
    private static readonly ServiceSchema Service = Schemas.Service(
        ShapeId.Parse("example#Service"),
        "1",
        errors:
        [
            Schemas.OperationError(
                ThrottlingErrorSchema.Schema.Id,
                ThrottlingErrorSchema.Schema,
                429
            ),
        ]
    );

    [Fact]
    public void ClientAndServerOperationsAreSeparate()
    {
        var service = new RecordingProtocol(new RecordingCodecs()).ForService(Service);

        service.AssertSeparateSides(Cbor.WatchSchema.Schema);
        service.AssertSeparateSides(Cbor.ChatSchema.Schema);
    }

    // Only a written error carries a discriminator, so it tells the error codecs apart.
    [Fact]
    public void EachSideCompilesOnlyItsOwnErrorCodecs()
    {
        var client = new RecordingCodecs();
        new RecordingProtocol(client).ForService(Service).ForClientOperation(SayHelloSchema.Schema);
        var server = new RecordingCodecs();
        new RecordingProtocol(server).ForService(Service).ForServerOperation(SayHelloSchema.Schema);

        // The operation's own error and the service's.
        Assert.Equal(2, client.ErrorOptions.Count);
        Assert.All(client.ErrorOptions, options => Assert.Null(options?.Discriminator));
        Assert.Equal(2, server.ErrorOptions.Count);
        Assert.All(server.ErrorOptions, options => Assert.NotNull(options?.Discriminator));
    }

    private sealed class RecordingProtocol(IProjectionCodecFactory codecs)
        : RpcV2Protocol(codecs, "application/json", "rpc-v2-test", "rpcv2Test")
    {
        protected override byte[] EmptyStructure { get; } = "{}"u8.ToArray();

        protected override string? ReadErrorType(ReadOnlyMemory<byte> content) => null;
    }

    private sealed class RecordingCodecs : IProjectionCodecFactory
    {
        public List<CodecFactoryOptions?> ErrorOptions { get; } = [];

        public ICodec<T> FromSchema<T>(Schema<T> schema, CodecFactoryOptions? options = null)
        {
            if (typeof(Exception).IsAssignableFrom(typeof(T)))
            {
                ErrorOptions.Add(options);
            }

            return JsonCodecFactory.Default.FromSchema(schema, options);
        }

        public IProjectionCodec<T, TBuilder> FromProjection<T, TBuilder>(
            StructProjection<T, TBuilder> projection,
            CodecFactoryOptions? options = null
        ) => JsonCodecFactory.Default.FromProjection(projection, options);
    }
}
