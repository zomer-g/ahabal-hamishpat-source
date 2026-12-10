namespace Ahabal.Core.Storage;

/// <summary>
/// Which installation the lawyer chose in the setup program: quick or custom.
/// </summary>
/// <remarks>
/// The setup program starts the application with <see cref="Flag"/> once, at the end of the
/// install. The choice is written down because that first launch may not be the one that
/// finishes the first-run wizard — the window can be closed halfway and reopened from the
/// Start menu, and a wizard that forgot it was meant to be the short one would show every
/// screen the lawyer had already said they did not want.
///
/// A launch without the flag, and an install that never had one (the old zip), reads null,
/// and the wizard shows every step as it always has.
/// </remarks>
public static class SetupMode
{
    public const string Flag = "--setup";

    public const string Quick = "quick";
    public const string Custom = "custom";

    private static string FilePath => Path.Combine(AppPaths.Root, "setup-mode.txt");

    /// <summary>Records the choice when this launch carries it. Never throws.</summary>
    public static void RememberFrom(string[] args)
    {
        var chosen = args
            .Select(a => a.StartsWith(Flag + "=", StringComparison.Ordinal) ? a[(Flag.Length + 1)..] : null)
            .FirstOrDefault(v => v is Quick or Custom);

        if (chosen is null) return;

        try
        {
            Directory.CreateDirectory(AppPaths.Root);
            File.WriteAllText(FilePath, chosen);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The wizard then shows every step, which is the safe direction to be wrong in.
        }
    }

    /// <summary>"quick", "custom", or null when the application was not installed by the setup program.</summary>
    public static string? Current
    {
        get
        {
            try
            {
                var value = File.Exists(FilePath) ? File.ReadAllText(FilePath).Trim() : null;
                return value is Quick or Custom ? value : null;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return null;
            }
        }
    }
}
