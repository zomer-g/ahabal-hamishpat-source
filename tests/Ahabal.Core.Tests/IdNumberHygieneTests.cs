using System.Text.RegularExpressions;

using Xunit;

namespace Ahabal.Core.Tests;

/// <summary>
/// No real Israeli ID number in the repository.
/// </summary>
/// <remarks>
/// Two did get in, a lawyer's own and a colleague's, written into code comments, tests and
/// notes as the examples they were (docs/SECURITY-AUDIT.md, S11). Gitleaks' defaults look for
/// keys, not ID numbers. This test and the rule in .gitleaks.toml look for a valid nine-digit
/// number wherever an ID number is written, and allow only the synthetic ones test data uses.
/// </remarks>
public sealed class IdNumberHygieneTests
{
    /// <summary>Valid by checksum, and nobody's.</summary>
    private static readonly HashSet<string> Synthetic = ["111111118", "222222226", "123456782", "000000018"];

    private static readonly Regex InIdContext = new(
        "(?:ת[\"\\\\]{0,2}ז|ת\\.ז\\.?|תעודת זהות|ID_|O=25-|SERIALNUMBER=01 )\\s*[:\\-]?\\s*`?(\\d{9})\\b",
        RegexOptions.Compiled);

    private static readonly string[] Roots = ["src", "tests", "docs", "web/src", "skills", "scripts"];

    private static readonly string[] Extensions = [".cs", ".md", ".ts", ".tsx", ".json", ".ps1", ".py", ".html", ".txt", ".iss"];

    [Fact]
    public void Every_id_number_in_the_repository_is_synthetic()
    {
        var found = new List<string>();

        foreach (var root in Roots)
        {
            var directory = Path.Combine(RepoRoot.Path, root);
            if (!Directory.Exists(directory)) continue;

            foreach (var file in Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories))
            {
                if (!Extensions.Contains(Path.GetExtension(file), StringComparer.OrdinalIgnoreCase)) continue;
                if (file.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}")
                    || file.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}")
                    || file.Contains("node_modules")) continue;

                foreach (Match match in InIdContext.Matches(File.ReadAllText(file)))
                {
                    var number = match.Groups[1].Value;
                    if (IsValidId(number) && !Synthetic.Contains(number))
                    {
                        found.Add($"{Path.GetRelativePath(RepoRoot.Path, file)}: {number[..2]}*******");
                    }
                }
            }
        }

        Assert.Empty(found);
    }

    [Theory]
    [InlineData("111111118")]
    [InlineData("222222226")]
    public void The_synthetic_numbers_pass_the_checksum(string number) => Assert.True(IsValidId(number));

    private static bool IsValidId(string digits)
    {
        if (digits.Length != 9 || digits == "000000000") return false;

        var sum = 0;
        for (var i = 0; i < 9; i++)
        {
            var d = (digits[i] - '0') * (i % 2 == 0 ? 1 : 2);
            sum += d > 9 ? d - 9 : d;
        }
        return sum % 10 == 0;
    }
}
