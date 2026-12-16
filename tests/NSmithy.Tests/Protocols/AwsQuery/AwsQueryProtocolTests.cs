using System.Net;
using System.Text;
using NSmithy.Http;
using NSmithy.Protocols.AwsQuery;
using Nsmithy.Tests.Awsquery;
using Nsmithy.Tests.Awsquery.Schemas;

namespace NSmithy.Tests.Protocols.AwsQuery;

public sealed class AwsQueryProtocolTests
{
    [Fact]
    public void AwsQuerySerializesOfficialFormLayout()
    {
        var protocol = ClientProtocol<AwsQueryProtocol>();
        var input = new SendGreetingInput(
            Text: "hello world",
            When: DateTimeOffset.Parse("2015-01-25T08:00:00Z"),
            Items: ["a", "b"],
            FlatItems: ["c", "d"],
            Tags: new Dictionary<string, string> { ["first"] = "1", ["second"] = "2" },
            Nested: new Nested("inside")
        );

        var request = protocol.SerializeRequest(input);

        Assert.Equal(HttpMethod.Post, request.Method);
        Assert.Equal("/", request.RequestUri);
        Assert.Equal("application/x-www-form-urlencoded", request.ContentType);
        Assert.Equal("text/xml", request.Headers["Accept"].Single());
        Assert.Equal(
            "Action=SendGreeting&Version=2020-01-08&Text=hello%20world&When=2015-01-25T08%3A00%3A00Z&Items.member.1=a&Items.member.2=b&FlatItems.1=c&FlatItems.2=d&Tags.entry.1.key=first&Tags.entry.1.value=1&Tags.entry.2.key=second&Tags.entry.2.value=2&Nested.Value=inside",
            BodyText(request)
        );
    }

    [Fact]
    public void Ec2QueryUppercasesNamesAndAlwaysFlattensLists()
    {
        var protocol = ClientProtocol<Ec2QueryProtocol>();
        var input = new SendGreetingInput(
            Text: "hello",
            Items: ["a", "b"],
            Nested: new Nested("v")
        );

        var request = protocol.SerializeRequest(input);

        Assert.Equal(
            "Action=SendGreeting&Version=2020-01-08&Text=hello&Items.1=a&Items.2=b&Nested.Value=v",
            BodyText(request)
        );
    }

    [Fact]
    public async Task AwsQueryDeserializesTheResultWrapper()
    {
        var protocol = ClientProtocol<AwsQueryProtocol>();
        var response = Response(
            HttpStatusCode.OK,
            """
            <SendGreetingResponse xmlns="https://example.com/">
              <SendGreetingResult><Greeting>Hello</Greeting></SendGreetingResult>
              <ResponseMetadata><RequestId>abc</RequestId></ResponseMetadata>
            </SendGreetingResponse>
            """
        );

        var output = await protocol.DeserializeResponseAsync(response);

        Assert.Equal("Hello", output.Greeting);
    }

    [Fact]
    public async Task Ec2QueryDeserializesTheResponseRootWithoutAResultWrapper()
    {
        var protocol = ClientProtocol<Ec2QueryProtocol>();
        var response = Response(
            HttpStatusCode.OK,
            """
            <SendGreetingResponse xmlns="https://example.com/">
              <Greeting>Hello</Greeting><requestId>abc</requestId>
            </SendGreetingResponse>
            """
        );

        var output = await protocol.DeserializeResponseAsync(response);

        Assert.Equal("Hello", output.Greeting);
    }

    [Fact]
    public async Task QueryProtocolsDeserializeTheirDistinctErrorEnvelopes()
    {
        var awsProtocol = ClientProtocol<AwsQueryProtocol>();
        var ec2Protocol = ClientProtocol<Ec2QueryProtocol>();

        var awsError = await awsProtocol.ReadModeledErrorAsync(
            Response(
                HttpStatusCode.BadRequest,
                "<ErrorResponse><Error><Code>GreetingError</Code><Message>bad</Message><Detail>aws</Detail></Error></ErrorResponse>"
            )
        );
        var ec2Error = await ec2Protocol.ReadModeledErrorAsync(
            Response(
                HttpStatusCode.BadRequest,
                "<Response><Errors><Error><Code>GreetingError</Code><Message>bad</Message><Detail>ec2</Detail></Error></Errors></Response>"
            )
        );

        Assert.Equal("aws", Assert.IsType<GreetingError>(awsError).Detail);
        Assert.Equal("ec2", Assert.IsType<GreetingError>(ec2Error).Detail);
    }

    [Fact]
    public async Task AwsQueryErrorReadsMessageRegardlessOfCase()
    {
        var error = await ClientProtocol<AwsQueryProtocol>()
            .ReadModeledErrorAsync(
                Response(
                    HttpStatusCode.NotFound,
                    "<ErrorResponse xmlns=\"https://iam.amazonaws.com/doc/2010-05-08/\"><Error><Code>NoSuchEntity</Code><Message>The user with name fake-user cannot be found.</Message><Type>Sender</Type></Error><RequestId>1</RequestId></ErrorResponse>"
                )
            );

        Assert.Equal(
            "The user with name fake-user cannot be found.",
            Assert.IsType<NoSuchEntity>(error).Message
        );
    }

    [Fact]
    public async Task Ec2QueryErrorReadsMessageRegardlessOfCase()
    {
        var error = await ClientProtocol<Ec2QueryProtocol>()
            .ReadModeledErrorAsync(
                Response(
                    HttpStatusCode.NotFound,
                    "<Response><Errors><Error><Code>NoSuchEntity</Code><Message>missing</Message></Error></Errors><RequestID>1</RequestID></Response>"
                )
            );

        Assert.Equal("missing", Assert.IsType<NoSuchEntity>(error).Message);
    }

    [Theory]
    [InlineData("ErrorText")]
    [InlineData("errortext")]
    public async Task ErrorMessageHonorsXmlName(string element)
    {
        var error = await ClientProtocol<AwsQueryProtocol>()
            .ReadModeledErrorAsync(
                Response(
                    HttpStatusCode.BadRequest,
                    $"<ErrorResponse><Error><Code>RenamedMessageError</Code><Message>wrong</Message><{element}>right</{element}></Error></ErrorResponse>"
                )
            );

        Assert.Equal("right", Assert.IsType<RenamedMessageError>(error).Message);
    }

    [Fact]
    public async Task ErrorMessageSkipsElementsOfOtherMembers()
    {
        var error = await ClientProtocol<AwsQueryProtocol>()
            .ReadModeledErrorAsync(
                Response(
                    HttpStatusCode.BadRequest,
                    "<ErrorResponse><Error><Code>RenamedMessageError</Code><ERRORTEXT>diagnostic only</ERRORTEXT><errortext>actual message</errortext></Error></ErrorResponse>"
                )
            );

        var renamed = Assert.IsType<RenamedMessageError>(error);
        Assert.Equal("actual message", renamed.Message);
        Assert.Equal("diagnostic only", renamed.Diagnostic);
    }

    [Fact]
    public async Task AwsQueryReadsAMissingResultAsEmpty()
    {
        var output = await ClientProtocol<AwsQueryProtocol>()
            .DeserializeResponseAsync(
                Response(HttpStatusCode.OK, "<SendGreetingResponse><Other/></SendGreetingResponse>")
            );

        Assert.Null(output.Greeting);
    }

    [Fact]
    public async Task QueryResultReadsWhitespaceOnlyTextAsEmpty()
    {
        var output = await ClientProtocol<AwsQueryProtocol>()
            .DeserializeResponseAsync(
                Response(
                    HttpStatusCode.OK,
                    "<SendGreetingResponse><SendGreetingResult><Greeting>  </Greeting></SendGreetingResult></SendGreetingResponse>"
                )
            );

        Assert.Equal("", output.Greeting);
    }

    [Fact]
    public async Task QueryRejectsATruncatedDocument()
    {
        await Assert.ThrowsAsync<System.Xml.XmlException>(async () =>
            await ClientProtocol<AwsQueryProtocol>()
                .DeserializeResponseAsync(
                    Response(
                        HttpStatusCode.OK,
                        "<SendGreetingResponse><SendGreetingResult><Greeting>Hi</Greeting></SendGreetingResult><ResponseMetadata>"
                    )
                )
        );
        await Assert.ThrowsAsync<System.Xml.XmlException>(async () =>
            await ClientProtocol<AwsQueryProtocol>()
                .ReadModeledErrorAsync(
                    Response(
                        HttpStatusCode.BadRequest,
                        "<ErrorResponse><Error><Code>GreetingError</Code></Error><RequestId>"
                    )
                )
        );
    }

    [Theory]
    [InlineData(false, "<ErrorResponse><RequestId>1</RequestId></ErrorResponse>")]
    [InlineData(true, "<Response><Error><Code>GreetingError</Code></Error></Response>")]
    public async Task QueryRejectsAnErrorWithoutItsErrorElement(bool ec2, string body)
    {
        var protocol = ec2
            ? ClientProtocol<Ec2QueryProtocol>()
            : ClientProtocol<AwsQueryProtocol>();

        await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await protocol.ReadModeledErrorAsync(Response(HttpStatusCode.BadRequest, body))
        );
    }

    private static IClientOperationProtocol<
        SendGreetingInput,
        SendGreetingOutput
    > ClientProtocol<TProtocol>()
        where TProtocol : IProtocol, new() =>
        new TProtocol()
            .ForService(FixturesSchema.Schema)
            .ForClientOperation(SendGreetingSchema.Schema);

    private static string BodyText(SmithyHttpRequest request) =>
        Encoding.UTF8.GetString(Assert.IsType<SmithyHttpBody.Bytes>(request.Body).Content.Span);

    private static SmithyHttpClientResponse Response(HttpStatusCode code, string body) =>
        new(
            code,
            null,
            Encoding.UTF8.GetBytes(body),
            new Dictionary<string, IReadOnlyList<string>>(StringComparer.OrdinalIgnoreCase),
            new Dictionary<string, IReadOnlyList<string>>(StringComparer.OrdinalIgnoreCase)
        );
}
