$version: "2"

namespace nsmithy.tests.checksums

use aws.protocols#httpChecksum
use aws.protocols#restJson1

/// Operations with the httpChecksum trait, shaped like S3's.
@restJson1
service Objects {
    version: "2024-01-01"
    operations: [PutObject, PutRequired, PutStream, GetObject, GetStream]
}

@idempotent
@http(method: "PUT", uri: "/objects/{Key}")
@httpChecksum(requestAlgorithmMember: "ChecksumAlgorithm")
operation PutObject {
    input := {
        @required
        @httpLabel
        Key: String

        @httpHeader("x-amz-sdk-checksum-algorithm")
        ChecksumAlgorithm: ChecksumAlgorithm

        @httpHeader("x-amz-checksum-crc32")
        ChecksumCRC32: String

        Content: String
    }
}

@http(method: "POST", uri: "/required")
@httpChecksum(requestChecksumRequired: true)
operation PutRequired {
    input := {
        Content: String
    }
}

@idempotent
@http(method: "PUT", uri: "/streams/{Key}")
@httpChecksum(requestAlgorithmMember: "ChecksumAlgorithm")
operation PutStream {
    input := {
        @required
        @httpLabel
        Key: String

        @httpHeader("x-amz-sdk-checksum-algorithm")
        ChecksumAlgorithm: ChecksumAlgorithm

        @required
        @httpPayload
        Body: StreamingBlob
    }
}

@readonly
@http(method: "GET", uri: "/objects/{Key}")
@httpChecksum(
    requestValidationModeMember: "ChecksumMode"
    responseAlgorithms: ["CRC32", "CRC32C", "CRC64NVME", "SHA1", "SHA256"]
)
operation GetObject {
    input := {
        @required
        @httpLabel
        Key: String

        @httpHeader("x-amz-checksum-mode")
        ChecksumMode: ChecksumMode
    }

    output := {
        Content: String
    }
}

@readonly
@http(method: "GET", uri: "/streams/{Key}")
@httpChecksum(requestValidationModeMember: "ChecksumMode", responseAlgorithms: ["CRC32", "SHA256"])
operation GetStream {
    input := {
        @required
        @httpLabel
        Key: String

        @httpHeader("x-amz-checksum-mode")
        ChecksumMode: ChecksumMode
    }

    output := {
        @required
        @httpPayload
        Body: StreamingBlob
    }
}

@streaming
blob StreamingBlob

enum ChecksumAlgorithm {
    CRC32
    CRC32C
    CRC64NVME
    SHA1
    SHA256
}

enum ChecksumMode {
    ENABLED
}
