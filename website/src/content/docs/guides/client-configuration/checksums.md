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
client then sets that member to CRC32 before serializing the input, so a header
or query binding such as `x-amz-sdk-checksum-algorithm: CRC32` is sent too.

A checksum the input already supplies, such as S3's `ChecksumCRC32` or
`ChecksumSHA512`, is sent as it is, and nothing is computed, even for an
algorithm NSmithy cannot compute.

An operation with `requestChecksumRequired` but no `requestAlgorithmMember`
sends a `Content-MD5` header, unless the input supplies one. When an operation
also has `@httpChecksumRequired`, the AWS trait decides.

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

A call validates its response when its `requestValidationModeMember` (S3's
`ChecksumMode`) is `ENABLED`. If the response carries a checksum header for one
of the operation's `responseAlgorithms`, the client validates the body against
it and throws `AwsChecksumMismatchException` on a mismatch. A buffered body is
validated before it is deserialized; a streamed one, such as `GetObject`'s, by
the read that consumes it: the one that reaches its `Content-Length`, or its
end when the length is unknown. A body read only partly is not validated. A
multipart object's composite checksum (one ending in `-<parts>`) is skipped in
favor of the next header, and a malformed checksum is an error.

`ResponseChecksumValidation` decides whether the client enables the mode:

| Value | Behavior |
| --- | --- |
| `WhenSupported` (default) | sets the `requestValidationModeMember` to `ENABLED` unless the input sets it |
| `WhenRequired` | leaves it to the input; a call that does not enable it validates nothing |

The setting defaults to `AWS_RESPONSE_CHECKSUM_VALIDATION`, else the profile's
`response_checksum_validation`.

The outcome is recorded on the `attempt` activity (source `NSmithy.Client`)
of the response it checks, as `aws.response_checksum.algorithm` and `aws.response_checksum.status`
(`succeeded`, `failed`, or `skipped` for a composite checksum). A streamed body
is an `AwsChecksumValidatingStream`, whose `Algorithm` and `IsValidated` tell
whether it was validated once it is read; its activity tags are set then too,
which may be after that activity has ended.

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
var dynamoDb = new DynamoDB20120810Client(new DynamoDB20120810ClientConfig
{
    DisableResponseCrc32Validation = true,
});
```
