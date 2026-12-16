using System.Xml;
using NSmithy.Core.Serde;

namespace NSmithy.Codecs.Xml;

/// <summary>An XML codec that also reads a value from an element inside a larger document.</summary>
public interface IXmlCodec<T> : ICodec<T>
{
    /// <summary>
    /// Reads the element <paramref name="reader"/> is on and moves past it.
    /// </summary>
    T Deserialize(XmlReader reader);
}

/// <summary>
/// An XML projection codec that also reads members from an element inside a larger document.
/// </summary>
public interface IXmlProjectionCodec<T, TBuilder> : IProjectionCodec<T, TBuilder>
{
    /// <summary>
    /// Reads the members of the element <paramref name="reader"/> is on into
    /// <paramref name="builder"/> and moves past the element.
    /// </summary>
    void ReadInto(XmlReader reader, TBuilder builder);
}
