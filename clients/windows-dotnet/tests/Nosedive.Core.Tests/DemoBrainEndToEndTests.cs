using System.Diagnostics;
using Nosedive.Core.Logging;
using Nosedive.Core.Protocol;
using Nosedive.Core.Session;

namespace Nosedive.Core.Tests;

/// <summary>
/// End to end against the real Python brain with the scripted Demo model (no keys, no network
/// beyond 127.0.0.1). Set NOSEDIVE_PYTHON to a Python with the brain installed
/// (<c>uv sync</c> in the repo root, then <c>.venv/bin/python</c> or <c>.venv\Scripts\python.exe</c>).
/// Asserts the Demo's actions reach the client and are rendered, never executed.
/// </summary>
public sealed class DemoBrainEndToEndTests
{
    [Fact]
    public async Task Demo_brain_dry_run_is_rendered_not_executed()
    {
        var python = Environment.GetEnvironmentVariable("NOSEDIVE_PYTHON");
        Assert.SkipWhen(string.IsNullOrEmpty(python), "NOSEDIVE_PYTHON is not set: skipping the end-to-end test with the Demo brain");

        var repo = FindRepoRoot();
        var dataDir = Directory.CreateTempSubdirectory("nosedive-e2e");
        var psi = new ProcessStartInfo(python!)
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        foreach (var a in new[] { "-I", Path.Combine(repo, "clients", "scripts", "fake_brain.py"), "--data-dir", dataDir.FullName })
        {
            psi.ArgumentList.Add(a);
        }

        foreach (var k in Brain.ApiKeyEnvironment.AllVariables)
        {
            psi.Environment.Remove(k); // never a real key in tests
        }

        using var brain = Process.Start(psi)!;
        var stderr = brain.StandardError.ReadToEndAsync();
        try
        {
            var first = await brain.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(60));
            if (first is null || !first.StartsWith("PORT ", StringComparison.Ordinal))
            {
                Assert.Fail($"the brain did not start: {first}\n{await stderr.WaitAsync(TimeSpan.FromSeconds(5))}");
            }

            var url = new Uri($"ws://127.0.0.1:{first![5..]}/v1/session");

            var transport = await WebSocketTransport.ConnectAsync(url, CancellationToken.None);
            var input = new RecordingInput();
            var observer = new RecordingObserver();
            var log = new TrafficLog();
            await using var session = new ClientSession(new SessionOptions { MaxFramesPerSecond = 2 }, transport, new FakeScreen(), observer, log, new ScriptedPrompter(false), input);
            var created = await session.StartAsync(CancellationToken.None);
            Assert.Equal("fake:demo", created.Provider);

            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(60));
            var run = Task.Run(() => session.RunAsync(cts.Token));
            await Wait.Until(() => log.Snapshot().Any(e => e.Kind == "screen_frame"));
            session.SubmitText("show me a dry run");
            await Wait.Until(() => observer.Tasks.Any(t => t.State == TaskState.Done), 30_000);

            var lines = observer.Actions.Select(a => a.Line).ToList();
            Assert.Contains("move 640 360", lines);
            Assert.Contains("click 640 360", lines);
            Assert.Contains("type \"hello from Freefall\"", lines);
            Assert.All(observer.Actions, a => Assert.True(a.DryRun));
            Assert.Contains(observer.Said, s => s.Contains("dry run", StringComparison.OrdinalIgnoreCase));
            Assert.Empty(input.Posted); // rendered, never executed
            Assert.All(session.SentResults, r => Assert.True(r.Ok, r.Error));
            Assert.Contains(log.Snapshot(), e => e.Direction == TrafficDirection.ToBrain && e.Destination.StartsWith("fake:demo", StringComparison.Ordinal));

            await cts.CancelAsync();
            await run;
        }
        finally
        {
            brain.StandardInput.Close();
            if (!brain.WaitForExit(5000))
            {
                brain.Kill(entireProcessTree: true);
            }

            dataDir.Delete(recursive: true);
        }
    }

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "clients", "scripts", "fake_brain.py")))
        {
            dir = dir.Parent;
        }

        return dir?.FullName ?? throw new DirectoryNotFoundException("repository root");
    }
}
