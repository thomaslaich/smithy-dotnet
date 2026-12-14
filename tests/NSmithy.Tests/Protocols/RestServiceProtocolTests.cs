using System.Collections.Concurrent;
using NSmithy.Codecs.Json;
using NSmithy.Core.Serde;
using NSmithy.Protocols.Rest;
using Nsmithy.Tests.Rest.Schemas;

namespace NSmithy.Tests.Protocols;

public sealed class RestServiceProtocolTests
{
    [Fact]
    public void ConcurrentOperationBindsShareOneBodyFormatPerReadMode()
    {
        var modes = new ConcurrentQueue<WireReadMode>();
        var dialect = new RestDialect
        {
            BodyFormat = (_, mode) =>
            {
                modes.Enqueue(mode);
                return new BodyCodecs(mode);
            },
            ReadErrorType = _ => null,
            WritesStringPayloadsAsText = true,
            ErrorTypeHeader = "X-Error-Type",
        };
        var service = new RestServiceProtocol(FixturesSchema.Schema, dialect);

        Parallel.For(0, 16, _ => service.ForServerOperation(GetQuotaSchema.Schema));
        Assert.Equal([WireReadMode.Strict], modes);
        Parallel.For(0, 16, _ => service.ForClientOperation(GetQuotaSchema.Schema));
        Assert.Equal([WireReadMode.Strict, WireReadMode.Lenient], modes);
    }

    private sealed class BodyCodecs(WireReadMode mode) : IRestBodyCodecFactory
    {
        public string ContentType => "application/json";
        public string BlobContentType => "application/octet-stream";

        public IProjectionCodec<T, TBuilder> FromProjection<T, TBuilder>(
            StructProjection<T, TBuilder> projection,
            CodecFactoryOptions? options = null
        )
        {
            var effective = (options ?? CodecFactoryOptions.Default) with
            {
                ReadMode = options?.ReadMode ?? mode,
            };
            Assert.Equal(mode, effective.ReadMode);
            return JsonCodecFactory.Default.FromProjection(projection, effective);
        }

        public ICodec<T> FromSchema<T>(Schema<T> schema, CodecFactoryOptions? options = null) =>
            JsonCodecFactory.Default.FromSchema(schema, options);
    }
}
