---
title: Checksums
description: Request and response checksums for AWS operations with the httpChecksum trait, and DynamoDB's x-amz-crc32 check.
---

:::note[C# only]
F# projects do not generate checksum support. See [F#](/smithy-dotnet/guides/fsharp/).
:::

Operations with the AWS
[`httpChecksum`](https://smithy.io/2.0/aws/aws-core.html#aws-protocols-httpchecksum-trait)
trait, such as S3's `PutObject` and `GetObject`, send and validate checksums the
way the AWS SDKs do. The runtime lives in `NSmithy.Aws`, which such a client
references.

## Request checksums

A request checksum is sent in an `x-amz-checksum-<algorithm>` header. The
algorithm is the one the input's `requestAlgorithmMember` selects (CRC32,
CRC32C, CRC64NVME, SHA1, or SHA256), or CRC32 when the input selects none; the
client then also sets that member's header, such as
`x-amz-sdk-checksum-algorithm: CRC32`. A checksum the input already supplies,
such as S3's `ChecksumCRC32`, is sent as it is.

`RequestChecksumCalculation` on the client configuration decides when:

| Value | Sends a checksum |
| --- | --- |
| `WhenSupported` (default) | for every operation with a `requestAlgorithmMember` or `requestChecksumRequired` |
| `WhenRequired` | only for `requestChecksumRequired` operations, or when the input selects an algorithm |

It defaults to `AWS_REQUEST_CHECKSUM_CALCULATION`, else the selected profile's
`request_checksum_calculation` in the shared config file (`when_supported` or
`when_required`).

:::caution[Streamed request bodies]
A checksum is computed over a buffered body only. A streamed body, such as
`PutObject`'s, is sent without one, as that takes an `aws-chunked` body with
the checksum in a trailer, which NSmithy does not send yet.
:::

## Response checksums

When a response to an operation with `responseAlgorithms` carries a checksum
header for one of them, the client validates the body against it and throws
`AwsChecksumMismatchException` on a mismatch. A buffered body is validated
before it is deserialized; a streamed one, such as `GetObject`'s, as the read
that reaches its end. A body read only partly is not validated. A multipart
object's composite checksum (one ending in `-<parts>`) is skipped, since it is
not a checksum of the body.

`ResponseChecksumValidation` decides whether the client asks for checksums:

| Value | Behavior |
| --- | --- |
| `WhenSupported` (default) | sets the `requestValidationModeMember` (S3's `x-amz-checksum-mode: ENABLED`) unless the input does |
| `WhenRequired` | leaves it to the input |

A checksum a response carries is validated either way; S3 sends one only when
asked. The setting defaults to `AWS_RESPONSE_CHECKSUM_VALIDATION`, else the
profile's `response_checksum_validation`.

```csharp
var s3 = new AmazonS3Client(new AmazonS3ClientConfig
{
    RequestChecksumCalculation = AwsRequestChecksumCalculation.WhenRequired,
    ResponseChecksumValidation = AwsResponseChecksumValidation.WhenRequired,
});
```

## DynamoDB's x-amz-crc32

DynamoDB sends the CRC32 of each response body in an `x-amz-crc32` header, and
the AWS SDKs check it. A DynamoDB client does the same, throwing
`AwsChecksumMismatchException` on a mismatch. The checksum covers the body as
sent, so a client whose `HttpClient` decompresses responses must turn it off:

```csharp
var dynamoDb = new DynamoDBClient(new DynamoDBClientConfig
{
    DisableResponseCrc32Validation = true,
});
```
