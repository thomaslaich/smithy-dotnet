using System.Runtime.InteropServices;
using System.Text;
using System.Xml;

namespace NSmithy.Codecs.Xml;

/// <summary>
/// Forward-only reading of an XML payload in place, for protocols that find the element a codec
/// reads inside a larger document.
/// </summary>
public static class XmlPayload
{
    private static readonly XmlReaderSettings PreserveWhitespace = Settings(
        ignoreWhitespace: false
    );
    private static readonly XmlReaderSettings IgnoreWhitespace = Settings(ignoreWhitespace: true);

    /// <summary>
    /// Opens a reader over <paramref name="payload"/>. Array-backed memory is read in place. With
    /// <paramref name="ignoreWhitespace"/>, text that is only whitespace is not read, so an element
    /// holding only whitespace reads as empty.
    /// </summary>
    public static XmlReader CreateReader(
        ReadOnlyMemory<byte> payload,
        bool ignoreWhitespace = false
    )
    {
        var stream = MemoryMarshal.TryGetArray(payload, out var segment)
            ? new MemoryStream(segment.Array!, segment.Offset, segment.Count, writable: false)
            : new MemoryStream(payload.ToArray(), writable: false);
        return XmlReader.Create(stream, ignoreWhitespace ? IgnoreWhitespace : PreserveWhitespace);
    }

    /// <summary>
    /// Moves from the element <paramref name="reader"/> is on to its first child element named
    /// <paramref name="localName"/> in any namespace. False when there is none, with the reader
    /// past the element.
    /// </summary>
    public static bool MoveToChild(XmlReader reader, string localName)
    {
        XmlWire.MoveToElement(reader);
        if (reader.IsEmptyElement)
        {
            reader.Read();
            return false;
        }

        reader.Read();
        while (AtChild(reader))
        {
            if (string.Equals(reader.LocalName, localName, StringComparison.Ordinal))
            {
                return true;
            }

            reader.Skip();
        }

        reader.Read();
        return false;
    }

    // Skip mixed text between children, leaving the closing tag for the caller.
    internal static bool AtChild(XmlReader reader)
    {
        while (reader.NodeType is not (XmlNodeType.Element or XmlNodeType.EndElement))
        {
            if (!reader.Read())
            {
                throw new XmlException("Unexpected end of XML element.");
            }
        }

        return reader.NodeType == XmlNodeType.Element;
    }

    /// <summary>
    /// Reads the rest of the document, which must be well formed: an <see cref="XmlException"/>
    /// otherwise.
    /// </summary>
    public static void ReadToEnd(XmlReader reader)
    {
        ArgumentNullException.ThrowIfNull(reader);
        while (reader.Read()) { }
    }

    /// <summary>
    /// Reads the text of the element <paramref name="reader"/> is on, its descendants' included,
    /// and moves past the element.
    /// </summary>
    public static string ReadText(XmlReader reader)
    {
        XmlWire.MoveToElement(reader);
        if (reader.IsEmptyElement)
        {
            reader.Read();
            return string.Empty;
        }

        var depth = reader.Depth;
        string? first = null;
        StringBuilder? builder = null;
        while (reader.Read())
        {
            if (reader.NodeType == XmlNodeType.EndElement && reader.Depth == depth)
            {
                reader.Read();
                return builder?.ToString() ?? first ?? string.Empty;
            }

            if (
                reader.NodeType
                is XmlNodeType.Text
                    or XmlNodeType.CDATA
                    or XmlNodeType.Whitespace
                    or XmlNodeType.SignificantWhitespace
            )
            {
                if (first is null)
                {
                    first = reader.Value;
                }
                else
                {
                    builder ??= new StringBuilder(first);
                    builder.Append(reader.Value);
                }
            }
        }

        throw new XmlException("Unexpected end of XML element.");
    }

    // What XElement.Parse reads with, less comments and processing instructions, which hold no
    // value.
    private static XmlReaderSettings Settings(bool ignoreWhitespace) =>
        new()
        {
            IgnoreWhitespace = ignoreWhitespace,
            IgnoreComments = true,
            IgnoreProcessingInstructions = true,
            DtdProcessing = DtdProcessing.Parse,
            MaxCharactersFromEntities = 10_000_000,
            XmlResolver = null,
            CloseInput = true,
        };
}
