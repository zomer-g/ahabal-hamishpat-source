using System.Text.Json.Nodes;

using Ahabal.Core.Storage;

using Xunit;

namespace Ahabal.Core.Tests;

/// <summary>
/// The settings file outlives the shape of the type that reads it.
/// </summary>
public class SettingsTests
{
    private static readonly string Root =
        Path.Combine(Path.GetTempPath(), "ahabal-settings", Guid.NewGuid().ToString("N"));

    /// <remarks>
    /// Until 0.5.5 the file carried CacheDocuments and DocumentRetentionDays, two settings no
    /// code read. They were removed rather than enforced; a file written before that must still
    /// load, with everything else in it intact, and must not cost anyone their settings.
    /// </remarks>
    [Fact]
    public void A_file_with_the_removed_document_settings_still_loads()
    {
        Directory.CreateDirectory(Root);
        var path = Path.Combine(Root, "settings.json");

        ProtectedStore.Write(path, new JsonObject
        {
            ["CacheDocuments"] = false,
            ["DocumentRetentionDays"] = 7,
            ["FetchDocumentsInBackground"] = false,
            ["LawyerName"] = "עו\"ד בדיקה",
        });

        var loaded = ProtectedStore.Read<Settings>(path);

        Assert.NotNull(loaded);
        Assert.False(loaded.FetchDocumentsInBackground);
        Assert.Equal("עו\"ד בדיקה", loaded.LawyerName);
    }

    [Theory]
    [InlineData("CacheDocuments")]
    [InlineData("DocumentRetentionDays")]
    public void The_settings_that_did_nothing_are_gone(string name) =>
        Assert.Null(typeof(Settings).GetProperty(name));
}
