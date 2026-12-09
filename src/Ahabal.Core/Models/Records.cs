namespace Ahabal.Core.Models;

/// <summary>
/// A coded field. The code tables live behind SystemTableSI, which is locked, so every
/// coded value keeps its raw number alongside whatever label we can offer. When there is
/// no label the UI shows the number — never a guess. The live data already contains
/// codes outside the documented set (EntityType 105 against a documented 1/2/4/5), so
/// guessing would be actively wrong, not merely incomplete.
/// </summary>
public readonly record struct Coded(int? Code, string? Label)
{
    public string Display => Label ?? (Code?.ToString() ?? "—");
    public bool IsKnown => Label is not null;
    public static Coded None => new(null, null);
}

/// <summary>A decision, instruction or registry notice in a case.</summary>
public sealed record Decision
{
    public required long DecisionId { get; init; }
    public long? CaseId { get; init; }
    public string? DecisionNumber { get; init; }
    public required string Name { get; init; }
    public DateTimeOffset? SignedAt { get; init; }
    public string? SignedBy { get; init; }
    public Coded Type { get; init; } = Coded.None;
    public Coded Privilege { get; init; } = Coded.None;
    public bool IsInstruction { get; init; }
    public bool IsInProtocol { get; init; }
    public bool IsCancelled { get; init; }

    /// <summary>Feed this to GetDocument to fetch the file. Null means there is no file.</summary>
    public long? DocumentId { get; init; }
}

/// <summary>An entity inside a process (הליך) — a motion, decision, order or party filing.</summary>
public sealed record ProcessEntity
{
    public required long EntityId { get; init; }
    public long? CaseId { get; init; }
    public int? ProcessGroupId { get; init; }
    public int? ProcessNumber { get; init; }
    public Coded EntityType { get; init; } = Coded.None;
    public required string DisplayName { get; init; }
    public DateTimeOffset? Date { get; init; }
    public bool IsProcessOpening { get; init; }
    public Coded DocumentType { get; init; } = Coded.None;
    public long? DocumentId { get; init; }
}

/// <summary>A hearing protocol.</summary>
public sealed record Protocol
{
    public required long DecisionId { get; init; }
    public long? CaseId { get; init; }
    public Coded SittingType { get; init; } = Coded.None;
    public DateTimeOffset? SignedAt { get; init; }
    public string? SignedBy { get; init; }
    public Coded Privilege { get; init; } = Coded.None;
    public long? DocumentId { get; init; }
}

/// <summary>Metadata about a document file, separate from its bytes.</summary>
public sealed record DocumentMetadata
{
    public required long DocumentId { get; init; }
    public string? Description { get; init; }
    public Coded DocumentType { get; init; } = Coded.None;
    public DateTimeOffset? IncludedDate { get; init; }

    /// <summary>
    /// Named FileURL by the API, but it is a stored file name, not a URL. Nothing can be
    /// fetched from it, and it must never be used to build a path — see <see cref="SafeFileName"/>.
    /// </summary>
    public string? FileName { get; init; }

    public bool IsAttachment { get; init; }

    /// <summary>File extension from the signature envelope, e.g. "pdf".</summary>
    public string? Extension { get; init; }

    public string? OriginName { get; init; }

    /// <summary>Byte length of the decoded file, once it has been written.</summary>
    public long? SizeBytes { get; init; }

    /// <summary>
    /// A file name that is safe to write to disk. Everything here is server-controlled,
    /// so it is rebuilt from the document id rather than sanitised from the original.
    /// </summary>
    public string SafeFileName
    {
        get
        {
            var ext = Extension?.Trim().TrimStart('.') ?? "bin";
            if (ext.Length is 0 or > 8 || !ext.All(char.IsLetterOrDigit)) ext = "bin";
            return $"{DocumentId}.{ext.ToLowerInvariant()}";
        }
    }
}

/// <summary>One file out of a GetDocument response: the document, or one of its attachments.</summary>
/// <param name="Index">Its position in the response.</param>
/// <param name="IsAttachment">What the response said it is — a נספח rather than the document.</param>
/// <param name="Ordinal">The response's own AttachmentOrdinalNumber, when it gave one.</param>
public sealed record DocumentPart(int Index, DocumentMetadata Metadata, bool IsAttachment, int? Ordinal);

/// <summary>A result set that may legitimately be empty (server code 1868).</summary>
public sealed record ListResult<T>(IReadOnlyList<T> Items, bool WasEmptyResult)
{
    public static ListResult<T> Empty => new([], true);
    public int Count => Items.Count;
}
