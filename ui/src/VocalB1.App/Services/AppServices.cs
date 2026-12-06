using System.IO;
using VocalB1.Core.Abstractions;
using VocalB1.Core.Configuration;
using VocalB1.Core.Scripting;
using VocalB1.Engine.Bridge;

namespace VocalB1.App.Services;

/// <summary>
/// Composition root: explicitly creates and holds all services so the UI layer does not scatter new calls.
/// Zero third-party dependencies — everything uses BCL / system APIs.
/// </summary>
public sealed class AppServices : IAsyncDisposable
{
    public EngineOptions Options { get; }
    public IRenderEngine Engine { get; }
    public IAudioPlayback Playback { get; }

    private AppServices(EngineOptions options, IRenderEngine engine, IAudioPlayback playback)
    {
        Options = options;
        Engine = engine;
        Playback = playback;
    }

    public static AppServices Create()
    {
        var options = EngineOptions.Discover();

        // Prefer the editable configuration inside the repository (ui/engine.settings.json)
        var settingsPath = Path.Combine(options.RepositoryRoot, "ui", "engine.settings.json");
        if (File.Exists(settingsPath))
            options = EngineOptions.Load(settingsPath);

        // Node-graph script sandbox: same interpreter as the engine, sealed archives next to vocal_lib.
        PythonNodeSandbox.Configure(options.PythonPath, options.RepositoryRoot);
        NodeScriptQuarantine.Configure(Path.Combine(options.RepositoryRoot, "quarantine"));

        return new AppServices(
            options,
            new PythonEngineClient(options),
            new MciPlayback());
    }

    /// <summary>
    /// Creates an additional engine instance backed by its own Python process, so several singers can be
    /// rendered in parallel. The caller owns the instance and must dispose it.
    /// </summary>
    public IRenderEngine CreateRenderEngine() => new PythonEngineClient(Options);

    public async ValueTask DisposeAsync()
    {
        if (Playback is IDisposable disposable)
            disposable.Dispose();
        await Engine.DisposeAsync().ConfigureAwait(false);
    }
}
