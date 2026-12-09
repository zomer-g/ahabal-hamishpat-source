using System.Text.Json;

using Ahabal.Core.Models;

namespace Ahabal.Core.Codes;

public enum CodeTable
{
    DecisionType,
    EntityType,
    DocumentType,
    Privilege,
    SittingType,
}

/// <summary>
/// Best-effort labels for the API's coded fields.
///
/// The authoritative tables live behind SystemTableSI, which is one of the four locked
/// services. Until it opens, these labels come from the 2018 specification and from
/// values observed in real responses — and the two already disagree: the spec documents
/// EntityType as 1/2/4/5, while a live response carries 105.
///
/// So the contract here is deliberately narrow: return a label only when we actually
/// know it, and otherwise return the raw code for the UI to display as a number. An
/// unknown code shown as "105" is honest; an unknown code shown as a plausible-sounding
/// Hebrew label would be a fabrication in a legal tool.
/// </summary>
public sealed class CodeTables
{
    private readonly Dictionary<CodeTable, Dictionary<int, string>> _tables;

    private CodeTables(Dictionary<CodeTable, Dictionary<int, string>> tables) => _tables = tables;

    public Coded Lookup(CodeTable table, int? code)
    {
        if (code is null) return Coded.None;
        return _tables.TryGetValue(table, out var entries) && entries.TryGetValue(code.Value, out var label)
            ? new Coded(code, label)
            : new Coded(code, null);
    }

    /// <summary>Adds or replaces labels learned from a live SystemTableSI response.</summary>
    public CodeTables With(CodeTable table, IReadOnlyDictionary<int, string> entries)
    {
        var copy = _tables.ToDictionary(kv => kv.Key, kv => new Dictionary<int, string>(kv.Value));
        if (!copy.TryGetValue(table, out var target))
        {
            target = [];
            copy[table] = target;
        }
        foreach (var (code, label) in entries) target[code] = label;
        return new CodeTables(copy);
    }

    /// <summary>
    /// The labels we are confident about. Values are drawn from the 2018 spec and from
    /// observed responses; anything uncertain is deliberately omitted rather than guessed.
    /// </summary>
    public static CodeTables Bundled { get; } = new(new()
    {
        [CodeTable.DecisionType] = new()
        {
            [1] = "הוראה",
            [8] = "הודעת מזכירות",
        },
        [CodeTable.EntityType] = new()
        {
            [1] = "בקשה",
            [2] = "החלטה",
            [4] = "צו",
            [5] = "מסמך פעילות צדדים",
        },
        [CodeTable.Privilege] = new()
        {
            [1] = "רגיל",
        },
        [CodeTable.DocumentType] = [],
        [CodeTable.SittingType] = [],
    });

    /// <summary>Loads user-supplied or cached labels from JSON.</summary>
    public static CodeTables FromJson(string json)
    {
        var parsed = JsonSerializer.Deserialize<Dictionary<string, Dictionary<string, string>>>(json)
                     ?? [];

        var result = Bundled;
        foreach (var (tableName, entries) in parsed)
        {
            if (!Enum.TryParse<CodeTable>(tableName, ignoreCase: true, out var table)) continue;

            var typed = new Dictionary<int, string>();
            foreach (var (code, label) in entries)
            {
                if (int.TryParse(code, out var numeric)) typed[numeric] = label;
            }
            result = result.With(table, typed);
        }
        return result;
    }
}
