using Ahabal.Core.Claude;

using Xunit;

namespace Ahabal.Core.Tests;

/// <summary>The Claude skill shipped inside the application, and its installer.</summary>
public sealed class ClaudeSkillTests : IDisposable
{
    private readonly string _target =
        Path.Combine(Path.GetTempPath(), "ahabal-skill", Guid.NewGuid().ToString("N"), ClaudeSkill.Name);

    public void Dispose()
    {
        try
        {
            Directory.Delete(Path.GetDirectoryName(_target)!, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    [Fact]
    public void The_skill_is_inside_the_application_whole()
    {
        var files = ClaudeSkill.Files();

        Assert.Contains("SKILL.md", files.Keys);
        Assert.Contains("scripts/ahabal_case.py", files.Keys);
        Assert.DoesNotContain(files.Keys, k => k.Contains("__pycache__", StringComparison.Ordinal));

        // The frontmatter Claude reads the skill by.
        var skill = System.Text.Encoding.UTF8.GetString(files["SKILL.md"]);
        Assert.StartsWith("---", skill.TrimStart('﻿'));
        Assert.Contains("name: ahabal-case", skill);
    }

    [Fact]
    public void Installing_writes_every_file_and_a_stamp_and_reads_back_as_current()
    {
        Assert.Equal(ClaudeSkill.State.NotInstalled, ClaudeSkill.Check(_target).State);

        var status = ClaudeSkill.Install(_target);

        Assert.Equal(ClaudeSkill.State.UpToDate, status.State);
        Assert.True(File.Exists(Path.Combine(_target, "SKILL.md")));
        Assert.True(File.Exists(Path.Combine(_target, "scripts", "ahabal_case.py")));
        Assert.Equal(ClaudeSkill.ContentHash(), File.ReadAllText(Path.Combine(_target, ClaudeSkill.StampFile)));

        // Nothing to do when it already matches.
        Assert.False(ClaudeSkill.UpdateIfInstalled(_target));
    }

    [Fact]
    public void An_older_installation_of_ours_is_replaced_on_update()
    {
        ClaudeSkill.Install(_target);
        File.WriteAllText(Path.Combine(_target, ClaudeSkill.StampFile), "an-older-version");
        File.WriteAllText(Path.Combine(_target, "SKILL.md"), "old");

        Assert.Equal(ClaudeSkill.State.Outdated, ClaudeSkill.Check(_target).State);
        Assert.True(ClaudeSkill.UpdateIfInstalled(_target));

        Assert.Equal(ClaudeSkill.State.UpToDate, ClaudeSkill.Check(_target).State);
        Assert.NotEqual("old", File.ReadAllText(Path.Combine(_target, "SKILL.md")));
    }

    [Fact]
    public void A_folder_we_did_not_write_is_never_overwritten_or_removed()
    {
        Directory.CreateDirectory(_target);
        File.WriteAllText(Path.Combine(_target, "SKILL.md"), "someone's own skill");

        Assert.Equal(ClaudeSkill.State.NotOurs, ClaudeSkill.Check(_target).State);
        Assert.False(ClaudeSkill.UpdateIfInstalled(_target));
        Assert.Throws<InvalidOperationException>(() => ClaudeSkill.Install(_target));
        Assert.Throws<InvalidOperationException>(() => ClaudeSkill.Remove(_target));

        Assert.Equal("someone's own skill", File.ReadAllText(Path.Combine(_target, "SKILL.md")));
    }

    [Fact]
    public void Removing_takes_away_only_our_installation()
    {
        ClaudeSkill.Install(_target);
        ClaudeSkill.Remove(_target);

        Assert.False(Directory.Exists(_target));
        Assert.Equal(ClaudeSkill.State.NotInstalled, ClaudeSkill.Check(_target).State);
    }
}
