namespace Gcs.Core.Profile;

/// <summary>
/// One row of the mission-profile picker: a profile file on disk (or the built-in
/// legacy fallback), already parsed and validated. An unreadable or invalid file is
/// still listed — with the reason in <see cref="Error"/> — so the operator can see
/// and fix it instead of wondering why it vanished from the picker.
/// </summary>
public sealed record ProfileCatalogEntry
{
    /// <summary>Full path of the profile file; null for the built-in legacy entry.</summary>
    public string? FilePath { get; init; }

    /// <summary>Human label: the profile name when valid, else the file name.</summary>
    public string DisplayName { get; init; } = string.Empty;

    /// <summary>Parsed + validated profile, or null when the file is broken.</summary>
    public MissionProfile? Profile { get; init; }

    /// <summary>Why the file could not be used; null when the entry is valid.</summary>
    public string? Error { get; init; }

    /// <summary>True for the always-present built-in legacy fallback entry.</summary>
    public bool IsBuiltIn { get; init; }

    public bool IsValid => Profile is not null;

    /// <summary>Payload block count shown in the picker; 0 for broken files.</summary>
    public int PayloadCount => Profile?.Payloads.Count ?? 0;

    /// <summary>Command table size shown in the picker; 0 for broken files.</summary>
    public int CommandCount => Profile?.Commands.Count ?? 0;
}

/// <summary>
/// Scans the profiles folder (%LOCALAPPDATA%\OmegaGCS\Profiles by default) for
/// mission-profile JSON documents and reports each one next to the built-in legacy
/// fallback, which is always the first entry. The picker in the Config workspace
/// selects one entry and applies it live; nothing here mutates app state.
/// </summary>
public sealed class ProfileCatalog
{
    /// <summary>Folder name under the app data root.</summary>
    public const string FolderName = "Profiles";

    /// <summary>Default location: the Profiles folder under the app data root.</summary>
    public static string DefaultFolder =>
        Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "OmegaGCS",
            FolderName);

    private readonly string? _shippedFolder;

    public ProfileCatalog(string? folder = null, string? shippedFolder = null)
    {
        Folder = folder ?? DefaultFolder;
        _shippedFolder = shippedFolder;
    }

    /// <summary>Folder this catalog scans.</summary>
    public string Folder { get; }

    /// <summary>
    /// The file <see cref="Save"/> would write for this profile name. Lets callers
    /// warn before replacing an existing profile instead of discovering it afterwards.
    /// </summary>
    public string PathFor(string name) => Path.Combine(Folder, SanitizeFileName(name) + ".json");

    /// <summary>
    /// Lists the built-in legacy entry followed by every *.json file in the folder
    /// (sorted by name). Never throws: a missing folder simply has no file entries.
    /// </summary>
    public IReadOnlyList<ProfileCatalogEntry> Scan()
    {
        var entries = new List<ProfileCatalogEntry>
        {
            new()
            {
                FilePath = null,
                DisplayName = LegacyMissionProfile.Create().Name,
                Profile = LegacyMissionProfile.Create(),
                IsBuiltIn = true,
            },
        };

        // Profiles installed with the app are listed as built-in: they are never
        // overwritten, so editing one saves a copy in the operator's own folder.
        if (_shippedFolder is not null)
            AddFolder(entries, _shippedFolder, builtIn: true);
        AddFolder(entries, Folder, builtIn: false);

        return entries;
    }

    private static void AddFolder(List<ProfileCatalogEntry> entries, string folder, bool builtIn)
    {
        string[] files;
        try
        {
            files = Directory.Exists(folder)
                ? Directory.GetFiles(folder, "*.json")
                : Array.Empty<string>();
        }
        catch (IOException)
        {
            return;
        }
        catch (UnauthorizedAccessException)
        {
            return;
        }

        Array.Sort(files, StringComparer.OrdinalIgnoreCase);

        foreach (string file in files)
        {
            var loader = new ProfileLoader();
            MissionProfile? profile = null;
            string? error = null;

            try
            {
                profile = loader.FromJson(File.ReadAllText(file));
                error = loader.LastError;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                error = $"Cannot read '{Path.GetFileName(file)}': {ex.Message}";
            }

            entries.Add(new ProfileCatalogEntry
            {
                FilePath = file,
                DisplayName = profile?.Name ?? Path.GetFileNameWithoutExtension(file),
                Profile = profile,
                Error = error,
                IsBuiltIn = builtIn,
            });
        }
    }

    /// <summary>
    /// Writes <paramref name="profile"/> as &lt;name&gt;.json in the folder (creating it
    /// when needed) and returns the entry for the written file, or an error entry when
    /// the write failed. Used to seed the folder and to export the active profile as a
    /// starting template.
    /// </summary>
    public ProfileCatalogEntry Save(MissionProfile profile, string name)
    {
        string path = PathFor(name);
        string fileName = Path.GetFileName(path);

        try
        {
            Directory.CreateDirectory(Folder);

            string json = new ProfileLoader().ToJson(profile);
            string temp = path + ".tmp";
            File.WriteAllText(temp, json);
            File.Move(temp, path, overwrite: true);

            return new ProfileCatalogEntry
            {
                FilePath = path,
                DisplayName = profile.Name,
                Profile = profile,
            };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new ProfileCatalogEntry
            {
                FilePath = path,
                DisplayName = profile.Name,
                Error = $"Cannot write '{fileName}': {ex.Message}",
            };
        }
    }

    /// <summary>True when the folder holds no profile file yet (used to seed once).</summary>
    public bool IsEmpty()
    {
        try
        {
            return !Directory.Exists(Folder) || Directory.GetFiles(Folder, "*.json").Length == 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static string SanitizeFileName(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var chars = name.Trim().Select(c => invalid.Contains(c) || c is ' ' ? '-' : c).ToArray();
        string result = new(chars);

        while (result.Contains("--"))
            result = result.Replace("--", "-");

        return string.IsNullOrWhiteSpace(result) ? "profile" : result.Trim('-').ToLowerInvariant();
    }
}
