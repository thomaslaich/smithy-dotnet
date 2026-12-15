namespace NSmithy.Protocols.Rest;

/// <summary>
/// A <see cref="RestDialect"/> resolved for one call side: the dialect with the body codecs that
/// read by that side's rules. Built once per side and service, and passed down as one value to
/// everything that compiles a plan or an error.
/// </summary>
internal sealed class RestBodyFormat(RestDialect dialect, IRestBodyCodecFactory codecs)
{
    public RestDialect Dialect { get; } = dialect;

    public IRestBodyCodecFactory Codecs { get; } = codecs;

    public bool StringPayloadsAsText => Dialect.WritesStringPayloadsAsText;
}
