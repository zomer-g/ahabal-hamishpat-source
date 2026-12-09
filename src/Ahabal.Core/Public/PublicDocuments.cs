using System.Security.Cryptography;
using System.Text;

using Ahabal.Core.Documents;
using Ahabal.Core.Storage;

namespace Ahabal.Core.Public;

/// <summary>
/// Published decisions, assembled into PDFs and kept beside the watch list.
/// </summary>
/// <remarks>
/// The mirror of the archive's portal-document half, and separate from it on purpose. The
/// archive holds the practice's own case files, read with the card under an identity; these
/// are documents anyone can see, about cases nobody here is party to. Filing them together
/// would blur the one distinction this whole feature rests on — and would make a watched case
/// look, to every screen that reads the archive, like one of the lawyer's own.
///
/// **The files themselves are readable, not encrypted.** Same rule as the archive, same
/// reason: the point of keeping a document is to open it, in a PDF reader, offline, without
/// this application. The index that says which decision each file belongs to is encrypted;
/// the documents are documents.
///
/// **They are pictures.** The public viewer renders pages and returns them as images, so
/// nothing here has a text layer to search, copy or read aloud. Where the secured side can
/// get the filed PDF it does, and that is a real difference in what the reader is holding.
/// </remarks>
public static class PublicDocuments
{
    /// <summary>
    /// Assembles the pages into a PDF and records what it produced.
    /// </summary>
    /// <remarks>
    /// Through a temporary file. A PDF that fails half-written must not be left where the
    /// index will point at it as a complete decision.
    /// </remarks>
    public static PublicDecisionFile Save(
        string storageKey, string decisionId, string? title, IReadOnlyList<byte[]> pages)
    {
        var directory = PublicStore.DocumentsDirectoryFor(storageKey);
        Directory.CreateDirectory(directory);

        var fileName = FileNameFor(decisionId, title);
        var final = Path.Combine(directory, fileName);
        var temporary = Path.Combine(directory, $".{Sanitise(decisionId)}.partial");

        PngPdfWriter.WriteToFile(pages, temporary);
        Replace(temporary, final);

        return new PublicDecisionFile(
            fileName,
            pages.Count,
            new FileInfo(final).Length,
            DateTimeOffset.Now,
            TryHash(final));
    }

    /// <summary>Opens the bytes of a saved decision, or null when it is not here.</summary>
    public static string? PathFor(string storageKey, string fileName)
    {
        var directory = PublicStore.DocumentsDirectoryFor(storageKey);
        var path = Path.Combine(directory, fileName);

        // Resolved and compared, so a name carrying "..\\" cannot reach outside the folder.
        // The name is written by this code today; a check that only holds while that stays
        // true is not a check.
        var full = Path.GetFullPath(path);

        return full.StartsWith(Path.GetFullPath(directory) + Path.DirectorySeparatorChar, StringComparison.Ordinal)
               && File.Exists(full)
            ? full
            : null;
    }

    /// <summary>Removes everything fetched for one watched case.</summary>
    public static void Forget(string storageKey)
    {
        var directory = PublicStore.DocumentsDirectoryFor(storageKey);

        try
        {
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        }
        catch (IOException)
        {
            // A file held open by a PDF reader is not a reason to fail removing the watch.
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    /// <summary>
    /// A name a person can recognise in a folder, from the row's own words.
    /// </summary>
    /// <remarks>
    /// The date first, so the folder sorts the way the case ran. The decision's own words
    /// after it — נט המשפט's, not ours — and the id last, because two decisions on one day
    /// with one label is an ordinary thing and silently overwriting one of them is not.
    /// </remarks>
    public static string FileNameFor(string decisionId, string? title)
    {
        var name = string.IsNullOrWhiteSpace(title) ? "החלטה" : title.Trim();
        var stamped = $"{name} [{Sanitise(decisionId)}]";

        // Windows gives up at 260 characters for the whole path, and the folder under it is
        // already long. A title that runs to a paragraph is cut rather than allowed to fail
        // the write.
        if (stamped.Length > 120) stamped = stamped[..120];

        return Sanitise(stamped) + ".pdf";
    }

    /// <summary>What to call a decision, out of the site's own columns.</summary>
    public static string TitleFor(PublicDecision decision)
    {
        var date = Value(decision, "DecisionSignatureDate");
        var kind = Value(decision, "DecisionTypeName") ?? "החלטה";

        return date is null ? kind : $"{date.Replace('/', '.')} {kind}";
    }

    private static string? Value(PublicDecision decision, string column) =>
        decision.Fields.TryGetValue(column, out var value) && !string.IsNullOrWhiteSpace(value)
            ? value.Trim()
            : null;

    private static void Replace(string temporary, string final)
    {
        if (File.Exists(final))
        {
            // Saved read-only, so it has to be made writable before it can be replaced.
            File.SetAttributes(final, FileAttributes.Normal);
            File.Delete(final);
        }

        File.Move(temporary, final);

        // Read-only, like the archive's. A court document that is altered on disk is worse
        // than one that is missing, because it still looks like the document.
        File.SetAttributes(final, FileAttributes.ReadOnly);
    }

    private static string? TryHash(string path)
    {
        try
        {
            using var stream = File.OpenRead(path);
            return Convert.ToHexStringLower(SHA256.HashData(stream));
        }
        catch (IOException)
        {
            return null;
        }
    }

    /// <summary>A file name that cannot escape the folder it belongs in.</summary>
    private static string Sanitise(string value)
    {
        var safe = new StringBuilder(value.Length);
        var invalid = Path.GetInvalidFileNameChars();

        foreach (var c in value)
        {
            safe.Append(invalid.Contains(c) || c is '.' ? '_' : c);
        }

        var result = safe.ToString().Trim();
        return result.Length == 0 ? "document" : result;
    }
}
