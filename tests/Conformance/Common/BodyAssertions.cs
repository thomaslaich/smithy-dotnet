using System.Text;
using System.Xml.Linq;

namespace Conformance.Shared;

/// <summary>
/// Compares a sent body with a fixture's by its media type: JSON and XML by structure, anything
/// else as exact text.
/// </summary>
internal static class BodyAssertions
{
    public static void Assert(string? mediaType, string expected, byte[] actual)
    {
        if (expected.Length == 0)
        {
            Xunit.Assert.True(
                actual.Length == 0,
                $"Expected an empty body, got: {Encoding.UTF8.GetString(actual)}"
            );
            return;
        }

        if (IsJson(mediaType))
            JsonAssert.AreStructurallyEqual(expected, actual);
        else if (IsXml(mediaType))
            AssertXml(expected, Encoding.UTF8.GetString(actual));
        else
            Xunit.Assert.Equal(expected, Encoding.UTF8.GetString(actual));
    }

    private static bool IsJson(string? mediaType) =>
        mediaType is not null
        && (
            mediaType.Equals("application/json", StringComparison.OrdinalIgnoreCase)
            || mediaType.EndsWith("+json", StringComparison.OrdinalIgnoreCase)
        );

    private static bool IsXml(string? mediaType) =>
        mediaType is not null
        && (
            mediaType.Equals("application/xml", StringComparison.OrdinalIgnoreCase)
            || mediaType.Equals("text/xml", StringComparison.OrdinalIgnoreCase)
            || mediaType.EndsWith("+xml", StringComparison.OrdinalIgnoreCase)
        );

    private static void AssertXml(string expected, string actual)
    {
        XElement actualXml;
        try
        {
            actualXml = XElement.Parse(actual);
        }
        catch (System.Xml.XmlException exception)
        {
            throw new Xunit.Sdk.XunitException(
                $"The body is not valid XML ({exception.Message}): {actual}"
            );
        }

        Xunit.Assert.True(
            XNode.DeepEquals(Normalize(XElement.Parse(expected)), Normalize(actualXml)),
            $"XML body mismatch.\nExpected: {expected}\nActual:   {actual}"
        );
    }

    /// <summary>
    /// Attribute order, sibling order and the whitespace between elements carry no meaning, so
    /// they are sorted or dropped before comparing.
    /// </summary>
    private static XElement Normalize(XElement element)
    {
        var hasElementChildren = element.Elements().Any();
        return new XElement(
            element.Name,
            element.Attributes().OrderBy(attribute => attribute.Name.ToString()),
            element
                .Nodes()
                .Where(node =>
                    !hasElementChildren
                    || node is not XText text
                    || !string.IsNullOrWhiteSpace(text.Value)
                )
                .Select(node => node is XElement child ? Normalize(child) : node)
                .OrderBy(node => node is XElement child ? child.Name.ToString() : string.Empty)
        );
    }
}
