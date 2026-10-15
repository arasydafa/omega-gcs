namespace Gcs.Core.Profile;

/// <summary>
/// Rendering and recognition for command templates such as <c>CMD,{team},CX,ON</c>.
///
/// A template is a separator-delimited segment list. <c>{team}</c> is the station's team
/// segment and <c>{name}</c> placeholders are parameters; placeholders always occupy a
/// whole segment. An empty value drops its segment together with the separator, so a
/// station without a team id sends <c>CMD,CX,ON</c> instead of <c>CMD,,CX,ON</c>.
/// </summary>
public static class CommandTemplate
{
    /// <summary>Placeholder name of the station team segment.</summary>
    public const string TeamPlaceholder = "team";

    /// <summary>Splits a template into separator-delimited segments.</summary>
    public static string[] SplitSegments(string template, char separator)
        => template.Split(separator);

    /// <summary>True when the segment is a <c>{name}</c> placeholder; returns its name.</summary>
    public static bool IsPlaceholder(string segment, out string name)
    {
        name = string.Empty;

        if (segment.Length > 2 && segment[0] == '{' && segment[^1] == '}')
        {
            string candidate = segment[1..^1];
            if (candidate.Length > 0 && candidate.IndexOfAny(['{', '}', ',', ' ', '\t']) < 0)
            {
                name = candidate;
                return true;
            }
        }

        return false;
    }

    /// <summary>Placeholder names in template order ("team" plus any parameters).</summary>
    public static IReadOnlyList<string> PlaceholderNames(string template, char separator)
    {
        var names = new List<string>();

        foreach (string segment in SplitSegments(template, separator))
        {
            if (IsPlaceholder(segment, out string name))
                names.Add(name);
        }

        return names;
    }

    /// <summary>
    /// Renders a template into a concrete command line. Placeholders take their value
    /// from <paramref name="arguments"/> (<c>{team}</c> from <paramref name="teamId"/>);
    /// segments whose value is empty are dropped together with their separator.
    /// </summary>
    public static string Render(
        string template,
        char separator,
        string? teamId,
        IReadOnlyDictionary<string, string>? arguments = null)
    {
        var segments = new List<string>();

        foreach (string segment in SplitSegments(template, separator))
        {
            if (!IsPlaceholder(segment, out string name))
            {
                segments.Add(segment);
                continue;
            }

            string value = Resolve(name, teamId, arguments);
            if (value.Length > 0)
                segments.Add(value);
        }

        return string.Join(separator.ToString(), segments);
    }

    /// <summary>
    /// Pre-fills a typed line for the command palette: literals stay, <c>{team}</c>
    /// takes the station token (dropped when the station has none) and each parameter
    /// becomes an empty slot — <c>CMD,{team},ST,{time}</c> drafts as <c>CMD,2722,ST,</c>
    /// so the operator types the value after the last separator and the line only
    /// matches once every slot is filled.
    /// </summary>
    public static string RenderDraft(string template, char separator, string? teamId)
    {
        var segments = new List<string>();

        foreach (string segment in SplitSegments(template, separator))
        {
            if (!IsPlaceholder(segment, out string name))
            {
                segments.Add(segment);
                continue;
            }

            if (string.Equals(name, TeamPlaceholder, StringComparison.Ordinal))
            {
                if (!string.IsNullOrEmpty(teamId))
                    segments.Add(teamId);
                continue;
            }

            // Parameter slot: an empty segment the operator fills in before sending.
            segments.Add(string.Empty);
        }

        return string.Join(separator.ToString(), segments);
    }

    /// <summary>
    /// Matches a typed command line against a template. The <c>{team}</c> segment must
    /// equal the station team (and may be absent entirely when the station has no team);
    /// parameter placeholders capture exactly one non-empty segment each. Returns false
    /// on any mismatch or trailing segment.
    /// </summary>
    public static bool TryMatch(
        string template,
        char separator,
        string typed,
        string? teamId,
        out Dictionary<string, string> arguments)
    {
        arguments = new Dictionary<string, string>(StringComparer.Ordinal);

        string[] pattern = SplitSegments(template, separator);
        string[] actual = typed.Split(separator);

        int j = 0;

        for (int i = 0; i < pattern.Length; i++)
        {
            if (IsPlaceholder(pattern[i], out string name))
            {
                if (string.Equals(name, TeamPlaceholder, StringComparison.Ordinal))
                {
                    // A configured station expects its team token in that position; a
                    // team-less station accepts the template rendered without it.
                    if (!string.IsNullOrEmpty(teamId))
                    {
                        if (j >= actual.Length || !string.Equals(actual[j], teamId, StringComparison.Ordinal))
                            return false;
                        j++;
                    }

                    continue;
                }

                if (j >= actual.Length || actual[j].Length == 0 || arguments.ContainsKey(name))
                    return false;

                arguments[name] = actual[j];
                j++;
                continue;
            }

            if (j >= actual.Length || !string.Equals(actual[j], pattern[i], StringComparison.Ordinal))
                return false;

            j++;
        }

        return j == actual.Length;
    }

    private static string Resolve(string name, string? teamId, IReadOnlyDictionary<string, string>? arguments)
    {
        if (string.Equals(name, TeamPlaceholder, StringComparison.Ordinal))
            return teamId ?? string.Empty;

        return arguments is not null && arguments.TryGetValue(name, out string? value)
            ? value ?? string.Empty
            : string.Empty;
    }
}
