using System.Buffers.Binary;
using System.IO.Hashing;
using System.Net;
using System.Text;
using NSmithy.Aws;
using Nsmithy.Tests.Checksums;
using Nsmithy.Tests.Crc32;

namespace NSmithy.Tests.Aws;

public sealed class AwsChecksumTests
{
    private static readonly byte[] HelloWorld = "Hello world"u8.ToArray();

    // The AWS SDKs' flexible-checksum test vectors for "Hello world".
    [Theory]
    [InlineData(AwsChecksumAlgorithm.Crc32, "i9aeUg==")]
    [InlineData(AwsChecksumAlgorithm.Crc32C, "crUfeA==")]
    [InlineData(AwsChecksumAlgorithm.Crc64Nvme, "OOJZ0D8xKts=")]
    [InlineData(AwsChecksumAlgorithm.Sha1, "e1AsOh9IyGCa4hLN+2Od7jlnP14=")]
    [InlineData(AwsChecksumAlgorithm.Sha256, "ZOyIygCyaOW6GjVnihtTFtIS9PNmskdyMlNKiuyjfzw=")]
    public void ComputesTheAwsChecksumOfHelloWorld(AwsChecksumAlgorithm algorithm, string expected)
    {
        Assert.Equal(expected, AwsChecksums.ComputeBase64(algorithm, HelloWorld));
    }

    [Fact]
    public void ComputesTheCrcCheckValues()
    {
        var check = "123456789"u8;
        Span<byte> hash = stackalloc byte[8];

        AwsChecksums.Compute(AwsChecksumAlgorithm.Crc32C, check, hash);
        Assert.Equal(0xE3069283u, BinaryPrimitives.ReadUInt32BigEndian(hash));

        AwsChecksums.Compute(AwsChecksumAlgorithm.Crc64Nvme, check, hash);
        Assert.Equal(0xAE8B14860A799888ul, BinaryPrimitives.ReadUInt64BigEndian(hash));
    }

    [Theory]
    [InlineData(AwsChecksumAlgorithm.Crc32C)]
    [InlineData(AwsChecksumAlgorithm.Crc64Nvme)]
    public void TheSlicedCrcsMatchABitwiseReferenceAtEveryLength(AwsChecksumAlgorithm algorithm)
    {
        var data = new byte[67];
        new Random(42).NextBytes(data);
        Span<byte> hash = stackalloc byte[8];
        for (var length = 0; length <= data.Length; length++)
        {
            var slice = data.AsSpan(0, length);
            AwsChecksums.Compute(algorithm, slice, hash);
            if (algorithm == AwsChecksumAlgorithm.Crc32C)
            {
                Assert.Equal(BitwiseCrc32C(slice), BinaryPrimitives.ReadUInt32BigEndian(hash));
            }
            else
            {
                Assert.Equal(BitwiseCrc64Nvme(slice), BinaryPrimitives.ReadUInt64BigEndian(hash));
            }
        }
    }

    [Theory]
    [InlineData("crc32c", AwsChecksumAlgorithm.Crc32C)]
    [InlineData("CRC64NVME", AwsChecksumAlgorithm.Crc64Nvme)]
    [InlineData("Sha256", AwsChecksumAlgorithm.Sha256)]
    public void ParsesAlgorithmNamesIgnoringCase(string name, AwsChecksumAlgorithm expected)
    {
        Assert.True(AwsChecksums.TryParse(name, out var algorithm));
        Assert.Equal(expected, algorithm);
        Assert.False(AwsChecksums.TryParse("MD5", out _));
    }

    // ---------------- request checksums ----------------

    [Fact]
    public async Task SendsADefaultCrc32ChecksumWhenSupported()
    {
        var handler = new Handler();
        using var client = Objects(handler);

        await client.PutObjectAsync(new PutObjectInput(Key: "k", Content: "hello"));

        var body = handler.Requests[0].Body;
        Assert.Equal(Base64Crc32(body), handler.Requests[0].Header("x-amz-checksum-crc32"));
        Assert.Equal("CRC32", handler.Requests[0].Header("x-amz-sdk-checksum-algorithm"));
    }

    [Fact]
    public async Task ChecksumsTheBodyAUserInterceptorReplaced()
    {
        var handler = new Handler();
        var replaced = """{"Content":"replaced"}"""u8.ToArray();
        using var client = Objects(
            handler,
            config => config.Interceptors.Add(new ReplaceBodyInterceptor(replaced))
        );

        await client.PutObjectAsync(new PutObjectInput(Key: "k", Content: "hello"));

        Assert.Equal(replaced, handler.Requests[0].Body);
        Assert.Equal(Base64Crc32(replaced), handler.Requests[0].Header("x-amz-checksum-crc32"));
    }

    [Theory]
    [InlineData("CRC32C", "x-amz-checksum-crc32c")]
    [InlineData("CRC64NVME", "x-amz-checksum-crc64nvme")]
    [InlineData("SHA1", "x-amz-checksum-sha1")]
    [InlineData("SHA256", "x-amz-checksum-sha256")]
    public async Task SendsTheChecksumOfTheAlgorithmTheInputSelects(string name, string header)
    {
        var handler = new Handler();
        using var client = Objects(handler);

        await client.PutObjectAsync(
            new PutObjectInput(
                Key: "k",
                Content: "hello",
                ChecksumAlgorithm: ChecksumAlgorithm.FromValue(name)
            )
        );

        var request = handler.Requests[0];
        Assert.True(AwsChecksums.TryParse(name, out var algorithm));
        Assert.Equal(AwsChecksums.ComputeBase64(algorithm, request.Body), request.Header(header));
        Assert.Null(request.Header("x-amz-checksum-crc32"));
        Assert.Equal(name, request.Header("x-amz-sdk-checksum-algorithm"));
    }

    [Fact]
    public async Task AnUnsupportedAlgorithmFailsTheCall()
    {
        using var client = Objects(new Handler());

        var error = await Assert.ThrowsAsync<NotSupportedException>(() =>
            client.PutObjectAsync(
                new PutObjectInput(Key: "k", ChecksumAlgorithm: ChecksumAlgorithm.FromValue("MD5"))
            )
        );

        Assert.Contains("MD5", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task SendsNoOptionalChecksumWhenRequired()
    {
        var handler = new Handler();
        using var client = Objects(
            handler,
            config => config.RequestChecksumCalculation = AwsRequestChecksumCalculation.WhenRequired
        );

        await client.PutObjectAsync(new PutObjectInput(Key: "k", Content: "hello"));

        Assert.DoesNotContain(
            handler.Requests[0].Headers.Keys,
            key => key.StartsWith("x-amz-checksum-", StringComparison.OrdinalIgnoreCase)
        );
        Assert.Null(handler.Requests[0].Header("x-amz-sdk-checksum-algorithm"));
    }

    [Fact]
    public async Task SendsTheSelectedAlgorithmEvenWhenRequired()
    {
        var handler = new Handler();
        using var client = Objects(
            handler,
            config => config.RequestChecksumCalculation = AwsRequestChecksumCalculation.WhenRequired
        );

        await client.PutObjectAsync(
            new PutObjectInput(Key: "k", Content: "x", ChecksumAlgorithm: ChecksumAlgorithm.Crc32c)
        );

        Assert.NotNull(handler.Requests[0].Header("x-amz-checksum-crc32c"));
    }

    [Theory]
    [InlineData(AwsRequestChecksumCalculation.WhenSupported)]
    [InlineData(AwsRequestChecksumCalculation.WhenRequired)]
    public async Task ARequiredChecksumWithoutAnAlgorithmMemberIsContentMd5(
        AwsRequestChecksumCalculation calculation
    )
    {
        var handler = new Handler();
        using var client = Objects(
            handler,
            config => config.RequestChecksumCalculation = calculation
        );

        await client.PutRequiredAsync(new PutRequiredInput(Content: "hello"));

        var request = handler.Requests[0];
#pragma warning disable CA5351 // The trait requires MD5.
        var md5 = Convert.ToBase64String(System.Security.Cryptography.MD5.HashData(request.Body));
#pragma warning restore CA5351
        Assert.Equal(md5, request.Header("Content-MD5"));
        Assert.DoesNotContain(
            request.Headers.Keys,
            key => key.StartsWith("x-amz-checksum-", StringComparison.OrdinalIgnoreCase)
        );
    }

    [Fact]
    public async Task KeepsAContentMd5TheCallerSupplies()
    {
        var handler = new Handler();
        using var client = Objects(handler);

        await client.PutRequiredAsync(
            new PutRequiredInput(Content: "hello", ContentMD5: "1B2M2Y8AsgTpgAmY7PhCfg==")
        );

        Assert.Equal("1B2M2Y8AsgTpgAmY7PhCfg==", handler.Requests[0].Header("Content-MD5"));
    }

    [Fact]
    public async Task TheAwsTraitTakesPrecedenceOverHttpChecksumRequired()
    {
        var handler = new Handler();
        using var client = Objects(
            handler,
            config => config.RequestChecksumCalculation = AwsRequestChecksumCalculation.WhenRequired
        );

        await client.PutBothAsync(new PutBothInput(Content: "hello"));

        var request = handler.Requests[0];
        Assert.Equal(Base64Crc32(request.Body), request.Header("x-amz-checksum-crc32"));
        Assert.Equal("CRC32", request.Header("x-amz-sdk-checksum-algorithm"));
        Assert.Null(request.Header("Content-MD5"));
    }

    [Fact]
    public async Task DefaultsAnAlgorithmBoundToAQueryParameter()
    {
        var handler = new Handler();
        using var client = Objects(handler);

        await client.PutQueryAsync(new PutQueryInput(Content: "hello"));

        var request = handler.Requests[0];
        Assert.Contains("checksumAlgorithm=CRC32", request.Uri.Query, StringComparison.Ordinal);
        Assert.Equal(Base64Crc32(request.Body), request.Header("x-amz-checksum-crc32"));
    }

    [Fact]
    public async Task EnablesAChecksumModeBoundToAQueryParameter()
    {
        var handler = new Handler();
        using var client = Objects(handler);

        await client.GetQueryAsync(new GetQueryInput());

        Assert.Contains(
            "checksumMode=ENABLED",
            handler.Requests[0].Uri.Query,
            StringComparison.Ordinal
        );
    }

    [Fact]
    public async Task SendsADigestTheRuntimeCannotComputeAsSupplied()
    {
        var handler = new Handler();
        using var client = Objects(handler);
        var digest = Convert.ToBase64String(
            System.Security.Cryptography.SHA512.HashData("hello"u8)
        );

        await client.PutObjectAsync(
            new PutObjectInput(
                Key: "k",
                Content: "hello",
                ChecksumAlgorithm: ChecksumAlgorithm.Sha512,
                ChecksumSHA512: digest
            )
        );

        var request = handler.Requests[0];
        Assert.Equal(digest, request.Header("x-amz-checksum-sha512"));
        Assert.Equal("SHA512", request.Header("x-amz-sdk-checksum-algorithm"));
        Assert.Null(request.Header("x-amz-checksum-crc32"));
    }

    [Fact]
    public async Task SendsAStreamWithASuppliedDigestUnchanged()
    {
        var handler = new Handler();
        using var client = Objects(handler);
        var content = Encoding.UTF8.GetBytes("streamed");
        var digest = Convert.ToBase64String(System.Security.Cryptography.SHA512.HashData(content));

        await client.PutStreamAsync(
            new PutStreamInput(
                Key: "k",
                Body: new MemoryStream(content),
                ChecksumAlgorithm: ChecksumAlgorithm.Sha512,
                ChecksumSHA512: digest
            )
        );

        var request = handler.Requests[0];
        Assert.Equal(content, request.Body);
        Assert.Equal(digest, request.Header("x-amz-checksum-sha512"));
        Assert.Equal("SHA512", request.Header("x-amz-sdk-checksum-algorithm"));
    }

    [Fact]
    public async Task KeepsAChecksumTheCallerSupplies()
    {
        var handler = new Handler();
        using var client = Objects(handler);

        await client.PutObjectAsync(
            new PutObjectInput(Key: "k", Content: "hello", ChecksumCRC32: "AAAAAA==")
        );

        Assert.Equal(["AAAAAA=="], handler.Requests[0].Headers["x-amz-checksum-crc32"]);
        // The caller chose no algorithm, so the client announces none.
        Assert.Null(handler.Requests[0].Header("x-amz-sdk-checksum-algorithm"));
    }

    [Fact]
    public async Task SendsAStreamedBodyWithoutAChecksum()
    {
        var handler = new Handler();
        using var client = Objects(handler);
        var content = Encoding.UTF8.GetBytes("streamed");

        await client.PutStreamAsync(new PutStreamInput(Key: "k", Body: new MemoryStream(content)));

        var request = handler.Requests[0];
        Assert.Equal(content, request.Body);
        Assert.DoesNotContain(
            request.Headers.Keys,
            key => key.StartsWith("x-amz-checksum-", StringComparison.OrdinalIgnoreCase)
        );
        Assert.Null(request.Header("x-amz-sdk-checksum-algorithm"));
    }

    // ---------------- response checksums ----------------

    [Fact]
    public async Task EnablesTheChecksumModeWhenSupported()
    {
        var handler = new Handler();
        using var client = Objects(handler);

        await client.GetObjectAsync(new GetObjectInput(Key: "k"));

        Assert.Equal("ENABLED", handler.Requests[0].Header("x-amz-checksum-mode"));
    }

    [Fact]
    public async Task LeavesTheChecksumModeToTheInputWhenRequired()
    {
        var handler = new Handler();
        using var client = Objects(
            handler,
            config => config.ResponseChecksumValidation = AwsResponseChecksumValidation.WhenRequired
        );

        await client.GetObjectAsync(new GetObjectInput(Key: "k"));
        await client.GetObjectAsync(
            new GetObjectInput(Key: "k", ChecksumMode: ChecksumMode.Enabled)
        );

        Assert.Null(handler.Requests[0].Header("x-amz-checksum-mode"));
        Assert.Equal("ENABLED", handler.Requests[1].Header("x-amz-checksum-mode"));
    }

    [Theory]
    [InlineData(AwsChecksumAlgorithm.Crc32)]
    [InlineData(AwsChecksumAlgorithm.Crc32C)]
    [InlineData(AwsChecksumAlgorithm.Crc64Nvme)]
    [InlineData(AwsChecksumAlgorithm.Sha1)]
    [InlineData(AwsChecksumAlgorithm.Sha256)]
    public async Task AcceptsAResponseThatMatchesItsChecksum(AwsChecksumAlgorithm algorithm)
    {
        var body = """{"Content":"hello"}"""u8.ToArray();
        var handler = new Handler(
            body,
            (AwsChecksums.GetHeaderName(algorithm), AwsChecksums.ComputeBase64(algorithm, body))
        );
        using var client = Objects(handler);

        var output = await client.GetObjectAsync(new GetObjectInput(Key: "k"));

        Assert.Equal("hello", output.Content);
    }

    [Theory]
    [InlineData(AwsChecksumAlgorithm.Crc32)]
    [InlineData(AwsChecksumAlgorithm.Crc32C)]
    [InlineData(AwsChecksumAlgorithm.Crc64Nvme)]
    [InlineData(AwsChecksumAlgorithm.Sha1)]
    [InlineData(AwsChecksumAlgorithm.Sha256)]
    public async Task RejectsAResponseThatDoesNotMatchItsChecksum(AwsChecksumAlgorithm algorithm)
    {
        var body = """{"Content":"hello"}"""u8.ToArray();
        var header = AwsChecksums.GetHeaderName(algorithm);
        var handler = new Handler(
            body,
            (header, AwsChecksums.ComputeBase64(algorithm, HelloWorld))
        );
        using var client = Objects(handler);

        var error = await Assert.ThrowsAsync<AwsChecksumMismatchException>(() =>
            client.GetObjectAsync(new GetObjectInput(Key: "k"))
        );

        Assert.Equal(header, error.Header);
        Assert.Equal(AwsChecksums.ComputeBase64(algorithm, HelloWorld), error.Expected);
        Assert.Equal(AwsChecksums.ComputeBase64(algorithm, body), error.Actual);
    }

    [Fact]
    public async Task RejectsAChecksumThatIsNotOne()
    {
        var handler = new Handler("""{}"""u8.ToArray(), ("x-amz-checksum-crc32", "not base64"));
        using var client = Objects(handler);

        await Assert.ThrowsAsync<AwsChecksumMismatchException>(() =>
            client.GetObjectAsync(new GetObjectInput(Key: "k"))
        );
    }

    [Fact]
    public async Task SkipsAMultipartCompositeChecksum()
    {
        var handler = new Handler(
            """{"Content":"hello"}"""u8.ToArray(),
            ("x-amz-checksum-crc32", "AAAAAA==-3")
        );
        using var client = Objects(handler);

        var output = await client.GetObjectAsync(new GetObjectInput(Key: "k"));

        Assert.Equal("hello", output.Content);
    }

    [Fact]
    public async Task ValidatesTheFastestChecksumAResponseCarries()
    {
        var body = """{"Content":"hello"}"""u8.ToArray();
        var handler = new Handler(
            body,
            (
                "x-amz-checksum-sha256",
                AwsChecksums.ComputeBase64(AwsChecksumAlgorithm.Sha256, HelloWorld)
            ),
            ("x-amz-checksum-crc32c", AwsChecksums.ComputeBase64(AwsChecksumAlgorithm.Crc32C, body))
        );
        using var client = Objects(handler);

        var output = await client.GetObjectAsync(new GetObjectInput(Key: "k"));

        Assert.Equal("hello", output.Content);
    }

    [Fact]
    public async Task IgnoresAChecksumTheOperationDoesNotModel()
    {
        // GetStream's responseAlgorithms are CRC32 and SHA256 only.
        var handler = new Handler(HelloWorld, ("x-amz-checksum-crc32c", "AAAAAA=="));
        using var client = Objects(handler);

        var output = await client.GetStreamAsync(new GetStreamInput(Key: "k"));
        await using var body = output.Body;

        Assert.Equal(HelloWorld, await ReadAllAsync(body));
    }

    [Fact]
    public async Task ValidatesAStreamedResponseAtItsEnd()
    {
        var handler = new Handler(
            HelloWorld,
            (
                "x-amz-checksum-crc32",
                AwsChecksums.ComputeBase64(AwsChecksumAlgorithm.Crc32, HelloWorld)
            )
        );
        using var client = Objects(handler);

        var output = await client.GetStreamAsync(new GetStreamInput(Key: "k"));
        await using var body = output.Body;

        Assert.Equal(HelloWorld, await ReadAllAsync(body));
    }

    [Fact]
    public async Task RejectsAStreamedResponseThatDoesNotMatchItsChecksum()
    {
        var handler = new Handler(
            HelloWorld,
            ("x-amz-checksum-sha256", Convert.ToBase64String(new byte[32]))
        );
        using var client = Objects(handler);

        var output = await client.GetStreamAsync(new GetStreamInput(Key: "k"));
        await using var body = output.Body;

        var error = await Assert.ThrowsAsync<AwsChecksumMismatchException>(() =>
            ReadAllAsync(body)
        );
        Assert.Equal("x-amz-checksum-sha256", error.Header);
    }

    [Fact]
    public async Task RejectsAStreamedResponseReadSynchronously()
    {
        var handler = new Handler(HelloWorld, ("x-amz-checksum-crc32", "AAAAAA=="));
        using var client = Objects(handler);

        var output = await client.GetStreamAsync(new GetStreamInput(Key: "k"));
        using var body = output.Body;

        Assert.Throws<AwsChecksumMismatchException>(() => body.CopyTo(Stream.Null));
    }

    [Fact]
    public async Task ValidatesOnlyWhenTheInputEnablesTheModeWhenRequired()
    {
        var body = """{"Content":"hello"}"""u8.ToArray();
        var handler = new Handler(body, ("x-amz-checksum-crc32", "AAAAAA=="));
        using var client = Objects(
            handler,
            config => config.ResponseChecksumValidation = AwsResponseChecksumValidation.WhenRequired
        );

        var output = await client.GetObjectAsync(new GetObjectInput(Key: "k"));
        Assert.Equal("hello", output.Content);

        await Assert.ThrowsAsync<AwsChecksumMismatchException>(() =>
            client.GetObjectAsync(new GetObjectInput(Key: "k", ChecksumMode: ChecksumMode.Enabled))
        );
    }

    [Fact]
    public async Task ConcurrentCallsKeepTheirOwnValidationMode()
    {
        var handler = new Handler("""{}"""u8.ToArray(), ("x-amz-checksum-crc32", "AAAAAA=="));
        using var client = Objects(
            handler,
            config => config.ResponseChecksumValidation = AwsResponseChecksumValidation.WhenRequired
        );

        var calls = Enumerable
            .Range(0, 20)
            .Select(i =>
                (
                    Enabled: i % 2 == 0,
                    Call: client.GetObjectAsync(
                        new GetObjectInput(
                            Key: "k",
                            ChecksumMode: i % 2 == 0 ? ChecksumMode.Enabled : null
                        )
                    )
                )
            )
            .ToList();

        foreach (var (enabled, call) in calls)
        {
            if (enabled)
            {
                await Assert.ThrowsAsync<AwsChecksumMismatchException>(() => call);
            }
            else
            {
                await call;
            }
        }
    }

    [Fact]
    public async Task ACompositeChecksumDoesNotEndTheSearch()
    {
        var handler = new Handler(
            """{"Content":"hello"}"""u8.ToArray(),
            ("x-amz-checksum-crc32", "AAAAAA==-3"),
            ("x-amz-checksum-sha256", Convert.ToBase64String(new byte[32]))
        );
        using var client = Objects(handler);

        var error = await Assert.ThrowsAsync<AwsChecksumMismatchException>(() =>
            client.GetObjectAsync(new GetObjectInput(Key: "k"))
        );

        Assert.Equal("x-amz-checksum-sha256", error.Header);
    }

    [Theory]
    [InlineData("not-a-checksum")]
    [InlineData("AAAAAA==-")]
    [InlineData("AAAAAA==-3x")]
    public async Task RejectsAMalformedChecksum(string value)
    {
        var handler = new Handler("""{}"""u8.ToArray(), ("x-amz-checksum-crc32", value));
        using var client = Objects(handler);

        await Assert.ThrowsAsync<AwsChecksumMismatchException>(() =>
            client.GetObjectAsync(new GetObjectInput(Key: "k"))
        );
    }

    [Fact]
    public async Task ValidatesAStreamWhenItsDeclaredLengthIsReadAsync()
    {
        var handler = new Handler(HelloWorld, ("x-amz-checksum-crc32", "AAAAAA=="));
        using var client = Objects(handler);

        var output = await client.GetStreamAsync(new GetStreamInput(Key: "k"));
        await using var body = output.Body;

        var buffer = new byte[HelloWorld.Length];
        await Assert.ThrowsAsync<AwsChecksumMismatchException>(async () =>
            await body.ReadExactlyAsync(buffer)
        );
    }

    [Fact]
    public async Task ValidatesAStreamWhenItsDeclaredLengthIsReadSynchronously()
    {
        var handler = new Handler(HelloWorld, ("x-amz-checksum-crc32", "AAAAAA=="));
        using var client = Objects(handler);

        var output = await client.GetStreamAsync(new GetStreamInput(Key: "k"));
        using var body = output.Body;

        var buffer = new byte[HelloWorld.Length];
        Assert.Throws<AwsChecksumMismatchException>(() => body.ReadExactly(buffer));
    }

    [Fact]
    public async Task AStreamReadToItsDeclaredLengthReportsItsValidation()
    {
        var handler = new Handler(
            HelloWorld,
            (
                "x-amz-checksum-crc32",
                AwsChecksums.ComputeBase64(AwsChecksumAlgorithm.Crc32, HelloWorld)
            )
        );
        using var client = Objects(handler);

        var output = await client.GetStreamAsync(new GetStreamInput(Key: "k"));
        await using var body = output.Body;
        var validating = Assert.IsType<AwsChecksumValidatingStream>(body);
        Assert.False(validating.IsValidated);

        await body.ReadExactlyAsync(new byte[HelloWorld.Length]);

        Assert.True(validating.IsValidated);
        Assert.Equal(AwsChecksumAlgorithm.Crc32, validating.Algorithm);
    }

    [Theory]
    [InlineData("AAAAAA==", false)]
    [InlineData("AAAAAQ==", true)]
    public async Task ValidatesAnEmptyStreamedBodyRightAway(string checksum, bool mismatch)
    {
        var handler = new Handler([], ("x-amz-checksum-crc32", checksum));
        using var client = Objects(handler);

        if (mismatch)
        {
            await Assert.ThrowsAsync<AwsChecksumMismatchException>(() =>
                client.GetStreamAsync(new GetStreamInput(Key: "k"))
            );
        }
        else
        {
            var output = await client.GetStreamAsync(new GetStreamInput(Key: "k"));
            await output.Body.DisposeAsync();
        }
    }

    [Fact]
    public async Task RecordsTheValidationOnTheAttemptActivity()
    {
        var stopped = new List<System.Diagnostics.Activity>();
        using var listener = new System.Diagnostics.ActivityListener
        {
            ShouldListenTo = source =>
                source.Name == NSmithy.Client.SmithyClientTelemetry.ActivitySourceName,
            Sample = (
                ref System.Diagnostics.ActivityCreationOptions<System.Diagnostics.ActivityContext> _
            ) => System.Diagnostics.ActivitySamplingResult.AllDataAndRecorded,
            ActivityStopped = activity =>
            {
                lock (stopped)
                {
                    stopped.Add(activity);
                }
            },
        };
        System.Diagnostics.ActivitySource.AddActivityListener(listener);
        var body = """{"Content":"hello"}"""u8.ToArray();
        var handler = new Handler(
            body,
            ("x-amz-checksum-crc32c", AwsChecksums.ComputeBase64(AwsChecksumAlgorithm.Crc32C, body))
        );
        using var client = Objects(handler);

        await client.GetObjectAsync(new GetObjectInput(Key: "k"));

        System.Diagnostics.Activity attempt;
        lock (stopped)
        {
            attempt = stopped.Single(activity =>
                activity.OperationName == "attempt"
                && activity.Parent?.OperationName == "Objects.GetObject"
            );
        }
        Assert.Equal("CRC32C", attempt.GetTagItem("aws.response_checksum.algorithm"));
        Assert.Equal("succeeded", attempt.GetTagItem("aws.response_checksum.status"));
    }

    // ---------------- x-amz-crc32 ----------------

    [Fact]
    public async Task AcceptsAResponseThatMatchesItsCrc32()
    {
        var body = """{"TableNames":["a"]}"""u8.ToArray();
        var handler = new Handler(
            body,
            (
                "x-amz-crc32",
                Crc32.HashToUInt32(body).ToString(System.Globalization.CultureInfo.InvariantCulture)
            )
        );
        using var client = Tables(handler);

        var output = await client.ListTablesAsync(new ListTablesInput());

        Assert.Equal(["a"], output.TableNames);
    }

    [Fact]
    public async Task RejectsAResponseThatDoesNotMatchItsCrc32()
    {
        var body = """{"TableNames":["a"]}"""u8.ToArray();
        var handler = new Handler(body, ("x-amz-crc32", "12345"));
        using var client = Tables(handler);

        var error = await Assert.ThrowsAsync<AwsChecksumMismatchException>(() =>
            client.ListTablesAsync(new ListTablesInput())
        );

        Assert.Equal("x-amz-crc32", error.Header);
        Assert.Equal("12345", error.Expected);
        Assert.Equal(
            Crc32.HashToUInt32(body).ToString(System.Globalization.CultureInfo.InvariantCulture),
            error.Actual
        );
    }

    [Fact]
    public async Task Crc32ValidationCanBeDisabled()
    {
        var handler = new Handler("""{"TableNames":[]}"""u8.ToArray(), ("x-amz-crc32", "12345"));
        using var client = Tables(handler, disableCrc32: true);

        var output = await client.ListTablesAsync(new ListTablesInput());

        Assert.Empty(output.TableNames!);
    }

    [Fact]
    public async Task AResponseWithoutACrc32IsAccepted()
    {
        using var client = Tables(new Handler("""{}"""u8.ToArray()));

        await client.ListTablesAsync(new ListTablesInput());
    }

    // ---------------- settings ----------------

    [Fact]
    public void SettingsDefaultToWhenSupported()
    {
        var empty = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));

        Assert.Equal(
            AwsRequestChecksumCalculation.WhenSupported,
            AwsChecksumSettings.ResolveRequestChecksumCalculation(_ => null, empty)
        );
        Assert.Equal(
            AwsResponseChecksumValidation.WhenSupported,
            AwsChecksumSettings.ResolveResponseChecksumValidation(_ => null, empty)
        );
    }

    [Fact]
    public void TheEnvironmentOverridesTheSharedConfig()
    {
        var config = WriteConfig(
            "[default]\nrequest_checksum_calculation = when_supported\nresponse_checksum_validation = WHEN_REQUIRED\n"
        );
        try
        {
            Assert.Equal(
                AwsRequestChecksumCalculation.WhenRequired,
                AwsChecksumSettings.ResolveRequestChecksumCalculation(
                    name => name == "AWS_REQUEST_CHECKSUM_CALCULATION" ? "when_required" : null,
                    config
                )
            );
            Assert.Equal(
                AwsResponseChecksumValidation.WhenRequired,
                AwsChecksumSettings.ResolveResponseChecksumValidation(_ => null, config)
            );
        }
        finally
        {
            File.Delete(config);
        }
    }

    [Fact]
    public void AnInvalidSettingIsAnError()
    {
        var error = Assert.Throws<InvalidOperationException>(() =>
            AwsChecksumSettings.ResolveResponseChecksumValidation(_ => "sometimes")
        );

        Assert.Contains(
            "AWS_RESPONSE_CHECKSUM_VALIDATION",
            error.Message,
            StringComparison.Ordinal
        );
    }

    // ---------------- helpers ----------------

    private static ObjectsClient Objects(
        Handler handler,
        Action<ObjectsClientConfig>? configure = null
    )
    {
        var config = new ObjectsClientConfig
        {
            Endpoint = new Uri("https://objects.example.com"),
            RequestChecksumCalculation = AwsRequestChecksumCalculation.WhenSupported,
            ResponseChecksumValidation = AwsResponseChecksumValidation.WhenSupported,
        };
        configure?.Invoke(config);
        return new ObjectsClient(new HttpClient(handler), config);
    }

    private static TablesClient Tables(Handler handler, bool disableCrc32 = false) =>
        new(
            new HttpClient(handler),
            new TablesClientConfig
            {
                Endpoint = new Uri("https://dynamodb.example.com"),
                DisableResponseCrc32Validation = disableCrc32,
            }
        );

    // Config interceptors run before the service's on the request side, so the checksum covers
    // what this one sends.
    private sealed class ReplaceBodyInterceptor(byte[] body) : NSmithy.Client.IClientInterceptor
    {
        public ValueTask<NSmithy.Http.SmithyHttpRequest> OnBeforeRetryLoopAsync(
            NSmithy.Client.SmithyContext context,
            NSmithy.Http.SmithyHttpRequest request,
            CancellationToken cancellationToken = default
        )
        {
            request.Body = new NSmithy.Http.SmithyHttpBody.Bytes(body);
            return ValueTask.FromResult(request);
        }
    }

    private static string Base64Crc32(byte[] data) =>
        AwsChecksums.ComputeBase64(AwsChecksumAlgorithm.Crc32, data);

    private static async Task<byte[]> ReadAllAsync(Stream stream)
    {
        using var buffer = new MemoryStream();
        await stream.CopyToAsync(buffer);
        return buffer.ToArray();
    }

    private static string WriteConfig(string content)
    {
        var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        File.WriteAllText(path, content);
        return path;
    }

    private static uint BitwiseCrc32C(ReadOnlySpan<byte> data)
    {
        var crc = uint.MaxValue;
        foreach (var value in data)
        {
            crc ^= value;
            for (var bit = 0; bit < 8; bit++)
            {
                crc = (crc & 1) != 0 ? (crc >> 1) ^ 0x82F63B78u : crc >> 1;
            }
        }

        return ~crc;
    }

    private static ulong BitwiseCrc64Nvme(ReadOnlySpan<byte> data)
    {
        var crc = ulong.MaxValue;
        foreach (var value in data)
        {
            crc ^= value;
            for (var bit = 0; bit < 8; bit++)
            {
                crc = (crc & 1) != 0 ? (crc >> 1) ^ 0x9A6C9329AC4BC9B5ul : crc >> 1;
            }
        }

        return ~crc;
    }

    private sealed record SentRequest(Uri Uri, Dictionary<string, string[]> Headers, byte[] Body)
    {
        public string? Header(string name) =>
            Headers.TryGetValue(name, out var values) ? string.Join(",", values) : null;
    }

    /// <summary>Records each request and answers 200 with a fixed body and headers.</summary>
    private sealed class Handler(byte[]? body = null, params (string Name, string Value)[] headers)
        : HttpMessageHandler
    {
        public List<SentRequest> Requests { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken
        )
        {
            var sent = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase);
            foreach (var header in request.Headers)
            {
                sent[header.Key] = [.. header.Value];
            }

            var content = Array.Empty<byte>();
            if (request.Content is not null)
            {
                foreach (var header in request.Content.Headers)
                {
                    sent[header.Key] = [.. header.Value];
                }

                content = await request.Content.ReadAsByteArrayAsync(cancellationToken);
            }

            Requests.Add(new SentRequest(request.RequestUri!, sent, content));
            var response = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(body ?? """{}"""u8.ToArray()),
            };
            foreach (var (name, value) in headers)
            {
                response.Headers.TryAddWithoutValidation(name, value);
            }

            return response;
        }
    }
}
