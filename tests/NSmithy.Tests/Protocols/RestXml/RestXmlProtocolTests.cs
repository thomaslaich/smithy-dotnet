using System.Net;
using System.Text;
using NSmithy.Http;
using NSmithy.Protocols.RestXml;
using Nsmithy.Tests.Restxml;
using Nsmithy.Tests.Restxml.Schemas;

namespace NSmithy.Tests.Protocols.RestXml;

public sealed class RestXmlProtocolTests
{
    [Theory]
    [InlineData("Message")]
    [InlineData("message")]
    public async Task ErrorReadsMessageRegardlessOfCase(string element)
    {
        var protocol = new RestXmlProtocol()
            .ForService(FixturesSchema.Schema)
            .ForClientOperation(GetHostedZoneSchema.Schema);

        var error = await protocol.DeserializeErrorAsync(
            new SmithyHttpClientResponse(
                HttpStatusCode.NotFound,
                null,
                Encoding.UTF8.GetBytes(
                    $"<ErrorResponse><Error><Code>NoSuchHostedZone</Code><{element}>No hosted zone found with ID: fake</{element}><Type>Sender</Type></Error><RequestId>1</RequestId></ErrorResponse>"
                ),
                new Dictionary<string, IReadOnlyList<string>>(StringComparer.OrdinalIgnoreCase),
                new Dictionary<string, IReadOnlyList<string>>(StringComparer.OrdinalIgnoreCase)
            )
        );

        Assert.Equal(
            "No hosted zone found with ID: fake",
            Assert.IsType<NoSuchHostedZone>(error).Message
        );
    }

    [Theory]
    // A wrapper without an <Error> holds the error itself.
    [InlineData(
        "<ErrorResponse><Code>NoSuchHostedZone</Code><Message>m</Message></ErrorResponse>",
        "m"
    )]
    // Whitespace-only text reads as empty in a wrapped error, and as is otherwise.
    [InlineData(
        "<ErrorResponse><Error><Code>NoSuchHostedZone</Code><Message>  </Message></Error></ErrorResponse>",
        ""
    )]
    [InlineData("<Error><Code>NoSuchHostedZone</Code><Message>  </Message></Error>", "  ")]
    public async Task ErrorReadsFromWhereverTheBodyHoldsIt(string body, string message)
    {
        var error = await Bind().DeserializeErrorAsync(Response(body));

        Assert.Equal(message, Assert.IsType<NoSuchHostedZone>(error).Message);
    }

    [Fact]
    public async Task ErrorRejectsATruncatedDocument()
    {
        await Assert.ThrowsAsync<System.Xml.XmlException>(async () =>
            await Bind()
                .DeserializeErrorAsync(
                    Response(
                        "<ErrorResponse><Error><Code>NoSuchHostedZone</Code><Message>m</Message></Error><RequestId>"
                    )
                )
        );
    }

    private static IClientOperationProtocol<GetHostedZoneInput, GetHostedZoneOutput> Bind() =>
        new RestXmlProtocol()
            .ForService(FixturesSchema.Schema)
            .ForClientOperation(GetHostedZoneSchema.Schema);

    private static SmithyHttpClientResponse Response(string body) =>
        new(
            HttpStatusCode.NotFound,
            null,
            Encoding.UTF8.GetBytes(body),
            new Dictionary<string, IReadOnlyList<string>>(StringComparer.OrdinalIgnoreCase),
            new Dictionary<string, IReadOnlyList<string>>(StringComparer.OrdinalIgnoreCase)
        );
}
