using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Gcs.Core.Profile;
using Omega_Ground_Control_Station.Services;

namespace Omega_Ground_Control_Station.ViewModels;

/// <summary>
/// Mission profile editor section: the Container row or one payload block. Name and
/// label edit the payload block (the container keeps its fixed identity); the wire
/// name must be unique across blocks, which profile validation enforces on save.
/// </summary>
public sealed partial class ProfileSectionItem : ObservableObject
{
    public bool IsContainer { get; init; }

    /// <summary>Display index of the payload block (0-based); -1 for the container.</summary>
    public int PayloadIndex { get; set; } = -1;

    /// <summary>List label, e.g. "Container" or "Payload 1"; follows renumbering.</summary>
    [ObservableProperty]
    private string title = string.Empty;

    /// <summary>Wire name of the payload block (unique, used by the profile schema).</summary>
    [ObservableProperty]
    private string name = string.Empty;

    /// <summary>Optional display label shown instead of "Payload n" in the UI.</summary>
    [ObservableProperty]
    private string label = string.Empty;

    /// <summary>Optional 3D model file for this section's twin shape (glb, gltf, obj, stl);
    /// empty falls back to the built-in procedural shape.</summary>
    [ObservableProperty]
    private string model = string.Empty;

    /// <summary>True when Model names a file that does not resolve on disk (hint only).</summary>
    [ObservableProperty]
    private bool modelMissing;

    /// <summary>True for payload blocks; the container's identity is fixed.</summary>
    public bool CanEditName => !IsContainer;
}

/// <summary>
/// One editable field row. All values are strings edited in the grid and folded into a
/// <see cref="FieldBinding"/> with the invariant culture on build - the same discipline
/// the telemetry formatters use, so a comma-decimal locale can never corrupt a profile.
/// </summary>
public sealed partial class FieldRow : ObservableObject
{
    [ObservableProperty]
    private string field = string.Empty;

    [ObservableProperty]
    private string index = "-1";

    [ObservableProperty]
    private string scale = "1";

    [ObservableProperty]
    private string unit = string.Empty;

    [ObservableProperty]
    private string label = string.Empty;

    /// <summary>Optional explicit type (number/text/gpsTime/...); blank resolves by name.</summary>
    [ObservableProperty]
    private string type = string.Empty;

    public FieldBinding ToBinding() => new()
    {
        Field = Field.Trim(),
        Index = int.TryParse(Index.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int i) ? i : -1,
        Scale = double.TryParse(Scale.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double s) ? s : 1.0,
        Unit = Unit.Trim(),
        Label = Label.Trim(),
        Type = Type.Trim(),
    };

    public static FieldRow From(FieldBinding binding) => new()
    {
        Field = binding.Field,
        Index = binding.Index.ToString(CultureInfo.InvariantCulture),
        Scale = binding.Scale.ToString(CultureInfo.InvariantCulture),
        Unit = binding.Unit,
        Label = binding.Label,
        Type = binding.Type,
    };
}

/// <summary>
/// One editable dashboard limit row: the field to watch plus its floor, ceiling and
/// severity. Blank bounds leave that side open (an open bound never colours), and all
/// values fold with the invariant culture on build - the same discipline the field
/// rows use. The scope is not edited here: it comes from the owning section at build
/// time, so a limit follows its block through a rename and drops with a removed one.
/// </summary>
public sealed partial class LimitRow : ObservableObject
{
    [ObservableProperty]
    private string field = string.Empty;

    /// <summary>Floor reading (scaled units); blank = no floor.</summary>
    [ObservableProperty]
    private string min = string.Empty;

    /// <summary>Ceiling reading (scaled units); blank = no ceiling.</summary>
    [ObservableProperty]
    private string max = string.Empty;

    /// <summary>"warn" (amber tile) or "danger" (red tile); offered by the grid combo.</summary>
    [ObservableProperty]
    private string severity = "warn";

    /// <summary>Severity tokens the profile validator accepts, offered in the grid.</summary>
    public IReadOnlyList<string> SeverityChoices { get; } = new[] { "warn", "danger" };

    public FieldLimit ToLimit(string scope) => new()
    {
        Scope = scope,
        Field = Field.Trim(),
        Min = double.TryParse(Min.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double lo) ? lo : null,
        Max = double.TryParse(Max.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double hi) ? hi : null,
        // An empty token (hand-edited JSON reaching the combo) falls back to the
        // record default; anything else passes through so the validator stays loud.
        Severity = string.IsNullOrWhiteSpace(Severity) ? "warn" : Severity.Trim(),
    };

    public static LimitRow From(FieldLimit limit) => new()
    {
        Field = limit.Field,
        Min = limit.Min?.ToString(CultureInfo.InvariantCulture) ?? string.Empty,
        Max = limit.Max?.ToString(CultureInfo.InvariantCulture) ?? string.Empty,
        Severity = limit.Severity ?? string.Empty,
    };

    /// <summary>Row copy for "Add payload", which clones the last block wholesale.</summary>
    public LimitRow Copy() => new() { Field = Field, Min = Min, Max = Max, Severity = Severity };
}

/// <summary>
/// Config workspace, left column: the mission profile picker + structured editor.
///
/// The list is the <see cref="ProfileCatalog"/> (built-in legacy first, then every
/// profile file in the Profiles folder); selecting one loads it into the editor
/// (name, wire envelope, one section per payload block plus the container, the field
/// rows and the dashboard limits of the selected section). Apply validates the draft
/// live through <see cref="GcsAppServices.ApplyProfile"/> - the parser, the CSV
/// logger, the payload cards, twin pods, command chips, graphs and grids all follow.
/// A built-in or new draft is materialized as a real file in the Profiles folder
/// first, so the pick survives restarts; broken files stay listed with their reason.
/// </summary>
public sealed partial class ProfileManagerViewModel : ObservableObject
{
    private readonly GcsAppServices _services;
    private readonly ProfileCatalog _catalog;
    private readonly IAppDialogs _dialogs;

    // The catalog entry whose file the editor was loaded from. Null means the draft
    // is new (New from active, or the live profile has no loadable file): Save must
    // create a file instead of overwriting the entry currently highlighted in the list.
    private ProfileCatalogEntry? _loadedEntry;

    private bool _restoringSelection;
    private bool _skipDirtyGuard;

    // Per-section field rows; Fields is a view over the selected section's rows.
    private readonly ObservableCollection<FieldRow> _containerRows = new();
    private readonly List<ObservableCollection<FieldRow>> _payloadRows = new();

    // Per-section dashboard limits; Limits is a view over the selected section's rows.
    private readonly ObservableCollection<LimitRow> _containerLimits = new();
    private readonly List<ObservableCollection<LimitRow>> _payloadLimits = new();

    /// <summary>The profile the editor was loaded from (commands/limits/states ride along).</summary>
    private MissionProfile _original = LegacyMissionProfile.Create();

    private bool _loading;

    public ProfileManagerViewModel(GcsAppServices services, IAppDialogs dialogs)
    {
        _services = services;
        _dialogs = dialogs;
        _catalog = new ProfileCatalog(
            shippedFolder: System.IO.Path.Combine(AppContext.BaseDirectory, ProfileCatalog.FolderName));

        Entries = new ObservableCollection<ProfileCatalogEntry>();
        Sections = new ObservableCollection<ProfileSectionItem>();
        Fields = new ObservableCollection<FieldRow>();
        Limits = new ObservableCollection<LimitRow>();

        _services.ProfileChanged += OnProfileChanged;

        RefreshEntries(selectActive: true);
        UpdateActiveSummary();

        // The live profile may be a custom file. Treat it as the editor's file only
        // when the catalog actually loaded it; a broken live profile must not become
        // the overwrite target for the fallback profile.
        ProfileCatalogEntry? activeEntry = _services.Settings.ProfilePath is { } activePath
            ? Entries.FirstOrDefault(e => string.Equals(e.FilePath, activePath, StringComparison.OrdinalIgnoreCase))
            : Entries.FirstOrDefault(e => e.IsBuiltIn);

        LoadProfile(_services.Profile, activeEntry?.Profile is null ? null : activeEntry);
    }

    // ----- picker list -------------------------------------------------------

    public ObservableCollection<ProfileCatalogEntry> Entries { get; }

    [ObservableProperty]
    private ProfileCatalogEntry? selectedEntry;

    /// <summary>Summary line of the profile currently live in the station.</summary>
    [ObservableProperty]
    private string activeSummary = string.Empty;

    /// <summary>Status / result line of the last editor action.</summary>
    [ObservableProperty]
    private string status = string.Empty;

    [ObservableProperty]
    private bool hasError;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SaveDraftCommand))]
    private bool isDirty;

    // ----- editor ------------------------------------------------------------

    [ObservableProperty]
    private string profileName = string.Empty;

    [ObservableProperty]
    private string wireHeader = "#";

    [ObservableProperty]
    private string wireFooter = "~";

    [ObservableProperty]
    private string wireDelimiter = ",";

    [ObservableProperty]
    private string requireFieldCount = "33";

    public ObservableCollection<ProfileSectionItem> Sections { get; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ProfileManagerViewModel.RemoveSelectedPayloadCommand))]
    private ProfileSectionItem? selectedSection;

    /// <summary>Field rows of the selected section (container fields or one payload block).</summary>
    public ObservableCollection<FieldRow> Fields { get; }

    /// <summary>Dashboard limit rows of the selected section (alarms for this scope).</summary>
    public ObservableCollection<LimitRow> Limits { get; }

    partial void OnSelectedEntryChanged(ProfileCatalogEntry? value)
    {
        if (_loading || _restoringSelection || value is null)
            return;

        // A broken entry has no model to edit. Loading it would leave the previous
        // profile in the editor while Save pointed at the broken file; keep the
        // selection on the profile the editor actually holds.
        if (value.Profile is null)
        {
            SetStatus(
                $"Cannot edit '{value.DisplayName}': {value.Error ?? "the profile could not be loaded"}.",
                error: true);
            RestoreSelection();
            return;
        }

        if (!_skipDirtyGuard && !ConfirmDiscard())
        {
            RestoreSelection();
            return;
        }

        LoadEntry(value);
    }

    /// <summary>True when there is nothing to lose or the operator agreed to discard.</summary>
    private bool ConfirmDiscard()
        => !IsDirty || _dialogs.Confirm(
            $"Discard unsaved changes to '{ProfileName}'?",
            "Unsaved profile changes");

    /// <summary>Puts the picker back on the entry the editor still holds.</summary>
    private void RestoreSelection()
    {
        _restoringSelection = true;
        try
        {
            SelectedEntry = _loadedEntry;
        }
        finally
        {
            _restoringSelection = false;
        }
    }

    partial void OnSelectedSectionChanged(ProfileSectionItem? value) => SwitchSection(value);

    partial void OnProfileNameChanged(string value) => MarkDirty();

    partial void OnWireHeaderChanged(string value) => MarkDirty();

    partial void OnWireFooterChanged(string value) => MarkDirty();

    partial void OnWireDelimiterChanged(string value) => MarkDirty();

    partial void OnRequireFieldCountChanged(string value) => MarkDirty();

    /// <summary>Streams and their limits as JSON; used by profiles that declare streams.</summary>
    [ObservableProperty]
    private string streamsJson = string.Empty;

    public bool HasStreams => _original.Streams.Count > 0;

    partial void OnStreamsJsonChanged(string value) => MarkDirty();

    // ----- picker commands ---------------------------------------------------

    [RelayCommand]
    private void Refresh()
    {
        if (!ConfirmDiscard())
            return;

        _skipDirtyGuard = true;
        try
        {
            RefreshEntries(selectActive: false);
        }
        finally
        {
            _skipDirtyGuard = false;
        }

        SetStatus($"Profiles folder rescanned: {Entries.Count} entries.", error: false);
    }

    [RelayCommand]
    private void NewFromActive()
    {
        if (!ConfirmDiscard())
            return;

        // A fresh draft starting from the live profile: edit, then Apply materializes
        // it as a new file in the Profiles folder. Clearing the selection makes the
        // new-draft state visible and keeps Save from overwriting the old entry; the
        // "copy" name keeps a first Save from colliding with the live profile's file.
        LoadProfile(_services.Profile);
        SelectedEntry = null;
        ProfileName = UniqueDraftName(_services.Profile.Name);
        SetStatus("Editing a new profile based on the active one.", error: false);
    }

    [RelayCommand]
    private void OpenFolder()
    {
        try
        {
            Directory.CreateDirectory(_catalog.Folder);
            Process.Start(new ProcessStartInfo(_catalog.Folder) { UseShellExecute = true });
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            SetStatus($"Could not open the profiles folder: {ex.Message}", error: true);
        }
    }

    // ----- editor commands ---------------------------------------------------

    [RelayCommand]
    private void AddPayloadBlock()
    {
        // Clone the last block's layout (rebased past every index in use) so adding
        // a payload of the same shape is one click; a first block starts empty.
        var source = _payloadRows.Count > 0 ? _payloadRows[^1] : null;
        var rows = new ObservableCollection<FieldRow>();

        int cursor = HighestIndex() + 1;

        if (source is not null)
        {
            foreach (FieldRow row in source)
            {
                rows.Add(FieldRow.From(row.ToBinding() with { Index = cursor }));
                cursor++;
            }
        }

        AttachRows(rows);

        // The block is a clone, so its dashboard limits carry over unchanged.
        var limits = new ObservableCollection<LimitRow>();
        if (_payloadLimits.Count > 0)
        {
            foreach (LimitRow limit in _payloadLimits[^1])
                limits.Add(limit.Copy());
        }

        AttachLimits(limits);

        var section = new ProfileSectionItem
        {
            IsContainer = false,
            PayloadIndex = _payloadRows.Count,
            Title = $"Payload {_payloadRows.Count + 1}",
        };
        section.PropertyChanged += OnSectionChanged;

        _payloadRows.Add(rows);
        _payloadLimits.Add(limits);
        Sections.Add(section);

        RenumberSections();

        // The wire must carry every declared field: grow the gate with the new block.
        if (int.TryParse(RequireFieldCount.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int gate)
            && cursor > gate)
        {
            RequireFieldCount = cursor.ToString(CultureInfo.InvariantCulture);
        }

        SelectedSection = section;
        SetStatus($"Added {section.Title}. Review its fields, then Apply.", error: false);
    }

    [RelayCommand(CanExecute = nameof(CanRemovePayload))]
    private void RemoveSelectedPayload()
    {
        if (SelectedSection is not { IsContainer: false } section)
            return;

        if (!_dialogs.Confirm(
                $"Remove {section.Title} from the draft?\n\nIts fields and limits are removed. " +
                "The profile file changes only when you Save or Apply.",
                "Remove payload"))
        {
            return;
        }

        int index = section.PayloadIndex;

        DetachRows(_payloadRows[index]);
        _payloadRows.RemoveAt(index);

        DetachLimits(_payloadLimits[index]);
        _payloadLimits.RemoveAt(index);

        section.PropertyChanged -= OnSectionChanged;
        Sections.Remove(section);

        RenumberSections();
        SelectedSection = Sections.Count > 1 ? Sections[1] : Sections[0];

        SetStatus("Payload block removed. Apply to make it live.", error: false);
    }

    private bool CanRemovePayload() => SelectedSection is { IsContainer: false };

    [RelayCommand]
    private void AddField()
    {
        // Most editor-added fields are extra numeric firmware columns (attitude,
        // temperatures, rates); an undeclared type resolves as text by name, which
        // silently kept those out of every numeric surface. Canonical names still
        // validate their declared type, so a mismatch is loud, not silent.
        var row = new FieldRow { Type = "double" };
        row.PropertyChanged += OnRowChanged;
        RowsOfSelected().Add(row);
        Fields.Add(row);

        SetStatus("Field added. Fill in its wire name and index; switch the type to text for verbatim fields.", error: false);
    }

    [RelayCommand]
    private void RemoveField(FieldRow? row)
    {
        // No "last row" fallback: a command invoked without the row the operator
        // selected must do nothing, never delete a different field.
        if (row is null || !Fields.Contains(row))
            return;

        RowsOfSelected().Remove(row);
        Fields.Remove(row);

        SetStatus("Field removed. Apply to make it live.", error: false);
    }

    [RelayCommand]
    private void AddLimit()
    {
        var row = new LimitRow();
        row.PropertyChanged += OnLimitChanged;
        LimitsOfSelected().Add(row);
        Limits.Add(row);

        SetStatus("Limit added. Name the field and bound one or both sides (blank = open).", error: false);
    }

    [RelayCommand]
    private void RemoveLimit(LimitRow? row)
    {
        if (row is null || !Limits.Contains(row))
            return;

        LimitsOfSelected().Remove(row);
        Limits.Remove(row);

        SetStatus("Limit removed. Apply to make it live.", error: false);
    }

    [RelayCommand]
    private void ValidateDraft()
    {
        var errors = DraftErrors(BuildDraft());

        if (errors.Count == 0)
            SetStatus("Profile is valid.", error: false);
        else
            SetStatus(string.Join("  ", errors.Take(4)), error: true);
    }

    [RelayCommand(CanExecute = nameof(CanSaveDraft))]
    private void SaveDraft() => WriteDraft(activate: false);

    private bool CanSaveDraft() => IsDirty;

    [RelayCommand]
    private void ApplyDraft() => WriteDraft(activate: true);

    // ----- implementation ----------------------------------------------------

    /// <summary>A "name copy" draft name that does not target an existing profile file.</summary>
    private string UniqueDraftName(string baseName)
    {
        string stem = string.IsNullOrWhiteSpace(baseName) ? "profile" : baseName.Trim();
        string candidate = $"{stem} copy";

        for (int suffix = 2; File.Exists(_catalog.PathFor(candidate)); suffix++)
            candidate = $"{stem} copy {suffix}";

        return candidate;
    }

    /// <summary>
    /// Validates the draft and writes it into the Profiles folder (a new file for a
    /// built-in or unsaved draft, the selected file otherwise); with
    /// <paramref name="activate"/> the written profile is swapped in live and becomes
    /// the persisted selection for the next run.
    /// </summary>
    private void WriteDraft(bool activate)
    {
        var draft = BuildDraft();

        var errors = DraftErrors(draft);
        if (errors.Count > 0)
        {
            SetStatus(string.Join("  ", errors.Take(4)), error: true);
            return;
        }

        // Overwrite the file this draft was loaded from, not whatever the picker
        // highlights - a new draft based on the active profile must save as a new file.
        string? path = _loadedEntry is { IsBuiltIn: false } own ? own.FilePath : null;
        string? writeError;

        try
        {
            if (path is null)
            {
                string proposed = _catalog.PathFor(ProfileName);
                if (File.Exists(proposed)
                    && !_dialogs.Confirm(
                        $"A profile file named '{Path.GetFileName(proposed)}' already exists.\n\n" +
                        "Overwrite it with this draft?",
                        "Overwrite profile"))
                {
                    SetStatus(
                        $"Profile not written - '{Path.GetFileName(proposed)}' already exists. " +
                        "Choose a different name.",
                        error: false);
                    return;
                }

                var saved = _catalog.Save(draft, ProfileName);

                if (saved.Error is not null)
                {
                    SetStatus(saved.Error, error: true);
                    return;
                }

                path = saved.FilePath;
            }
            else
            {
                File.WriteAllText(path, new ProfileLoader().ToJson(draft));
            }

            writeError = null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            writeError = $"Could not write the profile file: {ex.Message}";
        }

        if (writeError is not null)
        {
            SetStatus(writeError, error: true);
            return;
        }

        // Clear the dirty flag first: the refresh below selects the saved file, and
        // the selection guard must load it without asking to discard the saved draft.
        IsDirty = false;
        RefreshEntries(selectActive: false, selectPath: path);

        if (!activate)
        {
            SetStatus($"Saved '{draft.Name}' to {Path.GetFileName(path)}.", error: false);
            return;
        }

        // Live swap: parser, CSV logger, cards, twin pods, chips, charts and grids all
        // rebuild from the new profile; the selection persists for the next run.
        bool persisted = _services.ApplyProfile(draft, path);

        SetStatus(
            persisted
                ? $"Active profile: {draft.Name} ({draft.Payloads.Count} payloads)."
                : $"Profile applied, but appsettings.json could not be written: {_services.SettingsStore.LastError}",
            error: !persisted);

        UpdateActiveSummary();
    }

    private IReadOnlyList<string> DraftErrors(MissionProfile draft)
        => HasStreams && StreamsDocument.Read(StreamsJson, out string? error) is null
            ? [error!]
            : draft.Validate();

    /// <summary>Folds the editor state into a profile record (commands etc. ride along).</summary>
    private MissionProfile BuildDraft()
    {
        var payloads = new PayloadBinding[_payloadRows.Count];

        for (int i = 0; i < _payloadRows.Count; i++)
        {
            ProfileSectionItem section = Sections[i + 1];

            payloads[i] = new PayloadBinding
            {
                Name = section.Name.Trim(),
                Label = section.Label.Trim(),
                Model = NullIfEmpty(section.Model),
                Fields = _payloadRows[i].Select(r => r.ToBinding()).ToArray(),
            };
        }

        StreamsDocument? streams = HasStreams ? StreamsDocument.Read(StreamsJson, out _) : null;

        return _original with
        {
            Streams = streams?.Streams ?? _original.Streams,
            Name = ProfileName.Trim(),
            ContainerModel = NullIfEmpty(Sections[0].Model),
            Wire = _original.Wire with
            {
                Header = WireHeader,
                Footer = WireFooter,
                Delimiter = WireDelimiter,
                RequireFieldCount = int.TryParse(
                    RequireFieldCount.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int gate)
                    ? gate
                    : _original.Wire.RequireFieldCount,
            },
            Container = _containerRows.Select(r => r.ToBinding()).ToArray(),
            Payloads = payloads,
            // The section grids know nothing of streams, so their limits come from the JSON.
            Limits = HasStreams ? streams?.Limits ?? _original.Limits : BuildLimits(),
        };
    }

    /// <summary>
    /// The dashboard limits of every section: the scope comes from the section itself
    /// ("container" for the container, the current wire name for a payload), so limits
    /// follow a renamed block and drop with a removed one - they always target a scope
    /// the draft itself declares, which is exactly what the validator requires.
    /// </summary>
    private FieldLimit[] BuildLimits()
    {
        var limits = new List<FieldLimit>();

        foreach (LimitRow row in _containerLimits)
            limits.Add(row.ToLimit("container"));

        for (int i = 0; i < _payloadLimits.Count; i++)
        {
            string scope = Sections[i + 1].Name.Trim();

            foreach (LimitRow row in _payloadLimits[i])
                limits.Add(row.ToLimit(scope));
        }

        return limits.ToArray();
    }

    private void LoadEntry(ProfileCatalogEntry? entry)
    {
        if (_loading || entry?.Profile is not { } profile)
            return;

        LoadProfile(profile, entry);

        SetStatus(
            entry.Error is not null
                ? $"Loaded '{entry.DisplayName}' with reported issues: {entry.Error}"
                : $"Editing '{entry.DisplayName}'.",
            error: false);
    }

    /// <summary>Loads a profile into the editor: wire fields, sections, field rows.</summary>
    /// <param name="profile">The profile shown and edited.</param>
    /// <param name="source">File-backed catalog entry, or null for a new draft.</param>
    private void LoadProfile(MissionProfile profile, ProfileCatalogEntry? source = null)
    {
        _loading = true;
        _loadedEntry = source;
        _original = profile;
        StreamsJson = HasStreams ? StreamsDocument.Write(profile) : string.Empty;
        OnPropertyChanged(nameof(HasStreams));

        ProfileName = profile.Name;
        WireHeader = profile.Wire.Header;
        WireFooter = profile.Wire.Footer;
        WireDelimiter = profile.Wire.Delimiter;
        RequireFieldCount = profile.Wire.RequireFieldCount.ToString(CultureInfo.InvariantCulture);

        _containerRows.Clear();
        AttachRows(_containerRows);
        foreach (FieldBinding binding in profile.Container)
            _containerRows.Add(FieldRow.From(binding));

        _containerLimits.Clear();
        foreach (FieldLimit limit in profile.Limits)
        {
            if (string.Equals(limit.Scope, "container", StringComparison.OrdinalIgnoreCase))
                _containerLimits.Add(LimitRow.From(limit));
        }

        AttachLimits(_containerLimits);

        _payloadRows.Clear();
        _payloadLimits.Clear();
        Sections.Clear();

        var containerSection = new ProfileSectionItem
        {
            IsContainer = true,
            PayloadIndex = -1,
            Title = "Container",
            Model = profile.ContainerModel ?? string.Empty,
        };
        containerSection.ModelMissing = ModelFileExists(containerSection.Model);
        containerSection.PropertyChanged += OnSectionChanged;
        Sections.Add(containerSection);

        for (int i = 0; i < profile.Payloads.Count; i++)
        {
            PayloadBinding payload = profile.Payloads[i];

            var rows = new ObservableCollection<FieldRow>();
            AttachRows(rows);
            foreach (FieldBinding binding in payload.Fields)
                rows.Add(FieldRow.From(binding));
            _payloadRows.Add(rows);

            var limits = new ObservableCollection<LimitRow>();
            foreach (FieldLimit limit in profile.Limits)
            {
                if (string.Equals(limit.Scope, payload.Name, StringComparison.OrdinalIgnoreCase))
                    limits.Add(LimitRow.From(limit));
            }

            AttachLimits(limits);
            _payloadLimits.Add(limits);

            var section = new ProfileSectionItem
            {
                IsContainer = false,
                PayloadIndex = i,
                Title = $"Payload {i + 1}",
                Name = payload.Name,
                Label = payload.Label,
                Model = payload.Model ?? string.Empty,
            };
            section.ModelMissing = ModelFileExists(section.Model);
            section.PropertyChanged += OnSectionChanged;
            Sections.Add(section);
        }

        SelectedSection = Sections[0];

        _loading = false;
        IsDirty = false;

        // Selection changes are suppressed while loading; show the container rows now.
        SwitchSection(SelectedSection);
    }

    /// <summary>Shows the field rows of the newly selected section (shared row instances).</summary>
    private void SwitchSection(ProfileSectionItem? section)
    {
        if (_loading || section is null)
            return;

        Fields.Clear();

        foreach (FieldRow row in RowsOf(section))
            Fields.Add(row);

        Limits.Clear();

        foreach (LimitRow row in LimitsOf(section))
            Limits.Add(row);
    }

    private ObservableCollection<FieldRow> RowsOf(ProfileSectionItem section)
        => section.IsContainer ? _containerRows : _payloadRows[section.PayloadIndex];

    private ObservableCollection<FieldRow> RowsOfSelected()
        => SelectedSection is null ? _containerRows : RowsOf(SelectedSection);

    private ObservableCollection<LimitRow> LimitsOf(ProfileSectionItem section)
        => section.IsContainer ? _containerLimits : _payloadLimits[section.PayloadIndex];

    private ObservableCollection<LimitRow> LimitsOfSelected()
        => SelectedSection is null ? _containerLimits : LimitsOf(SelectedSection);

    /// <summary>Re-numbers the payload section titles after add/remove.</summary>
    private void RenumberSections()
    {
        for (int i = 0; i < _payloadRows.Count; i++)
        {
            Sections[i + 1].PayloadIndex = i;
            Sections[i + 1].Title = $"Payload {i + 1}";
        }
    }

    private void OnSectionChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(ProfileSectionItem.Name) or nameof(ProfileSectionItem.Label)
            or nameof(ProfileSectionItem.Model))
            MarkDirty();

        if (e.PropertyName is nameof(ProfileSectionItem.Model) && sender is ProfileSectionItem section)
            section.ModelMissing = ModelFileExists(section.Model);
    }

    /// <summary>
    /// Whether the section's model file resolves on disk - the same resolution the twin
    /// uses (profile folder, then program folder). Drives the hint under the editor box;
    /// a miss is never an error, the twin renders its built-in shape.
    /// </summary>
    private bool ModelFileExists(string model)
    {
        if (string.IsNullOrWhiteSpace(model))
            return false;

        string? profileDirectory = string.IsNullOrEmpty(_services.Settings.ProfilePath)
            ? null
            : Path.GetDirectoryName(_services.Settings.ProfilePath);

        return File.Exists(TwinModelFactory.Resolve(model.Trim(), profileDirectory));
    }

    /// <summary>Empty editor strings become null slots in the profile record.</summary>
    private static string? NullIfEmpty(string value)
        => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    /// <summary>Highest wire index in use across container and payload fields (-1 when none).</summary>
    private int HighestIndex()
    {
        int max = -1;

        foreach (FieldRow row in _containerRows)
            max = Math.Max(max, row.ToBinding().Index);

        foreach (var rows in _payloadRows)
            foreach (FieldRow row in rows)
                max = Math.Max(max, row.ToBinding().Index);

        return max;
    }

    private void AttachRows(ObservableCollection<FieldRow> rows)
    {
        foreach (FieldRow row in rows)
            row.PropertyChanged += OnRowChanged;
    }

    private void DetachRows(ObservableCollection<FieldRow> rows)
    {
        foreach (FieldRow row in rows)
            row.PropertyChanged -= OnRowChanged;
    }

    private void OnRowChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(FieldRow.Field) or nameof(FieldRow.Index)
            or nameof(FieldRow.Scale) or nameof(FieldRow.Unit) or nameof(FieldRow.Label)
            or nameof(FieldRow.Type))
        {
            MarkDirty();
        }
    }

    private void OnLimitChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(LimitRow.Field) or nameof(LimitRow.Min)
            or nameof(LimitRow.Max) or nameof(LimitRow.Severity))
        {
            MarkDirty();
        }
    }

    private void AttachLimits(ObservableCollection<LimitRow> limits)
    {
        foreach (LimitRow row in limits)
            row.PropertyChanged += OnLimitChanged;
    }

    private void DetachLimits(ObservableCollection<LimitRow> limits)
    {
        foreach (LimitRow row in limits)
            row.PropertyChanged -= OnLimitChanged;
    }

    private void MarkDirty()
    {
        if (!_loading)
            IsDirty = true;
    }

    private void RefreshEntries(bool selectActive, string? selectPath = null)
    {
        string? activePath = _services.Settings.ProfilePath;

        Entries.Clear();
        foreach (ProfileCatalogEntry entry in _catalog.Scan())
            Entries.Add(entry);

        string? wanted = selectPath
            ?? (selectActive
                ? (activePath is not null
                    ? Entries.FirstOrDefault(e => string.Equals(e.FilePath, activePath, StringComparison.OrdinalIgnoreCase))?.FilePath
                    : null)
                : SelectedEntry?.FilePath);

        SelectedEntry = wanted is not null
            ? Entries.FirstOrDefault(e => string.Equals(e.FilePath, wanted, StringComparison.OrdinalIgnoreCase))
            : Entries.FirstOrDefault(e => e.IsBuiltIn);
    }

    private void OnProfileChanged(object? sender, EventArgs e) => UpdateActiveSummary();

    private void UpdateActiveSummary()
    {
        int payloads = _services.Profile.Payloads.Count;

        ActiveSummary = _services.ProfileError is { } error
            ? $"Active: {_services.Profile.Name} ({payloads} payloads) — {error}"
            : $"Active: {_services.Profile.Name} ({payloads} payloads)";
    }

    private void SetStatus(string message, bool error)
    {
        Status = message;
        HasError = error;
    }
}
