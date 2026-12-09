namespace Ahabal.Core.Storage;

/// <summary>A file attached to a draft, held as a copy rather than a reference.</summary>
public sealed class DraftFile
{
    public required string Id { get; set; }
    /// <summary>The name as it was on the user's machine, for display.</summary>
    public required string OriginalName { get; set; }
    public required long SizeBytes { get; set; }
    public required DateTimeOffset AddedAt { get; set; }
    public string? ContentType { get; set; }
}

/// <summary>
/// Files attached to a submission draft.
///
/// The previous screen stored typed-in paths. That was wrong twice over: it made the user
/// transcribe a path by hand, and it meant the draft referenced a file rather than holding
/// it — so moving, renaming or deleting the original silently broke a filing that looked
/// complete. Neither a file picker nor a drag-and-drop gives a web page a path anyway;
/// both hand over the bytes.
///
/// So the bytes are copied into the draft's own folder at the moment of choosing. What the
/// lawyer reviewed is what gets filed, whatever happens to the original afterwards.
/// </summary>
public static class DraftFileStore
{
    /// <exception cref="UnsafePathException">The id is not a plain folder name.</exception>
    public static string DirectoryFor(string draftId) =>
        SafePath.Within(Path.Combine(AppPaths.Root, "drafts"), draftId, "files");

    /// <summary>
    /// Copies an incoming file into the draft's folder.
    ///
    /// The stored name is built from a generated id, never from the uploaded name: that
    /// name arrives from outside and must never be allowed to steer a path.
    /// </summary>
    public static async Task<DraftFile> AddAsync(
        string draftId,
        string originalName,
        string? contentType,
        Stream content,
        CancellationToken cancellationToken = default)
    {
        var directory = DirectoryFor(draftId);
        Directory.CreateDirectory(directory);

        var id = Guid.NewGuid().ToString("N")[..12];
        var extension = SafeExtension(originalName);
        var path = Path.Combine(directory, $"{id}{extension}");

        await using (var file = File.Create(path))
        {
            await content.CopyToAsync(file, cancellationToken).ConfigureAwait(false);
        }

        return new DraftFile
        {
            Id = id,
            OriginalName = TrimName(originalName),
            SizeBytes = new FileInfo(path).Length,
            AddedAt = DateTimeOffset.Now,
            ContentType = contentType,
        };
    }

    public static string? PathFor(string draftId, DraftFile file)
    {
        // The id is ours — twelve hex digits from AddAsync — but it comes back inside a
        // draft the screens send, and here it becomes a search pattern.
        if (!IsStoredId(file.Id)) return null;

        var directory = DirectoryFor(draftId);
        if (!Directory.Exists(directory)) return null;

        var match = Directory.EnumerateFiles(directory, $"{file.Id}.*").FirstOrDefault()
                    ?? Directory.EnumerateFiles(directory, file.Id).FirstOrDefault();
        return match;
    }

    public static bool Remove(string draftId, DraftFile file)
    {
        var path = PathFor(draftId, file);
        if (path is null) return false;

        File.Delete(path);
        return true;
    }

    public static void RemoveAll(string draftId)
    {
        var directory = Path.GetDirectoryName(DirectoryFor(draftId));
        if (directory is not null && Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
    }

    /// <summary>Keeps the extension only when it is plainly an extension.</summary>
    private static string SafeExtension(string name)
    {
        var extension = Path.GetExtension(name);
        if (extension.Length is < 2 or > 10) return string.Empty;
        return extension[1..].All(char.IsLetterOrDigit) ? extension.ToLowerInvariant() : string.Empty;
    }

    /// <summary>
    /// The display name. Stripped of any directory component and of characters a
    /// filesystem would object to — it is shown, never used to build a path, but a name
    /// carrying "../" would still be alarming in a receipt.
    /// </summary>
    private static string TrimName(string name) => SafePath.CleanFileName(name, "קובץ");

    private static bool IsStoredId(string? id) =>
        id is { Length: > 0 and <= 32 } && id.All(char.IsAsciiHexDigit);
}
