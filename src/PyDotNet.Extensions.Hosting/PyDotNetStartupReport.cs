namespace PyDotNet.Extensions.Hosting;

/// <summary>
/// What the hosted service found at startup: the installed versions of
/// <see cref="PyDotNetOptions.RequiredPackages"/> and the modules it preloaded. A singleton,
/// read by <see cref="PyDotNetHealthCheck"/>.
/// </summary>
public sealed class PyDotNetStartupReport
{
    private readonly Dictionary<string, string> _packageVersions = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<string> _preloadedModules = [];
    private readonly Lock _sync = new();

    /// <summary>
    /// The installed version of each required package, keyed by package name. Empty until
    /// startup has checked them.
    /// </summary>
    public IReadOnlyDictionary<string, string> PackageVersions
    {
        get
        {
            lock (_sync)
            {
                return new Dictionary<string, string>(_packageVersions, StringComparer.OrdinalIgnoreCase);
            }
        }
    }

    /// <summary>The modules imported at startup, in order.</summary>
    public IReadOnlyList<string> PreloadedModules
    {
        get
        {
            lock (_sync)
            {
                return [.. _preloadedModules];
            }
        }
    }

    internal void AddPackage(string name, string version)
    {
        lock (_sync)
        {
            _packageVersions[name] = version;
        }
    }

    internal void AddPreloadedModule(string module)
    {
        lock (_sync)
        {
            _preloadedModules.Add(module);
        }
    }
}
