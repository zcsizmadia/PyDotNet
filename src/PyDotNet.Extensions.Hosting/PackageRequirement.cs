using System.Globalization;
using System.Text.RegularExpressions;

namespace PyDotNet.Extensions.Hosting;

/// <summary>
/// A parsed entry of <see cref="PyDotNetOptions.RequiredPackages"/>: a distribution name and
/// optional version specifiers, such as <c>numpy&gt;=2,&lt;3</c>.
/// </summary>
/// <remarks>
/// A deliberate subset of PEP 440 and PEP 508, enough for a startup check: the operators
/// <c>==</c>, <c>!=</c>, <c>&gt;=</c>, <c>&lt;=</c>, <c>&gt;</c>, <c>&lt;</c> and <c>~=</c>,
/// and <c>==X.Y.*</c> wildcards. Versions are compared on their release numbers
/// (<c>2.1.3</c>); pre-release, post-release and local tags are ignored. Extras and
/// environment markers aren't accepted.
/// </remarks>
internal sealed partial class PackageRequirement
{
    private PackageRequirement(string text, string name, IReadOnlyList<(string Op, string Version)> specifiers)
    {
        Text = text;
        Name = name;
        Specifiers = specifiers;
    }

    public string Text { get; }

    public string Name { get; }

    public IReadOnlyList<(string Op, string Version)> Specifiers { get; }

    [GeneratedRegex(@"^\s*(?<name>[A-Za-z0-9](?:[A-Za-z0-9._-]*[A-Za-z0-9])?)\s*(?<specs>.*?)\s*$")]
    private static partial Regex RequirementPattern();

    [GeneratedRegex(@"^\s*(?<op>~=|==|!=|>=|<=|>|<)\s*(?<version>\d+(?:\.\d+)*(?:\.\*)?)\s*$")]
    private static partial Regex SpecifierPattern();

    [GeneratedRegex(@"^\d+(?:\.\d+)*")]
    private static partial Regex ReleasePattern();

    /// <summary>Parses <paramref name="text"/>, or returns an error message.</summary>
    public static bool TryParse(string? text, out PackageRequirement? requirement, out string? error)
    {
        requirement = null;
        error = null;

        var match = text is null ? null : RequirementPattern().Match(text);
        if (match is null || !match.Success)
        {
            error = $"'{text}' is not a package requirement such as 'numpy' or 'numpy>=2'.";
            return false;
        }

        var specifiers = new List<(string, string)>();
        var specs = match.Groups["specs"].Value;
        if (specs.Length > 0)
        {
            foreach (var part in specs.Split(','))
            {
                var spec = SpecifierPattern().Match(part);
                if (!spec.Success)
                {
                    error = $"'{text}': '{part.Trim()}' is not a supported version specifier. "
                        + "Use ==, !=, >=, <=, >, < or ~= with a numeric version, such as 'numpy>=2,<3'.";
                    return false;
                }

                var op = spec.Groups["op"].Value;
                var version = spec.Groups["version"].Value;
                if (version.EndsWith(".*", StringComparison.Ordinal) && op is not ("==" or "!="))
                {
                    error = $"'{text}': a '.*' wildcard only works with == and !=.";
                    return false;
                }

                if (op == "~=" && !version.Contains('.', StringComparison.Ordinal))
                {
                    error = $"'{text}': ~= needs at least two version parts, such as '~=2.1'.";
                    return false;
                }

                specifiers.Add((op, version));
            }
        }

        requirement = new PackageRequirement(text!.Trim(), match.Groups["name"].Value, specifiers);
        return true;
    }

    /// <summary>Whether <paramref name="installedVersion"/> satisfies every specifier.</summary>
    public bool IsSatisfiedBy(string installedVersion)
    {
        var installed = Release(installedVersion);
        foreach (var (op, version) in Specifiers)
        {
            bool ok;
            if (version.EndsWith(".*", StringComparison.Ordinal))
            {
                var prefix = Release(version[..^2]);
                var matches = installed.Length >= prefix.Length
                    && installed.AsSpan(0, prefix.Length).SequenceEqual(prefix);
                ok = op == "==" ? matches : !matches;
            }
            else
            {
                var wanted = Release(version);
                var cmp = Compare(installed, wanted);
                ok = op switch
                {
                    "==" => cmp == 0,
                    "!=" => cmp != 0,
                    ">=" => cmp >= 0,
                    "<=" => cmp <= 0,
                    ">" => cmp > 0,
                    "<" => cmp < 0,
                    // ~=2.1.3 means >=2.1.3 and ==2.1.*.
                    _ => cmp >= 0
                        && installed.Length >= wanted.Length - 1
                        && installed.AsSpan(0, wanted.Length - 1).SequenceEqual(wanted.AsSpan(0, wanted.Length - 1)),
                };
            }

            if (!ok)
            {
                return false;
            }
        }

        return true;
    }

    private static int[] Release(string version)
    {
        var match = ReleasePattern().Match(version);
        return match.Success
            ? [.. match.Value.Split('.').Select(p => int.TryParse(p, NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : int.MaxValue)]
            : [];
    }

    // Missing trailing parts compare as zero, so 2 == 2.0 == 2.0.0, as PEP 440 has it.
    private static int Compare(int[] a, int[] b)
    {
        for (var i = 0; i < Math.Max(a.Length, b.Length); i++)
        {
            var x = i < a.Length ? a[i] : 0;
            var y = i < b.Length ? b[i] : 0;
            if (x != y)
            {
                return x.CompareTo(y);
            }
        }

        return 0;
    }
}
