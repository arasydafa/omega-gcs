using Gcs.Core.Parsing;

namespace Gcs.Core.Profile;

/// <summary>
/// A mission profile: the complete, versioned description of one telemetry wire format
/// and its command set. Profiles are loaded from JSON (<see cref="ProfileLoader"/>); the
/// built-in legacy profile (<see cref="LegacyMissionProfile"/>) is the fallback when no
/// file is present, so the app never depends on a file to start.
/// </summary>
public sealed record MissionProfile
{
    /// <summary>Schema version this build writes and understands.</summary>
    public const int CurrentVersion = 1;

    public int Version { get; init; } = CurrentVersion;

    /// <summary>Human name of the mission / wire format.</summary>
    public string Name { get; init; } = string.Empty;

    public WireProfile Wire { get; init; } = new();

    /// <summary>
    /// Optional 3D model of the container shell shown on the payload twin (.glb, .gltf,
    /// .obj or .stl). Relative paths resolve against the profile file's folder, then the
    /// executable folder; a missing or unreadable file falls back to the built-in
    /// procedural shell - the twin never depends on an asset to render.
    /// </summary>
    public string? ContainerModel { get; init; }

    /// <summary>Canonical container fields bound to frame positions (index order).</summary>
    public IReadOnlyList<FieldBinding> Container { get; init; } = Array.Empty<FieldBinding>();

    /// <summary>Payload blocks (0..N) bound by absolute frame positions; the container
    /// block itself is mandatory, payloads are optional.</summary>
    public IReadOnlyList<PayloadBinding> Payloads { get; init; } = Array.Empty<PayloadBinding>();

    /// <summary>
    /// Packet kinds with their own column layouts, for missions with more than one
    /// device or message type. When present they replace the container/payload
    /// sections; the first one drives the map and the main readouts.
    /// </summary>
    public IReadOnlyList<StreamDefinition> Streams { get; init; } = Array.Empty<StreamDefinition>();

    /// <summary>
    /// How one simulated value is sent, for example "CMD,{team},SIMP,{value}", framed
    /// with the wire header and footer. Null keeps the reference "#CMD,team,SIMP,v~".
    /// </summary>
    public string? SimulationCommand { get; init; }

    /// <summary>
    /// Whether the source that drives the station declares a value: by role in a stream
    /// profile, by container field name otherwise.
    /// </summary>
    public bool PrimaryReports(string role, string containerField)
        => Streams.Count > 0
            ? Streams[0].Fields.Any(field => field.Role == role)
            : HasBinding(Container, containerField);

    /// <summary>
    /// Name of the stream the map and track follow: the first one that declares both
    /// coordinates. Null for single-frame profiles and missions without a position.
    /// </summary>
    public string? PositionStream()
        => Streams.FirstOrDefault(stream =>
            stream.Fields.Any(field => field.Role == FieldRoles.Latitude)
            && stream.Fields.Any(field => field.Role == FieldRoles.Longitude))?.Name;

    /// <summary>Command templates this mission understands.</summary>
    public IReadOnlyList<CommandDefinition> Commands { get; init; } = Array.Empty<CommandDefinition>();

    /// <summary>Optional dashboard limits; consumed by the widget layer.</summary>
    public IReadOnlyList<FieldLimit> Limits { get; init; } = Array.Empty<FieldLimit>();

    /// <summary>Optional software-state catalog: operator label + severity per wire value.</summary>
    public IReadOnlyList<StateDefinition> States { get; init; } = Array.Empty<StateDefinition>();

    /// <summary>
    /// Validates the document; returns human-readable errors (empty when the profile
    /// is usable). Never throws.
    /// </summary>
    public IReadOnlyList<string> Validate()
    {
        var errors = new List<string>();

        if (Version != CurrentVersion)
            errors.Add($"Unsupported profile version {Version}; this build understands {CurrentVersion}.");

        if (string.IsNullOrWhiteSpace(Name))
            errors.Add("Profile name must not be empty.");

        ValidateWire(errors);
        if (Streams.Count == 0)
            ValidateContainer(errors);
        ValidateStreams(errors);
        ValidatePayloads(errors);
        if (SimulationCommand is { } simulation
            && !CommandTemplate.PlaceholderNames(simulation, ',').Contains("value"))
        {
            errors.Add("simulationCommand needs a {value} segment.");
        }
        ValidateCommands(errors);
        ValidateLimits(errors);
        ValidateStates(errors);

        return errors;
    }

    /// <summary>
    /// Resolves one raw software-state token against the state catalog: the display
    /// label (the raw value when the catalog does not declare it) and the severity
    /// (the alert colour when undeclared, so an unclassified state always stands
    /// out). Matching ignores case and surrounding whitespace — firmware state
    /// tokens drift in case only.
    /// </summary>
    public (string Label, string Severity) ResolveState(string? rawValue)
    {
        string raw = rawValue?.Trim() ?? string.Empty;

        if (raw.Length > 0)
        {
            foreach (StateDefinition state in States)
            {
                if (string.Equals(state.Value.Trim(), raw, StringComparison.OrdinalIgnoreCase))
                    return (state.DisplayLabel(raw), state.Severity);
            }
        }

        return (raw, StateDefinition.AlertSeverity);
    }

    /// <summary>Builds parser options (envelope, delimiter, gates) from the wire section.</summary>
    public ParserOptions ToParserOptions(int? expectedTeamId = null)
        => new()
        {
            Header = Wire.Header ?? string.Empty,
            Footer = Wire.Footer ?? string.Empty,
            Delimiter = TryParseDelimiter(Wire.Delimiter, out FieldDelimiter delimiter)
                ? delimiter
                : FieldDelimiter.Comma,
            StrictEnvelope = Wire.StrictEnvelope,
            RequireFieldCount = Wire.RequireFieldCount,
            RejectNonPrintable = Wire.RejectNonPrintable,
            LegacyLengthValidation = Wire.LegacyLengthGate,
            ExpectedTeamId = expectedTeamId,
            Checksum = Wire.Checksum,
        };

    /// <summary>Builds the runtime field layout from the container/payload sections.</summary>
    public TelemetrySchema ToTelemetrySchema()
        => new()
        {
            Streams = Streams,
            PositionStream = PositionStream(),
            Container = Container
                .Select(binding => new SchemaField
                {
                    Name = binding.Field,
                    Index = binding.Index,
                    Scale = binding.Scale,
                    Kind = ResolveKind(binding),
                })
                .ToList(),
            Payloads = Payloads
                .Select(block => new PayloadSchema
                {
                    Name = block.Name,
                    Fields = block.Fields
                        .Select(binding => new SchemaField
                        {
                            Name = binding.Field,
                            Index = binding.Index,
                            Scale = binding.Scale,
                            Kind = ResolveKind(binding),
                        })
                        .ToList(),
                })
                .ToList(),
        };

    /// <summary>
    /// Container bindings beyond the canonical model (the profile's custom fields),
    /// in wire order — the same order the parser collects them into
    /// <c>ContainerTelemetry.CustomFields</c>.
    /// </summary>
    public IReadOnlyList<FieldBinding> CustomContainerFields()
        => Container
            .Where(binding => !TelemetrySchema.IsKnownContainerField(binding.Field))
            .ToList();

    /// <summary>
    /// Custom field bindings of one payload block (index into <see cref="Payloads"/>),
    /// in wire order; empty when the index is out of range.
    /// </summary>
    public IReadOnlyList<FieldBinding> CustomPayloadFields(int payloadIndex)
    {
        if (payloadIndex < 0 || payloadIndex >= Payloads.Count)
            return Array.Empty<FieldBinding>();

        return Payloads[payloadIndex]
            .Fields
            .Where(binding => !TelemetrySchema.IsKnownPayloadField(binding.Field))
            .ToList();
    }

    /// <summary>
    /// Maps a field's declared type token onto the parser kind. False for anything
    /// outside "int" / "double" / "text" (the profile validator rejects those).
    /// </summary>
    public static bool TryParseFieldType(string? text, out FieldKind kind)
    {
        switch (text?.Trim().ToLowerInvariant())
        {
            case "int": kind = FieldKind.Int; return true;
            case "double": kind = FieldKind.Double; return true;
            case "text": kind = FieldKind.Text; return true;
            default: kind = FieldKind.Text; return false;
        }
    }

    /// <summary>
    /// Wire type of a binding: the declared "type" when present, otherwise the
    /// canonical kind of the name — which is text outside the canonical sets, so an
    /// undeclared custom field carries its value verbatim and never rejects a frame.
    /// </summary>
    public static FieldKind ResolveKind(FieldBinding binding)
        => string.IsNullOrWhiteSpace(binding.Type)
            ? TelemetrySchema.KindOf(binding.Field)
            : TryParseFieldType(binding.Type, out FieldKind kind) ? kind : FieldKind.Text;

    private static string TypeWord(FieldKind kind)
        => kind switch
        {
            FieldKind.Int => "int",
            FieldKind.Double => "double",
            _ => "text",
        };

    private static bool HasBinding(IReadOnlyList<FieldBinding> fields, string name)
        => fields.Any(binding => string.Equals(binding.Field, name, StringComparison.Ordinal));

    /// <summary>Maps a single-character JSON string onto the parser delimiter enum.</summary>
    public static bool TryParseDelimiter(string? text, out FieldDelimiter delimiter)
    {
        delimiter = FieldDelimiter.Comma;

        if (string.IsNullOrEmpty(text) || text.Length != 1)
            return false;

        switch (text[0])
        {
            case ',': delimiter = FieldDelimiter.Comma; return true;
            case ';': delimiter = FieldDelimiter.Semicolon; return true;
            case '|': delimiter = FieldDelimiter.Pipe; return true;
            default: return false;
        }
    }

    private void ValidateWire(List<string> errors)
    {
        if (!TryParseDelimiter(Wire.Delimiter, out _))
            errors.Add($"Wire delimiter '{Wire.Delimiter}' is not supported; use ',', ';' or '|'.");

        if (Wire.RequireFieldCount < 0)
            errors.Add("Wire requireFieldCount must not be negative.");

        string? checksumError = FrameChecksum.ValidateSpec(Wire.Checksum, Wire.RequireFieldCount);
        if (checksumError is not null)
            errors.Add(checksumError);
    }

    private void ValidateStreams(List<string> errors)
    {
        if (Streams.Count == 0)
            return;

        if (Container.Count > 0 || Payloads.Count > 0)
            errors.Add("A profile declares either streams or container/payload blocks, not both.");
        if (Wire.RequireFieldCount != 0)
            errors.Add("Set wire requireFieldCount to 0: each stream has its own length.");
        if (Wire.LegacyLengthGate)
            errors.Add("The legacy length gate cannot be used with streams.");
        if (Wire.Checksum is { LastField: false })
            errors.Add("With streams, set the checksum to lastField.");

        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var exports = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        int position = 0;

        foreach (StreamDefinition stream in Streams)
        {
            position++;
            string name = stream.Name;
            if (string.IsNullOrWhiteSpace(name) || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
                errors.Add($"Stream name '{name}' is empty or not usable in a file name.");
            else if (!names.Add(name))
                errors.Add($"Stream '{name}' is declared more than once.");

            bool hasEquals = !string.IsNullOrEmpty(stream.MatchEquals);
            bool hasSuffix = !string.IsNullOrEmpty(stream.MatchSuffix);
            if (stream.MatchIndex >= 0 && hasEquals == hasSuffix)
                errors.Add($"Stream '{name}' needs exactly one of matchEquals or matchSuffix.");
            else if (stream.MatchIndex < 0 && (hasEquals || hasSuffix))
                errors.Add($"Stream '{name}' has a match value but no matchIndex.");
            else if (stream.MatchIndex < 0 && position < Streams.Count)
                errors.Add($"Stream '{name}' matches every frame, so it must be the last one.");

            if (stream.FieldCount != 0 && stream.FieldCount < stream.RequiredFields)
                errors.Add($"Stream '{name}' fieldCount is smaller than its highest field index.");

            if (!exports.Add(stream.ExportFileName("team")))
                errors.Add($"Stream '{name}' would write the same CSV file as another stream.");

            // A profile file is shared between people: it must not choose a folder.
            if (!string.IsNullOrEmpty(stream.ExportFile)
                && (stream.ExportFile != Path.GetFileName(stream.ExportFile)
                    || stream.ExportFile.Contains(':')
                    || !stream.ExportFile.EndsWith(".csv", StringComparison.OrdinalIgnoreCase)))
                errors.Add($"Stream '{name}' export file must be a plain .csv file name.");

            if (stream.Fields.Count == 0)
                errors.Add($"Stream '{name}' declares no fields.");

            var fieldNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var indexes = new HashSet<int>();
            var roles = new HashSet<string>(StringComparer.Ordinal);

            foreach (StreamField field in stream.Fields)
            {
                if (string.IsNullOrWhiteSpace(field.Name)
                    || field.Name.IndexOfAny([',', '\r', '\n']) >= 0
                    || !fieldNames.Add(field.Name))
                    errors.Add($"Stream '{name}' has an empty, duplicate or comma-carrying field name '{field.Name}'.");

                if (field.Index < 0 || !indexes.Add(field.Index))
                    errors.Add($"Stream '{name}' field '{field.Name}' needs its own non-negative index.");

                if (!TryParseFieldType(field.Type, out _))
                    errors.Add($"Stream '{name}' field '{field.Name}' has unknown type '{field.Type}'.");

                if (field.Role is { } role)
                {
                    if (!FieldRoles.All.Contains(role) || !roles.Add(role))
                        errors.Add($"Stream '{name}' field '{field.Name}' has an unknown or repeated role '{role}'.");
                    else if (FieldRoles.IsNumeric(role) && !field.IsNumeric)
                        errors.Add($"Stream '{name}' field '{field.Name}' needs type int or double for role '{role}'.");
                }
            }
        }
    }

    private void ValidateContainer(List<string> errors)
    {
        // The topology rule: the container is always there — a profile must bind at
        // least one container field, while payload blocks stay optional (0..N).
        if (Container.Count == 0)
        {
            errors.Add("The container block is mandatory; bind at least one container field.");
            return;
        }

        var names = new HashSet<string>(StringComparer.Ordinal);
        var indexes = new HashSet<int>();

        foreach (FieldBinding binding in Container)
        {
            if (string.IsNullOrWhiteSpace(binding.Field))
            {
                errors.Add("A container field declares an empty name.");
                continue;
            }

            ValidateBindingShape(binding, payloadBlockName: null, errors);

            if (binding.Index < 0)
            {
                errors.Add($"Field '{binding.Field}' must declare a non-negative index.");
            }
            else if (Wire.RequireFieldCount > 0 && binding.Index >= Wire.RequireFieldCount)
            {
                errors.Add($"Field '{binding.Field}' is bound at index {binding.Index} " +
                           $"but the wire requires only {Wire.RequireFieldCount} fields.");
            }

            if (!names.Add(binding.Field))
                errors.Add($"Container field '{binding.Field}' is bound more than once.");

            if (binding.Index >= 0 && !indexes.Add(binding.Index))
                errors.Add($"Frame index {binding.Index} is bound more than once in the container.");
        }
    }

    /// <summary>
    /// Shared checks for one field binding beyond index/duplicate rules: CSV-safe
    /// names (the name or label becomes a log column header, so a comma or line break
    /// would corrupt every logged row) and a type that resolves — canonical names must
    /// keep their canonical kind, custom names may declare int / double / text.
    /// </summary>
    private static void ValidateBindingShape(
        FieldBinding binding,
        string? payloadBlockName,
        List<string> errors)
    {
        string scope = payloadBlockName is null ? string.Empty : $" in block '{payloadBlockName}'";
        bool canonical = payloadBlockName is null
            ? TelemetrySchema.IsKnownContainerField(binding.Field)
            : TelemetrySchema.IsKnownPayloadField(binding.Field);

        if (binding.Field.Contains(',') || binding.Field.Contains('\n') || binding.Field.Contains('\r'))
            errors.Add($"Field name '{binding.Field}'{scope} must not contain commas or line breaks.");

        if (!string.IsNullOrWhiteSpace(binding.Label)
            && (binding.Label.Contains(',') || binding.Label.Contains('\n') || binding.Label.Contains('\r')))
        {
            errors.Add($"Label '{binding.Label}' of field '{binding.Field}'{scope} " +
                       "must not contain commas or line breaks.");
        }

        if (string.IsNullOrWhiteSpace(binding.Type))
            return;

        if (!TryParseFieldType(binding.Type, out FieldKind declared))
        {
            errors.Add($"Field '{binding.Field}'{scope} has unknown type '{binding.Type}'; " +
                       "use int, double or text.");
        }
        else if (canonical && declared != TelemetrySchema.KindOf(binding.Field))
        {
            errors.Add($"Field '{binding.Field}'{scope} is a {TypeWord(TelemetrySchema.KindOf(binding.Field))} " +
                       $"field; declared type '{binding.Type.Trim().ToLowerInvariant()}' does not match.");
        }
    }

    private void ValidatePayloads(List<string> errors)
    {
        var blockNames = new HashSet<string>(StringComparer.Ordinal);
        var allIndexes = new HashSet<int>();

        foreach (PayloadBinding block in Payloads)
        {
            if (string.IsNullOrWhiteSpace(block.Name))
            {
                errors.Add("A payload block declares an empty name.");
            }
            else if (!blockNames.Add(block.Name.ToLowerInvariant()))
            {
                errors.Add($"Payload block '{block.Name}' is declared more than once.");
            }

            var names = new HashSet<string>(StringComparer.Ordinal);

            foreach (FieldBinding binding in block.Fields)
            {
                if (string.IsNullOrWhiteSpace(binding.Field))
                {
                    errors.Add($"Payload '{block.Name}' declares an empty field name.");
                    continue;
                }

                ValidateBindingShape(binding, block.Name, errors);

                if (binding.Index < 0)
                {
                    errors.Add($"Field '{binding.Field}' in block '{block.Name}' must declare a non-negative index.");
                }
                else if (Wire.RequireFieldCount > 0 && binding.Index >= Wire.RequireFieldCount)
                {
                    errors.Add($"Field '{binding.Field}' is bound at index {binding.Index} " +
                               $"but the wire requires only {Wire.RequireFieldCount} fields.");
                }

                if (!names.Add(binding.Field))
                    errors.Add($"Payload '{block.Name}' binds field '{binding.Field}' more than once.");

                if (binding.Index >= 0 && !allIndexes.Add(binding.Index))
                    errors.Add($"Frame index {binding.Index} is bound more than once across payloads.");
            }
        }
    }

    private void ValidateCommands(List<string> errors)
    {
        var ids = new HashSet<string>(StringComparer.Ordinal);

        foreach (CommandDefinition command in Commands)
        {
            if (string.IsNullOrWhiteSpace(command.Id))
            {
                errors.Add("A command declares an empty id.");
                continue;
            }

            if (!ids.Add(command.Id))
                errors.Add($"Command id '{command.Id}' is declared more than once.");

            if (string.IsNullOrWhiteSpace(command.Template))
                errors.Add($"Command '{command.Id}' has an empty template.");

            if (command.Separator is not { Length: 1 })
                errors.Add($"Command '{command.Id}' separator must be a single character.");

            if (command.SendCount < 1)
                errors.Add($"Command '{command.Id}' must send at least once.");

            var parameterNames = new HashSet<string>(StringComparer.Ordinal);

            foreach (CommandParameter parameter in command.Parameters)
            {
                if (string.IsNullOrWhiteSpace(parameter.Name))
                    errors.Add($"Command '{command.Id}' declares a parameter without a name.");
                else if (!parameterNames.Add(parameter.Name))
                    errors.Add($"Command '{command.Id}' declares parameter '{parameter.Name}' more than once.");
            }

            foreach (string placeholder in command.Placeholders)
            {
                if (!string.Equals(placeholder, CommandTemplate.TeamPlaceholder, StringComparison.Ordinal)
                    && !parameterNames.Contains(placeholder))
                {
                    errors.Add($"Command '{command.Id}' uses undeclared placeholder '{{{placeholder}}}'.");
                }
            }
        }
    }

    private void ValidateLimits(List<string> errors)
    {
        foreach (FieldLimit limit in Limits)
        {
            if (limit.Min is double low && limit.Max is double high && low > high)
                errors.Add($"Limit for '{limit.Field}' has min {low} above max {high}.");

            if (!string.Equals(limit.Severity, "warn", StringComparison.OrdinalIgnoreCase)
                && !string.Equals(limit.Severity, "danger", StringComparison.OrdinalIgnoreCase))
            {
                errors.Add($"Limit severity '{limit.Severity}' is unknown; use 'warn' or 'danger'.");
            }

            // With streams, a limit names a stream and one of its numeric columns.
            if (Streams.Count > 0)
            {
                StreamDefinition? target = Streams.FirstOrDefault(
                    stream => string.Equals(stream.Name, limit.Scope, StringComparison.OrdinalIgnoreCase));
                if (target is null)
                    errors.Add($"Unknown limit scope '{limit.Scope}'; use a stream name.");
                else if (!target.Fields.Any(column => column.IsNumeric
                             && string.Equals(column.Name, limit.Field, StringComparison.OrdinalIgnoreCase)))
                    errors.Add($"Limit field '{limit.Field}' is not a numeric field of {target.Name}.");
                continue;
            }

            bool isContainer = string.Equals(limit.Scope, "container", StringComparison.OrdinalIgnoreCase);
            PayloadBinding? scopeBlock = Payloads
                .FirstOrDefault(block => string.Equals(block.Name, limit.Scope, StringComparison.OrdinalIgnoreCase));

            if (!isContainer && scopeBlock is null)
            {
                errors.Add($"Unknown limit scope '{limit.Scope}'; use 'container' or a declared payload block name.");
                continue;
            }

            // Canonical names are always eligible; a custom one must be bound by this
            // very scope, so a limit can only ever target a field the frame carries.
            bool known = isContainer
                ? TelemetrySchema.IsKnownContainerField(limit.Field) || HasBinding(Container, limit.Field)
                : TelemetrySchema.IsKnownPayloadField(limit.Field)
                  || HasBinding(scopeBlock!.Fields, limit.Field);

            if (string.IsNullOrWhiteSpace(limit.Field) || !known)
                errors.Add($"Limit field '{limit.Field}' is not a {limit.Scope} field.");
        }
    }

    private void ValidateStates(List<string> errors)
    {
        var values = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (StateDefinition state in States)
        {
            if (string.IsNullOrWhiteSpace(state.Value))
            {
                errors.Add("A software state declares an empty value.");
                continue;
            }

            if (!values.Add(state.Value.Trim()))
                errors.Add($"Software state '{state.Value}' is declared more than once.");

            if (!StateDefinition.Severities.Contains(state.Severity, StringComparer.OrdinalIgnoreCase))
            {
                errors.Add($"Software state '{state.Value}' has unknown severity '{state.Severity}'; " +
                           "use info, success, warn or danger.");
            }
        }
    }
}

/// <summary>Envelope and gate settings of the wire format.</summary>
public sealed record WireProfile
{
    /// <summary>Leading frame marker; may be empty (no header).</summary>
    public string Header { get; init; } = "#";

    /// <summary>Trailing frame marker; may be empty (no footer).</summary>
    public string Footer { get; init; } = "~";

    /// <summary>Field separator: a single character from ',', ';' or '|'.</summary>
    public string Delimiter { get; init; } = ",";

    /// <summary>When true the envelope must be present in full.</summary>
    public bool StrictEnvelope { get; init; }

    /// <summary>Exact field count the firmware emits; 0 disables the length gate.</summary>
    public int RequireFieldCount { get; init; } = 33;

    /// <summary>Reject characters outside printable ASCII (legacy regex gate).</summary>
    public bool RejectNonPrintable { get; init; } = true;

    /// <summary>Opt-in byte-for-byte legacy length gate from the base WinForms parser.</summary>
    public bool LegacyLengthGate { get; init; }

    /// <summary>
    /// Optional checksum declaration. Null (the default) means the reference wire has
    /// none; a mission that appends one enables validation in its profile.
    /// </summary>
    public ChecksumProfile? Checksum { get; init; }

    /// <summary>
    /// Appended to every command sent. Null picks one: nothing when a footer already
    /// ends the command, a carriage return otherwise, so two commands never run together
    /// on a serial port.
    /// </summary>
    public string? CommandTerminator { get; init; }

    /// <summary>The bytes for one command line: header, body, footer and terminator.</summary>
    public string Frame(string body)
        => Header + body + Footer + (CommandTerminator ?? (string.IsNullOrEmpty(Footer) ? "\r" : string.Empty));
}

/// <summary>
/// One field bound to a frame position inside a profile document. Names beyond the
/// canonical container/payload sets are custom fields: they parse, log and graph like
/// any other, at whatever index the mission's firmware appends them.
/// </summary>
public sealed record FieldBinding
{
    /// <summary>Wire field name, e.g. "altitude" or "fuelTemp".</summary>
    public string Field { get; init; } = string.Empty;

    /// <summary>Absolute zero-based index within the split frame.</summary>
    public int Index { get; init; } = -1;

    /// <summary>Wire unit to canonical unit factor (e.g. 0.01 for cm to m); 1 keeps the value as-is.</summary>
    public double Scale { get; init; } = 1.0;

    /// <summary>Documentation of the wire unit (e.g. "cm"); not used in computation.</summary>
    public string Unit { get; init; } = string.Empty;

    /// <summary>Operator-facing label (CSV column header, graph series name); empty keeps <see cref="Field"/>.</summary>
    public string Label { get; init; } = string.Empty;

    /// <summary>Wire type: "int" | "double" | "text". Empty picks the canonical kind
    /// for canonical names and text for custom names — a custom field only rejects
    /// frames when it declares a numeric type and the value will not convert.</summary>
    public string Type { get; init; } = string.Empty;

    /// <summary>Display name for this field: the label when declared, the wire name otherwise.</summary>
    public string DisplayLabel()
        => string.IsNullOrWhiteSpace(Label) ? Field : Label.Trim();
}

/// <summary>A payload block inside a profile document (0..N per mission).</summary>
public sealed record PayloadBinding
{
    /// <summary>Unique block name on the wire, e.g. "sp1"; any non-empty name is allowed.</summary>
    public string Name { get; init; } = string.Empty;

    /// <summary>Optional display name shown in the UI (e.g. "Releasable Payload");
    /// empty falls back to "Payload {n}".</summary>
    public string Label { get; init; } = string.Empty;

    /// <summary>
    /// Optional 3D model of this payload's pod on the twin (.glb, .gltf, .obj or .stl);
    /// resolved and falling back exactly like <see cref="MissionProfile.ContainerModel"/>.
    /// </summary>
    public string? Model { get; init; }

    public IReadOnlyList<FieldBinding> Fields { get; init; } = Array.Empty<FieldBinding>();

    /// <summary>Display name for this payload at its zero-based <paramref name="index"/>.</summary>
    public string DisplayLabel(int index)
        => string.IsNullOrWhiteSpace(Label) ? $"Payload {index + 1}" : Label.Trim();
}

/// <summary>Optional dashboard limit for one canonical field.</summary>
public sealed record FieldLimit
{
    /// <summary>Which frame section the field belongs to: "container" or a declared payload block name.</summary>
    public string Scope { get; init; } = "container";

    public string Field { get; init; } = string.Empty;

    public double? Min { get; init; }

    public double? Max { get; init; }

    /// <summary>"warn" or "danger".</summary>
    public string Severity { get; init; } = "warn";
}

/// <summary>
/// One entry of the profile's software-state catalog: how a wire state token is shown
/// in the status rail. Undeclared tokens keep the raw value and the alert colour, so a
/// state the mission never classified can't pass unnoticed.
/// </summary>
public sealed record StateDefinition
{
    /// <summary>Severity tokens the validator and the Omega theme understand.</summary>
    public static readonly IReadOnlyList<string> Severities = ["info", "success", "warn", "danger"];

    /// <summary>Severity used for values the catalog does not declare.</summary>
    public const string AlertSeverity = "danger";

    /// <summary>Raw wire value, e.g. "LANDED" (matched case-insensitively).</summary>
    public string Value { get; init; } = string.Empty;

    /// <summary>Operator-facing label; empty keeps the raw wire value.</summary>
    public string Label { get; init; } = string.Empty;

    /// <summary>"info" | "success" | "warn" | "danger" — drives the state chip colour.</summary>
    public string Severity { get; init; } = "info";

    /// <summary>The label to show for <paramref name="rawValue"/>.</summary>
    public string DisplayLabel(string rawValue)
        => string.IsNullOrWhiteSpace(Label) ? rawValue : Label.Trim();
}
