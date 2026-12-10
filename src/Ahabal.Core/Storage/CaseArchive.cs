using System.Text.Json;

using Ahabal.Core.Models;

namespace Ahabal.Core.Storage;

/// <summary>What the archive knows about one downloaded document.</summary>
public sealed class ArchivedDocument
{
    public required long DocumentId { get; set; }
    public required string FileName { get; set; }
    public string? Title { get; set; }
    public string? Source { get; set; }
    public long SizeBytes { get; set; }
    public DateTimeOffset DownloadedAt { get; set; }

    /// <summary>Set when a download failed, so the next sync retries just this one.</summary>
    public string? LastError { get; set; }

    /// <summary>
    /// SHA-256 of the file on disk, lowercase hex. Null until it has been computed.
    /// </summary>
    /// <remarks>
    /// The content key another system identifies the same document by. A document has three
    /// different identities across the three systems here — a numeric id in ממשק בתי תוכנה,
    /// a postback argument in the portal, a row id in the CRM — and none of them means
    /// anything to the others. The bytes do.
    /// </remarks>
    public string? Sha256 { get; set; }

    /// <summary>The document's attachments (נספחים), as files beside it.</summary>
    public List<ArchivedAttachment> Attachments { get; set; } = [];

    /// <summary>
    /// When ממשק בתי תוכנה was last asked for this document's attachments and answered.
    /// Null until then — and "never asked" is not "has none", so a null here is what sends
    /// the next sync back for them.
    /// </summary>
    public DateTimeOffset? AttachmentsCheckedAt { get; set; }

    /// <summary>Why the last request for the attachments failed, when it did.</summary>
    public string? AttachmentsError { get; set; }
}

/// <summary>One attachment (נספח) of an archived document.</summary>
public sealed class ArchivedAttachment
{
    /// <summary>Its position among the document's attachments, from 1.</summary>
    public required int Number { get; set; }

    /// <summary>The attachment's own id in ממשק בתי תוכנה, when the response gave one.</summary>
    public long? DocumentId { get; set; }

    public required string FileName { get; set; }
    public string? Title { get; set; }
    public long SizeBytes { get; set; }

    /// <summary>SHA-256 of the file on disk, lowercase hex.</summary>
    public string? Sha256 { get; set; }
}

/// <summary>
/// A document assembled from the portal's page images.
/// </summary>
/// <remarks>
/// Kept apart from <see cref="ArchivedDocument"/> rather than folded into it, because the
/// two are not the same kind of thing and a reader has to be able to tell them apart. One
/// is the real PDF the API returned, with a text layer; the other is pictures of a
/// document, assembled here. They are also identified differently — the API's by a numeric
/// document id, the portal's by the postback argument its row carried, which is the only
/// handle that screen offers.
/// </remarks>
public sealed class ArchivedPortalDocument
{
    /// <summary>The row's own document postback argument. The portal's identity for it.</summary>
    public required string Key { get; set; }

    public required string FileName { get; set; }
    public string? Title { get; set; }

    /// <summary>Which folder screen it came from — כתבי טענות or בקשות והחלטות.</summary>
    public string? Source { get; set; }

    /// <summary>The viewer's own 32-character id, recorded so a fetch can be traced.</summary>
    public string? ViewerDocumentNumber { get; set; }

    public int Pages { get; set; }
    public long SizeBytes { get; set; }
    public DateTimeOffset DownloadedAt { get; set; }
    public string? LastError { get; set; }

    /// <summary>SHA-256 of the assembled PDF, lowercase hex. Null until computed.</summary>
    public string? Sha256 { get; set; }
}

/// <summary>The index of a case's local copy.</summary>
public sealed class ArchiveManifest
{
    public required string CaseStorageKey { get; set; }
    public required string CaseDisplay { get; set; }
    public DateTimeOffset? LastSyncedAt { get; set; }
    public List<ArchivedDocument> Documents { get; set; } = [];

    /// <summary>Documents assembled from נט המשפט's page images.</summary>
    public List<ArchivedPortalDocument> PortalDocuments { get; set; } = [];

    /// <summary>
    /// Why ממשק בתי תוכנה will not serve this case, when it will not.
    ///
    /// Kept against the case rather than only on the job that discovered it, because it is
    /// a lasting fact about the case and the screens it affects outlive any one sync. The
    /// decisions, processes and protocols tabs are fed entirely by the API; without this
    /// they report a case that has never been synced, which reads as "wait" for something
    /// that is never going to arrive.
    /// </summary>
    public string? ApiProblem { get; set; }

    public int DownloadedCount => Documents.Count(d => d.LastError is null);
    public int FailedCount => Documents.Count(d => d.LastError is not null);
}

/// <summary>
/// The case's lists as of the last sync — what the screen shows before the server has
/// been asked anything.
///
/// This is the whole point of the local-first flow: reading three lists from נט המשפט
/// costs about 75 seconds, and paying that on every visit to a case makes the application
/// feel broken even when it is working perfectly. The snapshot renders instantly and the
/// refresh happens behind it.
/// </summary>
public sealed class CaseSnapshot
{
    public required string CaseDisplay { get; set; }
    public DateTimeOffset? SyncedAt { get; set; }
    public List<Decision> Decisions { get; set; } = [];
    public List<ProcessEntity> Processes { get; set; } = [];
    public List<Protocol> Protocols { get; set; } = [];

    /// <summary>False when nothing has ever been synced, so the UI can say so plainly
    /// instead of showing an empty case that looks like a case with no content.</summary>
    public bool HasData => SyncedAt is not null;
}

public sealed record SyncProgress(
    string Stage,
    int Completed,
    int Total,
    string? CurrentItem = null)
{
    public int Percent => Total == 0 ? 0 : (int)(100.0 * Completed / Total);
}

/// <summary>
/// A read-only local copy of a case: its lists, and every document it contains.
///
/// Two decisions shape this, both forced by measurement rather than preference.
///
/// **The sync is incremental, not a re-download.** A document takes about 70 seconds to
/// fetch from נט המשפט. Re-fetching a 20-document case on every launch would cost 23
/// minutes and burn the user's morning to re-download bytes that have not changed. Court
/// documents are immutable once filed — a decision is not edited in place, a new one is
/// issued — so a document already on disk is still correct. Each sync fetches the lists,
/// compares against the manifest, and downloads only what is new. The effect the user
/// asked for, "always up to date", is preserved; the cost is not.
///
/// **The files are stored readable, not encrypted.** This is a deliberate departure from
/// how the rest of the cache works. The point of an archive is to open the documents —
/// in a PDF reader, offline, without this application. DPAPI-encrypted blobs would defeat
/// exactly the thing that was asked for. The manifest stays protected, the files are
/// marked read-only so a stray edit cannot corrupt the local copy, and the privacy
/// trade-off is stated plainly in the UI rather than buried.
/// </summary>
public sealed class CaseArchive
{
    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public static string RootDirectory => Path.Combine(AppPaths.Root, "archive");

    /// <summary>The case's folder. The key arrives in URLs, and is refused rather than cleaned
    /// when it is not one ordinary name — see <see cref="SafePath"/>.</summary>
    /// <exception cref="UnsafePathException">The key is not a plain folder name.</exception>
    public static string DirectoryFor(string caseStorageKey) =>
        SafePath.Within(RootDirectory, caseStorageKey);

    public static string DocumentsDirectoryFor(string caseStorageKey) =>
        Path.Combine(DirectoryFor(caseStorageKey), "מסמכים");

    /// <summary>
    /// The folder to show someone who wants to see this case's files: its documents folder
    /// when there is one, the case's own folder otherwise, and null when neither exists.
    /// </summary>
    /// <remarks>
    /// The key arrives in a URL; <see cref="DirectoryFor"/> refuses one that is not a plain
    /// name. The containment check below is kept as a second line, because this one ends in
    /// Explorer opening whatever folder it returns.
    /// </remarks>
    public static string? OpenableFolderFor(string caseStorageKey)
    {
        if (!SafePath.IsSafeSegment(caseStorageKey)) return null;

        var root = Path.GetFullPath(RootDirectory).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        var caseFolder = Path.GetFullPath(DirectoryFor(caseStorageKey));

        // An empty key resolves to the root itself, which fails this too.
        if (!caseFolder.StartsWith(root, StringComparison.OrdinalIgnoreCase)) return null;

        var documents = DocumentsDirectoryFor(caseStorageKey);
        if (Directory.Exists(documents) && Directory.EnumerateFileSystemEntries(documents).Any())
            return Path.GetFullPath(documents);

        return Directory.Exists(caseFolder) ? caseFolder : null;
    }

    private static string ManifestPath(string caseStorageKey) =>
        Path.Combine(DirectoryFor(caseStorageKey), "manifest.dat");

    private static string SnapshotPath(string caseStorageKey) =>
        Path.Combine(DirectoryFor(caseStorageKey), "case.dat");

    /// <summary>
    /// The last synced lists, or null if this case has never been synced. Reads from disk
    /// only — never touches the card or the network, so it is safe to call on every render.
    /// </summary>
    /// <summary>
    /// When the case's archive record and its stored lists were last written. A stat of two
    /// files, for a cache that must not decrypt both on every poll; a file that does not exist
    /// reads as the earliest time there is.
    /// </summary>
    public static (DateTime Manifest, DateTime Lists) WrittenAt(string caseStorageKey) =>
        (File.GetLastWriteTimeUtc(ManifestPath(caseStorageKey)),
         File.GetLastWriteTimeUtc(SnapshotPath(caseStorageKey)));

    public static CaseSnapshot? LoadSnapshot(string caseStorageKey) =>
        ProtectedStore.Read<CaseSnapshot>(SnapshotPath(caseStorageKey));

    public static ArchiveManifest Load(string caseStorageKey, string caseDisplay) =>
        ProtectedStore.Read<ArchiveManifest>(ManifestPath(caseStorageKey))
        ?? new ArchiveManifest { CaseStorageKey = caseStorageKey, CaseDisplay = caseDisplay };

    public static void Save(ArchiveManifest manifest) =>
        ProtectedStore.Write(ManifestPath(manifest.CaseStorageKey), manifest);

    /// <summary>
    /// The manifest, with a content hash for every document that has a file and lacks one.
    /// </summary>
    /// <remarks>
    /// Documents downloaded before hashing existed carry no hash, and a case that is never
    /// synced again would never gain one. So the first caller that needs them pays for
    /// them, once, and the result is written back — the second call reads the manifest,
    /// finds nothing missing, and touches no file at all. Hashing on every request instead
    /// would re-read every PDF in the case to answer a question about a list.
    ///
    /// A file that cannot be read leaves its hash null rather than failing the call: a
    /// missing content key is a gap, and an unreadable archive is not a reason to refuse to
    /// list what the archive holds.
    /// </remarks>
    public static ArchiveManifest LoadWithHashes(string caseStorageKey, string caseDisplay)
    {
        var manifest = Load(caseStorageKey, caseDisplay);
        var directory = DocumentsDirectoryFor(caseStorageKey);
        var changed = false;

        foreach (var document in manifest.Documents)
        {
            if (document.Sha256 is not null || document.LastError is not null) continue;
            if (string.IsNullOrEmpty(document.FileName)) continue;

            document.Sha256 = TryHash(Path.Combine(directory, document.FileName));
            changed |= document.Sha256 is not null;
        }

        foreach (var document in manifest.PortalDocuments)
        {
            if (document.Sha256 is not null || document.LastError is not null) continue;
            if (string.IsNullOrEmpty(document.FileName)) continue;

            document.Sha256 = TryHash(Path.Combine(directory, document.FileName));
            changed |= document.Sha256 is not null;
        }

        if (changed) Save(manifest);
        return manifest;
    }

    /// <summary>The file's SHA-256 as lowercase hex, or null if it could not be read.</summary>
    internal static string? TryHash(string path)
    {
        try
        {
            if (!File.Exists(path)) return null;

            using var stream = File.OpenRead(path);
            return Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(stream));
        }
        catch (IOException)
        {
            return null;
        }
        catch (UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>
    /// Downloads everything in the case that is not already on disk.
    /// </summary>
    /// <param name="force">
    /// Re-download documents already held. Only useful if a file was deleted or damaged
    /// outside the app — court documents themselves do not change once filed.
    /// </param>
    public static async Task<ArchiveManifest> SyncAsync(
        NetHamishpatClient client,
        CaseKey caseKey,
        string caseStorageKey,
        string caseDisplay,
        IProgress<SyncProgress>? progress = null,
        bool force = false,
        CancellationToken cancellationToken = default,
        Action? onListsStored = null)
    {
        var manifest = Load(caseStorageKey, caseDisplay);
        var documentsDirectory = DocumentsDirectoryFor(caseStorageKey);
        Directory.CreateDirectory(documentsDirectory);

        // A download killed part-way leaves a .partial behind. Harmless, but it
        // accumulates and it makes the folder look like it holds corrupt documents.
        foreach (var leftover in Directory.EnumerateFiles(documentsDirectory, ".*.partial"))
        {
            try { File.Delete(leftover); } catch (IOException) { /* in use; next sync gets it */ }
        }

        // ---- 1. the lists -------------------------------------------------------
        progress?.Report(new SyncProgress("רשימות", 0, 3, "החלטות"));
        var decisions = await client.GetDecisionsAsync(caseKey, cancellationToken).ConfigureAwait(false);

        progress?.Report(new SyncProgress("רשימות", 1, 3, "הליכים"));
        var processes = await client.GetProcessEntitiesAsync(caseKey, cancellationToken).ConfigureAwait(false);

        progress?.Report(new SyncProgress("רשימות", 2, 3, "פרוטוקולים"));
        var protocols = await client.GetProtocolsAsync(caseKey, cancellationToken).ConfigureAwait(false);

        WriteIndex(caseStorageKey, caseDisplay, decisions, processes, protocols);
        progress?.Report(new SyncProgress("רשימות", 3, 3));

        // The case is updated *here*, and the caller is told so here rather than when this
        // method returns.
        //
        // Everything a case screen renders is now on disk. What follows is documents, one at
        // a time, at about seventy seconds each — so a case with a dozen of them used to be
        // fully readable within fifteen seconds and go on saying "טרם עודכן" for another
        // quarter of an hour, because the freshness stamp waited for the last byte of the
        // last file. That reads as an application that is not syncing, which is exactly how
        // it was reported.
        //
        // A local copy of a document is a convenience the sweep exists to fill in. Whether
        // the *case* is current is a question about its lists, and they are in.
        onListsStored?.Invoke();

        // ---- 2. what needs fetching --------------------------------------------
        // One entry per document id: the same document can be referenced by both a
        // decision and a process entity, and fetching it twice costs 70 seconds for nothing.
        var wanted = new Dictionary<long, (string Title, string Source)>();

        foreach (var d in decisions.Items.Where(d => d.DocumentId is not null))
            wanted.TryAdd(d.DocumentId!.Value, (d.Name, "החלטה"));

        foreach (var p in processes.Items.Where(p => p.DocumentId is not null))
            wanted.TryAdd(p.DocumentId!.Value, (p.DisplayName, "הליך"));

        foreach (var p in protocols.Items.Where(p => p.DocumentId is not null))
            wanted.TryAdd(p.DocumentId!.Value, ("פרוטוקול דיון", "פרוטוקול"));

        var pending = wanted
            .Where(kv => force || NeedsDownload(manifest, documentsDirectory, kv.Key))
            .ToList();

        // ---- 3. fetch --------------------------------------------------------------
        var completed = 0;
        foreach (var (documentId, info) in pending)
        {
            cancellationToken.ThrowIfCancellationRequested();
            progress?.Report(new SyncProgress("מסמכים", completed, pending.Count, info.Title));

            try
            {
                var temporary = Path.Combine(documentsDirectory, $".{documentId}.partial");

                DocumentMetadata meta;
                await using (var file = File.Create(temporary))
                {
                    meta = await client
                        .DownloadDocumentAsync(documentId, file, includeAttachments: false, cancellationToken)
                        .ConfigureAwait(false);
                }

                // Named for a human browsing the folder, not for the API. Collisions and
                // path traversal are both impossible because the id leads and the title
                // is stripped of anything a filesystem would object to.
                var fileName = BuildFileName(documentId, info.Title, meta.Extension);
                var final = Path.Combine(documentsDirectory, fileName);

                ReplaceReadOnly(temporary, final);

                var existing = manifest.Documents.FirstOrDefault(d => d.DocumentId == documentId);
                if (existing is not null) manifest.Documents.Remove(existing);

                manifest.Documents.Add(new ArchivedDocument
                {
                    DocumentId = documentId,
                    FileName = fileName,
                    Title = info.Title,
                    Source = info.Source,
                    SizeBytes = meta.SizeBytes ?? 0,
                    DownloadedAt = DateTimeOffset.Now,
                    // Computed here, once, while the file is already warm — rather than on
                    // every read of the manifest by whoever happens to ask.
                    Sha256 = TryHash(final),
                });

                Portal.PortalLog.Write(
                    $"מסמך {documentId} ({info.Source}) של תיק {caseDisplay} — נשמר, " +
                    $"{(meta.SizeBytes ?? 0) / 1024} KB.");
            }
            catch (OperationCanceledException)
            {
                // Cancellation is a user decision, not a failure. Keep what was already
                // downloaded and let the next sync pick up from here.
                manifest.LastSyncedAt = DateTimeOffset.Now;
                Save(manifest);
                throw;
            }
            catch (Exception ex)
            {
                // One unreachable document must not abandon the rest of the case.
                var existing = manifest.Documents.FirstOrDefault(d => d.DocumentId == documentId);
                if (existing is not null) manifest.Documents.Remove(existing);

                manifest.Documents.Add(new ArchivedDocument
                {
                    DocumentId = documentId,
                    FileName = string.Empty,
                    Title = info.Title,
                    Source = info.Source,
                    DownloadedAt = DateTimeOffset.Now,
                    LastError = ex.Message,
                });

                // Written down, and this is the gap that made a real report unanswerable.
                // The reason was recorded in the manifest — which is DPAPI-encrypted, so the
                // only way to read it was to open that case's archive tab and know to look.
                // Meanwhile portal.log, the file anyone diagnosing actually reads, had not a
                // word about the API half's documents: not which were attempted, not which
                // failed, not why. A decision that would not open left a zero-byte .partial
                // and total silence.
                Portal.PortalLog.Write(
                    $"מסמך {documentId} ({info.Source}) של תיק {caseDisplay} — נכשל: " +
                    $"{ex.GetType().Name}: {ex.Message}");

                // The half-written file goes too. It is cleared at the start of the next
                // sync anyway, but until then it sits in the documents folder looking like a
                // document that is there.
                try
                {
                    var half = Path.Combine(documentsDirectory, $".{documentId}.partial");
                    if (File.Exists(half)) File.Delete(half);
                }
                catch (IOException)
                {
                }
            }

            completed++;
            // Saved after every document: a sync can run for half an hour, and a crash
            // at minute 25 must not throw away 25 minutes of downloads.
            Save(manifest);
        }

        // ---- 4. attachments ---------------------------------------------------------
        // After every document, not between them: the documents are what a case is read
        // by, and an attachment request goes through a service that often fails.
        await SyncAttachmentsAsync(
            client, manifest, wanted.Keys, documentsDirectory, caseDisplay, progress, force,
            cancellationToken).ConfigureAwait(false);

        manifest.LastSyncedAt = DateTimeOffset.Now;
        Save(manifest);
        progress?.Report(new SyncProgress("הושלם", pending.Count, pending.Count));

        return manifest;
    }

    /// <summary>
    /// Whether this document's attachments still have to be asked for.
    /// </summary>
    /// <remarks>
    /// Only for a document that is itself on disk — a document that failed is retried
    /// first, and its attachments with it on the sync after. Every document downloaded
    /// before attachments were collected answers yes here once, which is how an existing
    /// archive fills in.
    /// </remarks>
    public static bool NeedsAttachments(ArchivedDocument document) =>
        document.LastError is null && document.AttachmentsCheckedAt is null;

    /// <summary>
    /// Asks ממשק בתי תוכנה for the attachments of every listed document that has not had
    /// them asked for, and files each one beside its document.
    /// </summary>
    /// <remarks>
    /// Until this existed every document was fetched with GetAttachments=false, so a motion
    /// arrived without its נספחים and nothing anywhere said so: the case looked complete.
    ///
    /// A failure here is recorded against the document and retried by the next sync. It is
    /// never recorded as "no attachments" — that would be the empty list standing in for a
    /// read that did not happen — and it never touches the document itself, which was
    /// already fetched on its own and is already on disk.
    /// </remarks>
    private static async Task SyncAttachmentsAsync(
        NetHamishpatClient client,
        ArchiveManifest manifest,
        IEnumerable<long> listed,
        string documentsDirectory,
        string caseDisplay,
        IProgress<SyncProgress>? progress,
        bool force,
        CancellationToken cancellationToken)
    {
        var due = listed
            .Select(id => manifest.Documents.FirstOrDefault(d => d.DocumentId == id))
            .OfType<ArchivedDocument>()
            .Where(d => d.LastError is null && (force || NeedsAttachments(d)))
            .ToList();

        var completed = 0;
        foreach (var document in due)
        {
            cancellationToken.ThrowIfCancellationRequested();
            progress?.Report(new SyncProgress("נספחים", completed, due.Count, document.Title));

            await FetchAttachmentsAsync(client, document, documentsDirectory, caseDisplay, cancellationToken)
                .ConfigureAwait(false);

            completed++;
            Save(manifest);
        }
    }

    /// <summary>Fetches one document's attachments and records them on its entry.</summary>
    internal static async Task FetchAttachmentsAsync(
        NetHamishpatClient client,
        ArchivedDocument document,
        string documentsDirectory,
        string caseDisplay,
        CancellationToken cancellationToken)
    {
        var documentId = document.DocumentId;
        var temporaries = new List<string>();
        var streams = new List<FileStream>();

        try
        {
            IReadOnlyList<DocumentPart> parts;
            try
            {
                parts = await client.DownloadDocumentPartsAsync(
                    documentId,
                    index =>
                    {
                        // The document itself is already on disk; only what follows it is
                        // written. Which of the files is which is only known once the
                        // response has been read, so each is written to its own temporary
                        // and sorted out afterwards.
                        var temporary = Path.Combine(documentsDirectory, $".{documentId}.{index}.partial");
                        temporaries.Add(temporary);
                        var stream = File.Create(temporary);
                        streams.Add(stream);
                        return stream;
                    },
                    cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                foreach (var stream in streams) await stream.DisposeAsync().ConfigureAwait(false);
            }

            var attachments = parts.Where(p => p.IsAttachment).ToList();

            // Files from the previous attempt go first, so an attachment that is no longer
            // listed does not linger on disk under the document's name.
            foreach (var old in document.Attachments)
                DeleteReadOnly(Path.Combine(documentsDirectory, old.FileName));

            var saved = new List<ArchivedAttachment>();
            for (var i = 0; i < attachments.Count; i++)
            {
                var part = attachments[i];
                var number = i + 1;
                var title = part.Metadata.Description;
                var fileName = BuildAttachmentFileName(documentId, number, title, part.Metadata.Extension);
                var final = Path.Combine(documentsDirectory, fileName);

                ReplaceReadOnly(temporaries[part.Index], final);

                saved.Add(new ArchivedAttachment
                {
                    Number = number,
                    DocumentId = part.Metadata.DocumentId == 0 || part.Metadata.DocumentId == documentId
                        ? null
                        : part.Metadata.DocumentId,
                    FileName = fileName,
                    Title = title,
                    SizeBytes = part.Metadata.SizeBytes ?? 0,
                    Sha256 = TryHash(final),
                });
            }

            document.Attachments = saved;
            document.AttachmentsCheckedAt = DateTimeOffset.Now;
            document.AttachmentsError = null;

            Portal.PortalLog.Write(
                $"נספחים של מסמך {documentId} ({document.Source}) בתיק {caseDisplay} — " +
                (saved.Count == 0 ? "אין נספחים." : $"נשמרו {saved.Count}."));
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            // Left unchecked, so the next sync asks again. What was saved before stays.
            document.AttachmentsError = ex.Message;

            Portal.PortalLog.Write(
                $"נספחים של מסמך {documentId} ({document.Source}) בתיק {caseDisplay} — נכשל: " +
                $"{ex.GetType().Name}: {ex.Message}");
        }
        finally
        {
            foreach (var temporary in temporaries)
            {
                try { if (File.Exists(temporary)) File.Delete(temporary); }
                catch (IOException) { /* cleared at the start of the next sync */ }
            }
        }
    }

    /// <summary>
    /// A name for an attachment that sorts beside its document in Explorer: the document's
    /// id, then which נספח it is, then its own title.
    /// </summary>
    internal static string BuildAttachmentFileName(long documentId, int number, string? title, string? extension) =>
        BuildFileName(
            documentId,
            string.IsNullOrWhiteSpace(title) ? $"נספח {number}" : $"נספח {number} - {title}",
            extension);

    private static void DeleteReadOnly(string path)
    {
        try
        {
            if (!File.Exists(path)) return;
            File.SetAttributes(path, FileAttributes.Normal);
            File.Delete(path);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    private static bool NeedsDownload(ArchiveManifest manifest, string documentsDirectory, long documentId)
    {
        var entry = manifest.Documents.FirstOrDefault(d => d.DocumentId == documentId);
        if (entry is null || entry.LastError is not null) return true;

        // The manifest can disagree with the disk if the user deleted a file.
        return !File.Exists(Path.Combine(documentsDirectory, entry.FileName));
    }

    /// <summary>
    /// A file name a person can read in Explorer. The document id leads so ordering is
    /// stable and two documents can never collide; the title is best-effort decoration.
    /// </summary>
    internal static string BuildFileName(long documentId, string? title, string? extension)
    {
        var ext = extension?.Trim().TrimStart('.') ?? "bin";
        if (ext.Length is 0 or > 8 || !ext.All(char.IsLetterOrDigit)) ext = "bin";

        var invalid = Path.GetInvalidFileNameChars();
        var cleanTitle = new string([.. (title ?? string.Empty).Select(c => invalid.Contains(c) ? ' ' : c)])
            .Replace("  ", " ")
            .Trim();

        if (cleanTitle.Length > 60) cleanTitle = cleanTitle[..60].TrimEnd();

        return cleanTitle.Length == 0
            ? $"{documentId}.{ext.ToLowerInvariant()}"
            : $"{documentId} - {cleanTitle}.{ext.ToLowerInvariant()}";
    }

    /// <summary>
    /// Moves the download into place and marks it read-only. The archive is a record of
    /// what the court holds; nothing here should be editable by accident.
    /// </summary>
    private static void ReplaceReadOnly(string temporary, string final)
    {
        if (File.Exists(final))
        {
            File.SetAttributes(final, FileAttributes.Normal);
            File.Delete(final);
        }

        File.Move(temporary, final);
        File.SetAttributes(final, FileAttributes.ReadOnly);
    }

    /// <summary>
    /// A plain-text index beside the documents, so the folder makes sense on its own —
    /// on another machine, in five years, without this application installed.
    /// </summary>
    private static void WriteIndex(
        string caseStorageKey,
        string caseDisplay,
        ListResult<Decision> decisions,
        ListResult<ProcessEntity> processes,
        ListResult<Protocol> protocols)
    {
        var directory = DirectoryFor(caseStorageKey);
        Directory.CreateDirectory(directory);

        var text = new System.Text.StringBuilder()
            .AppendLine($"תיק {caseDisplay}")
            .AppendLine(new string('=', 40))
            .AppendLine($"עודכן: {DateTime.Now:dd/MM/yyyy HH:mm}")
            .AppendLine()
            .AppendLine($"החלטות ({decisions.Count})")
            .AppendLine(new string('-', 40));

        foreach (var d in decisions.Items.OrderBy(d => d.SignedAt))
        {
            text.AppendLine($"{d.SignedAt:dd/MM/yyyy}  {d.Name}");
            text.AppendLine($"            חתם/ה: {d.SignedBy ?? "—"} · מסמך: {d.DocumentId?.ToString() ?? "אין"}");
        }

        text.AppendLine().AppendLine($"הליכים ({processes.Count})").AppendLine(new string('-', 40));
        foreach (var p in processes.Items.OrderBy(p => p.Date))
        {
            text.AppendLine($"{p.Date:dd/MM/yyyy}  {p.DisplayName}");
            text.AppendLine($"            מסמך: {p.DocumentId?.ToString() ?? "אין"}");
        }

        text.AppendLine().AppendLine($"פרוטוקולים ({protocols.Count})").AppendLine(new string('-', 40));
        foreach (var p in protocols.Items.OrderBy(p => p.SignedAt))
        {
            text.AppendLine($"{p.SignedAt:dd/MM/yyyy}  {p.SittingType.Display} · מסמך: {p.DocumentId?.ToString() ?? "אין"}");
        }

        File.WriteAllText(
            Path.Combine(directory, "תוכן התיק.txt"),
            text.ToString(),
            new System.Text.UTF8Encoding(true));

        // The structured form, for the app itself. Typed rather than anonymous so it can
        // be read back — an anonymous object serialises fine and deserialises to nothing.
        ProtectedStore.Write(SnapshotPath(caseStorageKey), new CaseSnapshot
        {
            CaseDisplay = caseDisplay,
            SyncedAt = DateTimeOffset.Now,
            Decisions = [.. decisions.Items],
            Processes = [.. processes.Items],
            Protocols = [.. protocols.Items],
        });
    }

    /// <summary>Deletes a case's local copy, clearing read-only flags on the way.</summary>
    public static void Delete(string caseStorageKey)
    {
        var directory = DirectoryFor(caseStorageKey);
        if (!Directory.Exists(directory)) return;

        foreach (var file in Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories))
        {
            File.SetAttributes(file, FileAttributes.Normal);
        }
        Directory.Delete(directory, recursive: true);
    }

    /// <summary>
    /// Finds a document already downloaded to any case's archive.
    ///
    /// The viewer used to always re-fetch from נט המשפט, which costs about 70 seconds and
    /// shows an empty frame while it waits — even for a document sitting on disk from a
    /// sync minutes earlier. Local first turns that into an instant open.
    /// </summary>
    public static bool TryFindDocument(long documentId, out string path, out string fileName)
    {
        path = string.Empty;
        fileName = string.Empty;

        if (!Directory.Exists(RootDirectory)) return false;

        foreach (var caseDirectory in Directory.EnumerateDirectories(RootDirectory))
        {
            var key = Path.GetFileName(caseDirectory);
            var manifest = ProtectedStore.Read<ArchiveManifest>(ManifestPath(key));
            if (manifest is null) continue;

            var entry = manifest.Documents.FirstOrDefault(d => d.DocumentId == documentId && d.LastError is null);
            if (entry is null) continue;

            var candidate = Path.Combine(DocumentsDirectoryFor(key), entry.FileName);
            if (!File.Exists(candidate)) continue;

            path = candidate;
            fileName = entry.FileName;
            return true;
        }

        return false;
    }

    /// <summary>
    /// Finds one attachment of a document in this case's archive.
    /// </summary>
    /// <remarks>
    /// Read from disk only: an attachment is fetched by a sync, never on demand, because
    /// the request for it is the one that goes through the Bridge service and a viewer
    /// waiting on that would often wait for a failure.
    /// </remarks>
    public static bool TryFindAttachment(
        string caseStorageKey, long documentId, int number, out string path, out string fileName)
    {
        path = string.Empty;
        fileName = string.Empty;

        var manifest = ProtectedStore.Read<ArchiveManifest>(ManifestPath(caseStorageKey));
        var attachment = manifest?.Documents
            .FirstOrDefault(d => d.DocumentId == documentId && d.LastError is null)?
            .Attachments.FirstOrDefault(a => a.Number == number);

        if (attachment is null || string.IsNullOrEmpty(attachment.FileName)) return false;

        var candidate = Path.Combine(DocumentsDirectoryFor(caseStorageKey), attachment.FileName);
        if (!File.Exists(candidate)) return false;

        path = candidate;
        fileName = attachment.FileName;
        return true;
    }

    /// <summary>
    /// Records — or clears — why the API will not serve this case.
    /// </summary>
    /// <remarks>
    /// Cleared on every sync that the API did answer, so a case that stops being refused
    /// stops saying it is. A note nobody clears is how a fixed problem keeps being reported.
    /// </remarks>
    public static void RecordApiProblem(string caseStorageKey, string caseDisplay, string? problem)
    {
        var manifest = Load(caseStorageKey, caseDisplay);

        if (manifest.ApiProblem == problem) return;

        manifest.ApiProblem = problem;
        Save(manifest);
    }

    // ---- documents assembled from the portal ------------------------------------------

    /// <summary>
    /// Whether this document is already on disk, and where.
    /// </summary>
    /// <remarks>
    /// Scoped to one case rather than searched across all of them, unlike
    /// <see cref="TryFindDocument"/>. The portal's key is a postback argument belonging to
    /// a screen of one case; it carries no guarantee of being unique across cases, so a
    /// global lookup could serve one case's document under another's name.
    /// </remarks>
    public static bool TryFindPortalDocument(
        string caseStorageKey, string key, out string path, out ArchivedPortalDocument? entry)
    {
        path = string.Empty;
        entry = null;

        var manifest = ProtectedStore.Read<ArchiveManifest>(ManifestPath(caseStorageKey));

        var found = manifest?.PortalDocuments
            .FirstOrDefault(d => d.Key == key && d.LastError is null);

        if (found is null) return false;

        var candidate = Path.Combine(DocumentsDirectoryFor(caseStorageKey), found.FileName);
        if (!File.Exists(candidate)) return false;

        path = candidate;
        entry = found;
        return true;
    }

    /// <summary>
    /// Writes an assembled document into the case's archive and records it.
    /// </summary>
    /// <returns>The path it was written to.</returns>
    public static string SavePortalDocument(
        string caseStorageKey,
        string caseDisplay,
        string key,
        string? title,
        string source,
        string? viewerDocumentNumber,
        IReadOnlyList<byte[]> pages)
    {
        var directory = DocumentsDirectoryFor(caseStorageKey);
        Directory.CreateDirectory(directory);

        var fileName = BuildPortalFileName(key, title, source);
        var final = Path.Combine(directory, fileName);
        var temporary = Path.Combine(directory, $".{Sanitise(key)}.partial");

        // Assembled to a temporary file first. A PDF that fails half-written must not be
        // left where the manifest will point at it as a complete document.
        Documents.PngPdfWriter.WriteToFile(pages, temporary);
        ReplaceReadOnly(temporary, final);

        var manifest = Load(caseStorageKey, caseDisplay);
        manifest.PortalDocuments.RemoveAll(d => d.Key == key);
        manifest.PortalDocuments.Add(new ArchivedPortalDocument
        {
            Key = key,
            FileName = fileName,
            Title = title,
            Source = source,
            ViewerDocumentNumber = viewerDocumentNumber,
            Pages = pages.Count,
            SizeBytes = new FileInfo(final).Length,
            DownloadedAt = DateTimeOffset.Now,
            Sha256 = TryHash(final),
        });
        Save(manifest);

        return final;
    }

    /// <summary>Records that a fetch failed, so the screen can say why without retrying blindly.</summary>
    public static void RecordPortalDocumentFailure(
        string caseStorageKey, string caseDisplay, string key, string? title, string source, string problem)
    {
        var manifest = Load(caseStorageKey, caseDisplay);
        manifest.PortalDocuments.RemoveAll(d => d.Key == key);
        manifest.PortalDocuments.Add(new ArchivedPortalDocument
        {
            Key = key,
            FileName = string.Empty,
            Title = title,
            Source = source,
            DownloadedAt = DateTimeOffset.Now,
            LastError = problem,
        });
        Save(manifest);
    }

    /// <summary>
    /// A readable name for an assembled document.
    /// </summary>
    /// <remarks>
    /// The key leads, so two documents can never collide and so the file can be found again
    /// from the manifest — but it is sanitised first: a plea's key is "83878714&amp;515489919",
    /// and an ampersand is legal in a Windows file name yet awkward everywhere it is later
    /// quoted. The source is included because "בקשה של עותר 1" means much more sitting next
    /// to the word בקשות.
    /// </remarks>
    internal static string BuildPortalFileName(string key, string? title, string source)
    {
        var invalid = Path.GetInvalidFileNameChars();

        // Every run of whitespace collapses, not just the first: replacing four illegal
        // characters in a row leaves four spaces, and a single Replace("  ", " ") pass
        // halves them rather than removing them.
        var cleanTitle = System.Text.RegularExpressions.Regex.Replace(
            new string([.. (title ?? string.Empty).Select(c => invalid.Contains(c) ? ' ' : c)]),
            @"\s+", " ").Trim();

        if (cleanTitle.Length > 60) cleanTitle = cleanTitle[..60].TrimEnd();

        var stem = cleanTitle.Length == 0
            ? $"{source} {Sanitise(key)}"
            : $"{source} - {cleanTitle} ({Sanitise(key)})";

        return $"{stem}.pdf";
    }

    /// <summary>Reduces a portal key to characters that are safe in a file name.</summary>
    private static string Sanitise(string key) =>
        new([.. key.Select(c => char.IsLetterOrDigit(c) ? c : '-')]);

    public static long SizeOnDisk(string caseStorageKey)
    {
        var directory = DirectoryFor(caseStorageKey);
        if (!Directory.Exists(directory)) return 0;

        return Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories)
            .Sum(f => new FileInfo(f).Length);
    }
}
