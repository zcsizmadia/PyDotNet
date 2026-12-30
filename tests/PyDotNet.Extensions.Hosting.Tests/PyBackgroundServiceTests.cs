using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

using PyDotNet.Exceptions;
using PyDotNet.Native;

using TUnit.Core.Exceptions;

namespace PyDotNet.Extensions.Hosting.Tests;

/// <summary><see cref="PyBackgroundService"/> (#212).</summary>
[NotInParallel]
public sealed class PyBackgroundServiceTests
{
    private const string Worker = """
        import asyncio, pathlib

        async def run_until_cancelled(folder):
            pathlib.Path(folder, "started").touch()
            try:
                await asyncio.sleep(3600)
            except asyncio.CancelledError:
                pathlib.Path(folder, "cancelled").touch()
                raise
            finally:
                await asyncio.sleep(0.2)   # cleanup that itself awaits
                pathlib.Path(folder, "cleaned-up").touch()

        async def finish(folder):
            pathlib.Path(folder, "finished").touch()

        async def fail():
            raise ValueError("boom from the background")
        """;

    private sealed class FolderWorker(string function, string folder, ILogger<FolderWorker> logger)
        : PyBackgroundService("pdn_bg_worker", function, logger)
    {
        protected override object?[] GetArguments() => [folder];
    }

    private static readonly string[] Expected = ["a.one", "b.two"];

    private static string? _dir;

    [Before(Class)]
    public static void SetUpClass()
    {
        if (!PythonLibraryLocator.IsAvailable)
        {
            throw new SkipTestException("Python shared library is unavailable.");
        }

        _dir = Directory.CreateTempSubdirectory("pdn-bg-").FullName;
        File.WriteAllText(Path.Combine(_dir, "pdn_bg_worker.py"), Worker);
    }

    [After(Class)]
    public static void TearDownClass()
    {
        if (_dir is not null)
        {
            Directory.Delete(_dir, recursive: true);
            _dir = null;
        }
    }

    private static IHost Build(Action<IServiceCollection> register, BackgroundServiceExceptionBehavior onError = BackgroundServiceExceptionBehavior.StopHost) =>
        Microsoft.Extensions.Hosting.Host
            .CreateDefaultBuilder()
            .ConfigureLogging(logging => logging.ClearProviders())
            .ConfigureServices(services =>
            {
                _ = services.Configure<HostOptions>(o =>
                {
                    o.ShutdownTimeout = TimeSpan.FromSeconds(30);
                    o.BackgroundServiceExceptionBehavior = onError;
                });
                _ = services.AddPyDotNet(o => o.AdditionalSysPaths.Add(_dir!));
                register(services);
            })
            .Build();

    private static string Folder()
    {
        var folder = Path.Combine(_dir!, Guid.NewGuid().ToString("N"));
        _ = Directory.CreateDirectory(folder);
        return folder;
    }

    private static async Task<bool> Eventually(Func<bool> condition)
    {
        for (var i = 0; i < 200 && !condition(); i++)
        {
            await Task.Delay(50);
        }

        return condition();
    }

    [Test]
    public async Task StoppingTheHost_CancelsTheCoroutine_AndWaitsForItsCleanup()
    {
        var folder = Folder();
        using var host = Build(s => s.AddHostedService(p =>
            new FolderWorker("run_until_cancelled", folder, p.GetRequiredService<ILogger<FolderWorker>>())));

        await host.StartAsync();
        await Assert.That(await Eventually(() => File.Exists(Path.Combine(folder, "started")))).IsTrue();

        await host.StopAsync();

        // Both exist as soon as StopAsync returns: the service waited for the coroutine's
        // except and finally blocks, including the await inside finally.
        await Assert.That(File.Exists(Path.Combine(folder, "cancelled"))).IsTrue();
        await Assert.That(File.Exists(Path.Combine(folder, "cleaned-up"))).IsTrue();
    }

    [Test]
    public async Task ACoroutineThatReturns_StopsOnlyItsService()
    {
        var folder = Folder();
        using var host = Build(s => s.AddHostedService(p =>
            new FolderWorker("finish", folder, p.GetRequiredService<ILogger<FolderWorker>>())));
        var lifetime = host.Services.GetRequiredService<IHostApplicationLifetime>();

        await host.StartAsync();
        await Assert.That(await Eventually(() => File.Exists(Path.Combine(folder, "finished")))).IsTrue();
        await Task.Delay(200);

        await Assert.That(lifetime.ApplicationStopping.IsCancellationRequested).IsFalse();
        await host.StopAsync();
    }

    [Test]
    public async Task ACoroutineThatRaises_StopsTheHost_ByDefault()
    {
        using var host = Build(s => s.AddPyBackgroundService("pdn_bg_worker", "fail"));
        var lifetime = host.Services.GetRequiredService<IHostApplicationLifetime>();

        await host.StartAsync();
        await Assert.That(await Eventually(() => lifetime.ApplicationStopping.IsCancellationRequested)).IsTrue();

        // The host rethrows a background service's exception from StopAsync.
        var ex = await Assert.That(async () => await host.StopAsync()).Throws<PythonException>();
        await Assert.That(ex!.Message).Contains("boom from the background");
    }

    [Test]
    public async Task AddPyBackgroundService_AddsOneServicePerCall()
    {
        var services = new ServiceCollection();
        _ = services.AddLogging();
        _ = services.AddPyBackgroundService("a", "one");
        _ = services.AddPyBackgroundService("b", "two");

        using var provider = services.BuildServiceProvider();
        var workers = provider.GetServices<IHostedService>().OfType<PyBackgroundService>().ToList();

        await Assert.That(workers.Select(w => $"{w.ModuleName}.{w.FunctionName}")).IsEquivalentTo(Expected);
    }
}
