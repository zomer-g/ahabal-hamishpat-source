using System.Globalization;
using System.Xml.Linq;

namespace Ahabal.Core.Parsing;

/// <summary>
/// Field access helpers used by every parser.
///
/// All lookups go by local name and tolerate absence. That is not defensive habit — the
/// documentation for this API is eight years stale and already wrong in several places,
/// and four of the nine operations have never returned a successful response to anyone
/// here, so their real field sets are unknown. A parser that throws on an unexpected
/// shape would turn a partially-understood response into no response at all.
/// </summary>
internal static class XmlFieldReader
{
    public static XElement? Child(this XElement? parent, string localName) =>
        parent?.Elements().FirstOrDefault(e => e.Name.LocalName == localName);

    public static IEnumerable<XElement> Descendants(this XContainer container, string localName) =>
        container.Descendants().Where(e => e.Name.LocalName == localName);

    public static string? Text(this XElement? parent, string localName)
    {
        var value = parent.Child(localName)?.Value.Trim();
        return string.IsNullOrEmpty(value) ? null : value;
    }

    public static long? Long(this XElement? parent, string localName) =>
        long.TryParse(parent.Text(localName), NumberStyles.Integer, CultureInfo.InvariantCulture, out var v)
            ? v
            : null;

    public static int? Int(this XElement? parent, string localName) =>
        int.TryParse(parent.Text(localName), NumberStyles.Integer, CultureInfo.InvariantCulture, out var v)
            ? v
            : null;

    /// <summary>The API writes booleans as "True"/"False"; absent means false.</summary>
    public static bool Bool(this XElement? parent, string localName) =>
        bool.TryParse(parent.Text(localName), out var v) && v;

    /// <summary>
    /// Dates arrive as ISO 8601 with an offset (…+02:00 / +03:00 — Israel observes DST).
    /// The offset is preserved rather than normalised to UTC or local, so a hearing shows
    /// the wall-clock time the court meant, not a time zone conversion of it.
    /// </summary>
    public static DateTimeOffset? Date(this XElement? parent, string localName)
    {
        var raw = parent.Text(localName);
        if (raw is null) return null;

        return DateTimeOffset.TryParse(
            raw, CultureInfo.InvariantCulture,
            DateTimeStyles.None, out var value)
            ? value
            : null;
    }
}
