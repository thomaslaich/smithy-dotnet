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
}
