using System.Text.Json.Serialization;

namespace Gcs.Core.Profile;

/// <summary>A parameter slot of a command template, e.g. the time value of ST.</summary>
public sealed record CommandParameter
{
    /// <summary>Placeholder name used inside the template, without braces.</summary>
    public string Name { get; init; } = string.Empty;

    /// <summary>Human label for palettes and prompts.</summary>
    public string Label { get; init; } = string.Empty;

    /// <summary>Required parameters must carry a non-empty value before sending.</summary>
    public bool Required { get; init; } = true;
}

/// <summary>
/// One mission command, defined by a wire template instead of hard-coded strings.
/// The app keys its reactions off <see cref="Id"/>; the wire form, segment separator,
/// send count and confirmation flag come from the mission profile.
/// </summary>
public sealed record CommandDefinition
{
    /// <summary>Stable identifier, e.g. "flightOn". App reactions key off this.</summary>
    public string Id { get; init; } = string.Empty;

    /// <summary>Human label for palettes and menus.</summary>
    public string Label { get; init; } = string.Empty;

    /// <summary>Wire template, e.g. "CMD,{team},CX,ON".</summary>
    public string Template { get; init; } = string.Empty;

    /// <summary>Segment separator inside the template (single character).</summary>
    public string Separator { get; init; } = ",";

    /// <summary>How many times the framed payload is written to the link (legacy: 5, ST: 1).</summary>
    public int SendCount { get; init; } = 5;

    /// <summary>
    /// Ask the operator before sending. Left out, a mission-defined command asks.
    /// Safety-critical ids (flight, release, reset) ask even when this is false; see
    /// <see cref="CommandSafety"/>.
    /// </summary>
    public bool? Confirm { get; init; }

    public IReadOnlyList<CommandParameter> Parameters { get; init; } = Array.Empty<CommandParameter>();

    /// <summary><see cref="Separator"/> as a char; falls back to ','.</summary>
    [JsonIgnore]
    public char SeparatorChar => Separator is { Length: 1 } ? Separator[0] : ',';

    /// <summary>Placeholder names in template order ("team" plus declared parameters).</summary>
    [JsonIgnore]
    public IReadOnlyList<string> Placeholders => CommandTemplate.PlaceholderNames(Template, SeparatorChar);

    /// <summary>Renders the template for the given station team and arguments.</summary>
    public string Render(string? teamId, IReadOnlyDictionary<string, string>? arguments = null)
        => CommandTemplate.Render(Template, SeparatorChar, teamId, arguments);

    /// <summary>Palette draft line for this command (parameters as empty slots).</summary>
    public string Draft(string? teamId)
        => CommandTemplate.RenderDraft(Template, SeparatorChar, teamId);

    /// <summary>Matches a typed command line; captured parameters land in <paramref name="arguments"/>.</summary>
    public bool TryMatch(string typed, string? teamId, out Dictionary<string, string> arguments)
        => CommandTemplate.TryMatch(Template, SeparatorChar, typed, teamId, out arguments);

    /// <summary>True when every required parameter carries a non-empty value.</summary>
    public bool ArgumentsValid(IReadOnlyDictionary<string, string> arguments)
    {
        foreach (CommandParameter parameter in Parameters)
        {
            if (!parameter.Required)
                continue;

            if (!arguments.TryGetValue(parameter.Name, out string? value) || string.IsNullOrWhiteSpace(value))
                return false;
        }

        return true;
    }
}
