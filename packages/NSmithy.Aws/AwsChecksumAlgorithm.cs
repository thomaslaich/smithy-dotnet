namespace NSmithy.Aws;

/// <summary>A checksum algorithm of the AWS <c>httpChecksum</c> trait.</summary>
public enum AwsChecksumAlgorithm
{
    Crc32,
    Crc32C,
    Crc64Nvme,
    Sha1,
    Sha256,
}
