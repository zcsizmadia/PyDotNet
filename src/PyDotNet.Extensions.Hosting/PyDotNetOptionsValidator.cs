using Microsoft.Extensions.Options;

namespace PyDotNet.Extensions.Hosting;

/// <summary>
/// Validates <see cref="PyDotNetOptions"/> when the host starts, so a bad setting fails
/// startup with the setting named instead of failing at initialization or at the first
/// request.
/// </summary>
internal sealed class PyDotNetOptionsValidator : IValidateOptions<PyDotNetOptions>
{
    public ValidateOptionsResult Validate(string? name, PyDotNetOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var failures = new List<string>();

        foreach (var module in options.PreloadModules)
        {
            if (string.IsNullOrWhiteSpace(module))
            {
                failures.Add("PreloadModules contains an empty module name.");
            }
        }

        foreach (var requirement in options.RequiredPackages)
        {
            if (!PackageRequirement.TryParse(requirement, out _, out var error))
            {
                failures.Add($"RequiredPackages: {error}");
            }
        }

        // The runtime settings only matter when this host initializes the runtime. Only the
        // checks that don't touch the file system run here: a validator runs on every read
        // of the options, not just at startup, and whether a virtual environment path exists
        // depends on the machine reading them. Initialize checks the paths, naming the
        // setting, when it runs.
        if (options.InitializeOnStartup)
        {
            if (options.MaximumConcurrentAsyncOperations < 1)
            {
                failures.Add(
                    $"MaximumConcurrentAsyncOperations must be at least 1, but is {options.MaximumConcurrentAsyncOperations}.");
            }

            if (options.AsyncShutdownTimeout <= TimeSpan.Zero)
            {
                failures.Add($"AsyncShutdownTimeout must be positive, but is {options.AsyncShutdownTimeout}.");
            }

            if (options.Isolation is not null)
            {
                try
                {
                    options.Isolation.ToIsolationOptions().Validate();
                }
                catch (ArgumentException ex)
                {
                    failures.Add($"Isolation: {ex.Message}");
                }
            }
        }

        return failures.Count == 0
            ? ValidateOptionsResult.Success
            : ValidateOptionsResult.Fail(failures);
    }
}
