using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

using PyDotNet.Native;
using PyDotNet.Runtime;

using TUnit.Core.Exceptions;

namespace PyDotNet.Extensions.Hosting.Tests;

/// <summary>
/// PreloadModules, RequiredPackages and option validation at startup (#212).
/// <para>
/// Each test gets a directory holding a fake installed distribution (<c>pdnfake</c> 1.2.3,
/// as a <c>.dist-info</c> folder <c>importlib.metadata</c> finds on <c>sys.path</c>) and two
/// modules, so nothing depends on which real packages the CI Python has.
/// </para>
/// </summary>
[NotInParallel]
public sealed class StartupChecksTests
{
    private static void RequirePython()
    {
        if (!PythonLibraryLocator.IsAvailable)
        {
            throw new SkipTestException(
                "Python shared library is unavailable. Set PYDOTNET_PYTHON_LIBRARY or install Python 3.x.");
        }
    }

    private static string CreateSitePackages()
    {
        var dir = Path.Combine(Path.GetTempPath(), "pdn-startup-" + Guid.NewGuid().ToString("N"));
        var distInfo = Directory.CreateDirectory(Path.Combine(dir, "pdnfake-1.2.3.dist-info"));
        File.WriteAllText(
            Path.Combine(distInfo.FullName, "METADATA"),
            "Metadata-Version: 2.1\nName: pdnfake\nVersion: 1.2.3\n");
        File.WriteAllText(Path.Combine(dir, "pdn_preload_ok.py"), "LOADED = True\n");
        File.WriteAllText(Path.Combine(dir, "pdn_preload_broken.py"), "raise RuntimeError('model file missing')\n");
        return dir;
    }

    private static IHost BuildHost(string sitePackages, Action<PyDotNetOptions> configure)
    {
        return Microsoft.Extensions.Hosting.Host
            .CreateDefaultBuilder()
            .ConfigureServices(services =>
            {
                _ = services.AddPyDotNet(options =>
                {
                    options.AsyncShutdownTimeout = TimeSpan.FromSeconds(5);
                    options.AdditionalSysPaths.Add(sitePackages);
                    configure(options);
                });
                _ = services.AddHealthChecks().AddPyDotNet();
            })
            .Build();
    }

    [Test]
    public async Task Startup_ChecksPackages_PreloadsModules_AndReportsThem()
    {
        RequirePython();
        var site = CreateSitePackages();
        try
        {
            using var host = BuildHost(site, options =>
            {
                options.RequiredPackages.Add("pdnfake>=1.2,<2");
                options.RequiredPackages.Add("PDNFake~=1.2.0");
                options.PreloadModules.Add("pdn_preload_ok");
            });

            await host.StartAsync();
            try
            {
                using (var interpreter = PyRuntime.CreateInterpreter())
                {
                    using var loaded = interpreter.Evaluate("'pdn_preload_ok' in __import__('sys').modules");
                    await Assert.That(loaded.As<bool>()).IsTrue();
                }

                var report = host.Services.GetRequiredService<PyDotNetStartupReport>();
                await Assert.That(report.PackageVersions["pdnfake"]).IsEqualTo("1.2.3");
                await Assert.That(report.PreloadedModules).IsEquivalentTo(["pdn_preload_ok"]);

                var health = await host.Services.GetRequiredService<HealthCheckService>().CheckHealthAsync();
                var data = health.Entries[PyDotNetHealthCheck.DefaultName].Data;
                await Assert.That(data["package:pdnfake"]).IsEqualTo("1.2.3");
                await Assert.That(data["preloadedModules"]).IsEqualTo("pdn_preload_ok");
            }
            finally
            {
                await host.StopAsync();
            }
        }
        finally
        {
            Directory.Delete(site, recursive: true);
        }
    }

    [Test]
    [Arguments("pdnmissing", "'pdnmissing' is not installed")]
    [Arguments("pdnfake>=2", "'pdnfake' 1.2.3 is installed, but 'pdnfake>=2' is required")]
    [Arguments("pdnfake==1.3.*", "'pdnfake==1.3.*' is required")]
    public async Task Startup_FailsOnAnUnmetRequirement_AndReleasesTheRuntime(string requirement, string expected)
    {
        RequirePython();
        var site = CreateSitePackages();
        try
        {
            using var host = BuildHost(site, options => options.RequiredPackages.Add(requirement));

            var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => host.StartAsync());

            await Assert.That(ex!.Message).Contains(expected);
            await Assert.That(PyRuntime.State).IsNotEqualTo(PyRuntimeState.Running);
        }
        finally
        {
            Directory.Delete(site, recursive: true);
        }
    }

    [Test]
    public async Task Startup_FailsWhenAPreloadedModuleFailsToImport()
    {
        RequirePython();
        var site = CreateSitePackages();
        try
        {
            using var host = BuildHost(site, options => options.PreloadModules.Add("pdn_preload_broken"));

            var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => host.StartAsync());

            await Assert.That(ex!.Message).Contains("pdn_preload_broken");
            await Assert.That(ex.Message).Contains("model file missing");
            await Assert.That(PyRuntime.State).IsNotEqualTo(PyRuntimeState.Running);
        }
        finally
        {
            Directory.Delete(site, recursive: true);
        }
    }

    [Test]
    public async Task Startup_ValidatesOptions_NamingTheSetting()
    {
        // Validation runs before any hosted service, so this needs no Python.
        using var host = Microsoft.Extensions.Hosting.Host
            .CreateDefaultBuilder()
            .ConfigureServices(services => services.AddPyDotNet(options =>
            {
                options.MaximumConcurrentAsyncOperations = 0;
                options.RequiredPackages.Add("numpy>=two");
                options.PreloadModules.Add(" ");
            }))
            .Build();

        var ex = await Assert.ThrowsAsync<OptionsValidationException>(() => host.StartAsync());

        await Assert.That(ex!.Message).Contains("MaximumConcurrentAsyncOperations");
        await Assert.That(ex.Message).Contains("numpy>=two");
        await Assert.That(ex.Message).Contains("PreloadModules");
        await Assert.That(PyRuntime.State).IsNotEqualTo(PyRuntimeState.Running);
    }

    [Test]
    public async Task Validation_IgnoresRuntimeSettings_WhenTheHostDoesNotInitialize()
    {
        using var host = Microsoft.Extensions.Hosting.Host
            .CreateDefaultBuilder()
            .ConfigureServices(services => services.AddPyDotNet(options =>
            {
                options.InitializeOnStartup = false;
                options.MaximumConcurrentAsyncOperations = 0;
            }))
            .Build();

        await host.StartAsync();
        await host.StopAsync();
    }
}
