using System.Globalization;
using System.Text.RegularExpressions;

namespace OwlRec.Core.Services;

// The display release belongs to the Helper, not to the host ABI or the
// signed revision. Limit this channel to stable, beta, and release candidate
// SemVer spellings to keep comparison and tooling identical.
internal sealed partial record TftHelperReleaseVersion(Version Core, int Stage, int Number)
    : IComparable<TftHelperReleaseVersion>
{
    [GeneratedRegex(@"\A((?:0|[1-9][0-9]*)\.(?:0|[1-9][0-9]*)\.(?:0|[1-9][0-9]*))(?:-(beta|rc)(?:\.([1-9][0-9]*))?)?\z",
        RegexOptions.CultureInvariant | RegexOptions.NonBacktracking)]
    private static partial Regex CanonicalPattern();

    internal static TftHelperReleaseVersion? Parse(string? value)
    {
        if (value is not { Length: > 0 and <= 48 }) return null;
        var match = CanonicalPattern().Match(value);
        if (!match.Success || !Version.TryParse(match.Groups[1].Value, out var core)) return null;
        var number = 0;
        if (match.Groups[3].Success &&
            !int.TryParse(match.Groups[3].Value, NumberStyles.None, CultureInfo.InvariantCulture, out number)) return null;
        return new(core, match.Groups[2].Value switch { "beta" => 0, "rc" => 1, _ => 2 }, number);
    }

    public int CompareTo(TftHelperReleaseVersion? other)
    {
        if (other is null) return 1;
        var core = Core.CompareTo(other.Core);
        if (core != 0) return core;
        var stage = Stage.CompareTo(other.Stage);
        return stage != 0 ? stage : Number.CompareTo(other.Number);
    }
}
