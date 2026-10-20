using Gcs.Core.Profile;
using Xunit;

namespace Gcs.Tests;

/// <summary>
/// The mission-profile picker's data source: the built-in legacy row, per-file validity
/// (a broken file is listed with its reason, never silently dropped), the deterministic
/// ordering, and the save/seed round-trip that gives the operator a template to start
/// from instead of hand-writing JSON.
/// </summary>
public class ProfileCatalogTests : IDisposable
{
    private readonly string _dir = Path.Combine(
        Path.GetTempPath(), "omega-catalog-tests-" + Guid.NewGuid().ToString("N"));

    public ProfileCatalogTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { }
    }

    private ProfileCatalog Catalog() => new(_dir);

    private string Write(string name, string content)
    {
        string path = Path.Combine(_dir, name);
        File.WriteAllText(path, content);
        return path;
    }

    // ----- built-in entry ---------------------------------------------------

    [Fact]
    public void The_Built_In_Legacy_Entry_Is_Always_First_And_Valid()
    {
        var entries = Catalog().Scan();

        Assert.Single(entries);
        Assert.True(entries[0].IsBuiltIn);
        Assert.Null(entries[0].FilePath);
        Assert.True(entries[0].IsValid);
        Assert.Equal(LegacyMissionProfile.Create().Name, entries[0].DisplayName);
    }

    [Fact]
    public void A_Missing_Folder_Is_No_Error_It_Just_Has_No_File_Entries()
    {
        var catalog = new ProfileCatalog(Path.Combine(_dir, "not-created-yet"));

        var entries = catalog.Scan();

        Assert.Single(entries);
        Assert.True(entries[0].IsBuiltIn);
    }

    // ----- file entries -----------------------------------------------------

    [Fact]
    public void A_Valid_Profile_File_Is_Listed_With_Its_Name_And_Counts()
    {
        string path = Write("mission-a.json", new ProfileLoader().ToJson(LegacyMissionProfile.Create()));

        var entries = Catalog().Scan();

        Assert.Equal(2, entries.Count);
        var file = entries[1];
        Assert.False(file.IsBuiltIn);
        Assert.Equal(path, file.FilePath);
        Assert.Equal(LegacyMissionProfile.Create().Name, file.DisplayName);
        Assert.True(file.IsValid);
        Assert.Equal(2, file.PayloadCount);
        Assert.Equal(LegacyMissionProfile.Create().Commands.Count, file.CommandCount);
        Assert.Null(file.Error);
    }

    [Fact]
    public void An_Invalid_Json_File_Is_Listed_With_Its_Reason()
    {
        Write("broken.json", "{ not json");

        var entries = Catalog().Scan();

        Assert.Equal(2, entries.Count);
        var file = entries[1];
        Assert.False(file.IsValid);
        Assert.Equal("broken", file.DisplayName, ignoreCase: true);
        Assert.NotNull(file.Error);
        Assert.Equal(0, file.PayloadCount);
    }

    [Fact]
    public void A_Schema_Invalid_Profile_Is_Listed_With_Its_Validation_Errors()
    {
        // Duplicated payload block names fail profile validation.
        string json = """
            {
              "name": "Bad wire",
              "wire": { "header": "#", "footer": "~", "delimiter": ",", "requireFieldCount": 2 },
              "container": [ { "field": "teamId", "index": 0 } ],
              "payloads": [
                { "name": "sp1", "fields": [ { "field": "altitude", "index": 1, "scale": 0.1 } ] },
                { "name": "sp1", "fields": [ { "field": "altitude", "index": 1, "scale": 0.1 } ] }
              ]
            }
            """;
        Write("dup-blocks.json", json);

        var entries = Catalog().Scan();

        var file = Assert.Single(entries.Skip(1));
        Assert.False(file.IsValid);
        Assert.Contains("sp1", file.Error, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Non_Json_Files_Are_Ignored()
    {
        Write("notes.txt", "hello");
        Write("settings.json.bak", "{}");

        var entries = Catalog().Scan();

        Assert.Single(entries);
    }

    [Fact]
    public void Entries_Are_Sorted_By_File_Name_Case_Insensitively()
    {
        Write("bravo.json", new ProfileLoader().ToJson(LegacyMissionProfile.Create()));
        Write("Alpha.json", new ProfileLoader().ToJson(LegacyMissionProfile.Create()));

        var entries = Catalog().Scan();

        Assert.Equal(
            new[] { "Alpha.json", "bravo.json" },
            entries.Skip(1).Select(e => Path.GetFileName(e.FilePath!)).ToArray());
    }

    // ----- save / seed ------------------------------------------------------

    [Fact]
    public void Save_Writes_A_File_The_Same_Catalog_Scans_Back()
    {
        var profile = LegacyMissionProfile.Create() with { Name = "Team Omega 2026" };

        var saved = Catalog().Save(profile, "Team Omega 2026");

        Assert.Null(saved.Error);
        Assert.True(File.Exists(saved.FilePath));

        var scanned = Assert.Single(Catalog().Scan().Skip(1));
        Assert.Equal(saved.FilePath, scanned.FilePath);
        Assert.True(scanned.IsValid);
        Assert.Equal("Team Omega 2026", scanned.DisplayName);
    }

    [Fact]
    public void Save_Sanitizes_The_File_Name()
    {
        var saved = Catalog().Save(LegacyMissionProfile.Create(), "  My / Wire: v2  ");

        Assert.Null(saved.Error);
        Assert.Equal("my-wire-v2.json", Path.GetFileName(saved.FilePath));
        Assert.Equal(saved.FilePath, Catalog().PathFor("  My / Wire: v2  "));
    }

    [Fact]
    public void IsEmpty_Reports_Folder_Emptiness()
    {
        var catalog = Catalog();

        Assert.True(catalog.IsEmpty());

        catalog.Save(LegacyMissionProfile.Create(), "seeded");

        Assert.False(catalog.IsEmpty());
    }
}
