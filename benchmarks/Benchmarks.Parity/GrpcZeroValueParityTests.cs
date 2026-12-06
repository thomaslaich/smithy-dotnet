using System.Buffers.Binary;
using Bench.Hosting;
using Google.Protobuf;
using Microsoft.Extensions.DependencyInjection;
using Nsmithy.Bench.Grpc;

namespace Bench.Parity;

/// <summary>
/// proto3 leaves a zero value off the wire, so Google.Protobuf sends a required string set to
/// <c>""</c> as no field. NSmithy reads it as the empty string in both directions.
/// </summary>
public sealed class GrpcZeroValueParityTests
{
    private const string GetItemPath = "/nsmithy.bench.grpc.GrpcBenchmarkService/GetItem";

    [Fact]
    public async Task NSmithyServerReadsAnEmptyRequiredStringFromGoogleProtobuf()
    {
        var scenario = new GrpcBenchScenario(
            "get-item-empty-id",
            GetItemPath,
            Frame(new Bench.GrpcNet.GetItemInput { Id = "" }),
            []
        );
        using var server = GrpcBenchServer.Start(
            GrpcBenchStacks.NSmithy,
            services => services.AddGrpcBenchmarkServiceHandler<EchoIdHandler>(),
            endpoints => endpoints.MapGrpcBenchmarkService()
        );
        using var request = scenario.CreateRequest();

        using var response = await server.Client.SendAsync(request);

        var body = await response.Content.ReadAsByteArrayAsync();
        Assert.Equal("0", response.TrailingHeaders.GetValues("grpc-status").Single());
        var output = Bench.GrpcNet.GetItemOutput.Parser.ParseFrom(body.AsSpan(5));
        Assert.Equal(EchoIdHandler.Marker, output.Item.Name);
        Assert.Equal("", output.Item.Id);
    }

    [Fact]
    public async Task NSmithyClientReadsAnEmptyRequiredStringFromGoogleProtobuf()
    {
        var item = new Bench.GrpcNet.Item { Id = "item-0", Name = "" };
        var scenario = new GrpcBenchScenario(
            "get-item-empty-name",
            GetItemPath,
            [],
            Frame(new Bench.GrpcNet.GetItemOutput { Item = item })
        );
        using var handler = new GrpcCannedResponseHandler(scenario);
        using var httpClient = new HttpClient(handler)
        {
            BaseAddress = new Uri("http://localhost/"),
        };
        using var client = new GrpcBenchmarkServiceClient(httpClient);

        var output = await client.GetItemAsync(new GetItemInput("item-0"));

        Assert.Equal("item-0", output.Item.Id);
        Assert.Equal("", output.Item.Name);
        Assert.Equal(0, output.Item.PriceCents);
        Assert.False(output.Item.InStock);
        Assert.Empty(output.Item.Tags);
    }

    private static byte[] Frame(IMessage message)
    {
        var payload = message.ToByteArray();
        var frame = new byte[payload.Length + 5];
        BinaryPrimitives.WriteInt32BigEndian(frame.AsSpan(1, 4), payload.Length);
        payload.CopyTo(frame, 5);
        return frame;
    }

    // Echoes the id NSmithy read, so the test sees it through a Google.Protobuf response.
    private sealed class EchoIdHandler : IGrpcBenchmarkServiceHandler
    {
        public const string Marker = "echo";

        public Task<GetItemOutput> GetItemAsync(
            GetItemInput input,
            CancellationToken cancellationToken = default
        ) =>
            Task.FromResult(
                new GetItemOutput(
                    new Item(Id: input.Id, InStock: false, Name: Marker, PriceCents: 0, Tags: [])
                )
            );

        public Task<ListItemsOutput> ListItemsAsync(
            ListItemsInput input,
            CancellationToken cancellationToken = default
        ) => throw new NotSupportedException();
    }
}
