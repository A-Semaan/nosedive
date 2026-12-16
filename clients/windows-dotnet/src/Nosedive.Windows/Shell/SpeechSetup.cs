using System.Diagnostics;
using System.IO;
using Nosedive.Core.Brain;

namespace Nosedive.Windows.Shell;

/// <summary>
/// Runs the brain's speech-model commands for Settings → Voice: checks a model, sets up the speech
/// engine (uv into Python 3.13 with the local-stt extra) and downloads the model with progress.
/// </summary>
internal static class SpeechSetup
{
    public sealed record Step(string Text, double? Fraction);

    /// <summary>Where the brain keeps speech models (local_speech.models_root on Windows).</summary>
    public static string ModelsRoot =>
        Environment.GetEnvironmentVariable("FREEFALL_MODELS_DIR") is { Length: > 0 } custom
            ? custom
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".freefall", "models");

    public static async Task<SpeechModelState> StatusAsync(string executable, string? workingDirectory, string spec, CancellationToken ct)
    {
        var lines = new List<string>();
        try
        {
            var code = await RunAsync(executable, SpeechModels.ModelArguments(executable, "status", spec), workingDirectory, lines.Add, ct);
            return code == 0 ? SpeechModels.ParseStatus(lines, spec) : SpeechModelState.Unknown;
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException or IOException)
        {
            return SpeechModelState.Unknown;
        }
    }

    /// <summary>Sets up the engine if needed and downloads <paramref name="spec"/>. Returns null when ready, or why not.</summary>
    public static async Task<string?> InstallAsync(string executable, string? workingDirectory, string spec, IProgress<Step> progress, CancellationToken ct)
    {
        var model = SpeechModels.Find(spec);
        if (model is null)
        {
            return $"{spec} isn't a model Nosedive can download.";
        }

        if (FreeMegabytes() is { } free && free < model.SizeMb + 400)
        {
            return $"Not enough disk space: {model.Name} needs about {model.SizeMb + 400} MB and {free} MB is free.";
        }

        try
        {
            progress.Report(new Step("Checking the speech engine…", null));
            var state = await StatusAsync(executable, workingDirectory, spec, ct);
            if (state is SpeechModelState.WrongPython or SpeechModelState.NeedsRuntime or SpeechModelState.Unknown)
            {
                if (!SpeechModels.UsesUv(executable))
                {
                    return "The speech engine needs the brain on Python 3.12 or 3.13 with the local-stt extra. Set the brain command to uv to let Nosedive set it up.";
                }

                progress.Report(new Step($"Setting up the speech engine (Python {SpeechModels.SpeechPython}, about 120 MB)…", null));
                var log = new List<string>();
                var code = await RunAsync(executable, SpeechModels.PrepareArguments(), workingDirectory, log.Add, ct);
                if (code != 0)
                {
                    return "Setting up the speech engine failed: " + string.Join(' ', log.TakeLast(3));
                }
            }

            if (state == SpeechModelState.Ready)
            {
                return null;
            }

            progress.Report(new Step($"Downloading {model.Name} ({model.SizeMb} MB)…", 0));
            string? error = null;
            var done = false;
            var exit = await RunAsync(executable, SpeechModels.ModelArguments(executable, "install", spec), workingDirectory, line =>
            {
                var (fraction, finished, why) = SpeechModels.ParseInstallLine(line);
                if (fraction is { } f && !finished)
                {
                    progress.Report(new Step($"Downloading {model.Name}: {f:P0} of {model.SizeMb} MB", f));
                }

                if (finished)
                {
                    done = true;
                    error = why;
                }
            }, ct);
            return done ? error : $"The download stopped (exit code {exit}). Click Download to try again.";
        }
        catch (OperationCanceledException)
        {
            DeletePartialFiles();
            throw;
        }
    }

    /// <summary>
    /// A Windows process kill skips the brain's cleanup, which deletes the half-written file on
    /// cancel; remove those here (they are named <c>&lt;file&gt;.&lt;random&gt;.part</c>).
    /// </summary>
    public static void DeletePartialFiles()
    {
        try
        {
            if (!Directory.Exists(ModelsRoot))
            {
                return;
            }

            foreach (var part in Directory.EnumerateFiles(ModelsRoot, "*.part", SearchOption.AllDirectories))
            {
                File.Delete(part);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Left for the next cancel or download to clean up.
        }
    }

    private static long? FreeMegabytes()
    {
        try
        {
            var root = Path.GetPathRoot(Path.GetFullPath(ModelsRoot));
            return root is null ? null : new DriveInfo(root).AvailableFreeSpace / 1_000_000;
        }
        catch (Exception e) when (e is IOException or ArgumentException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static async Task<int> RunAsync(string executable, IReadOnlyList<string> args, string? workingDirectory, Action<string> onLine, CancellationToken ct)
    {
        var psi = new ProcessStartInfo(executable)
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
            WorkingDirectory = workingDirectory ?? Environment.CurrentDirectory,
        };
        foreach (var a in args)
        {
            psi.ArgumentList.Add(a);
        }

        foreach (var name in ApiKeyEnvironment.AllVariables)
        {
            psi.Environment.Remove(name);
        }

        psi.Environment["PYTHONUNBUFFERED"] = "1";
        psi.Environment["PYTHONUTF8"] = "1";
        using var p = new Process { StartInfo = psi };
        p.OutputDataReceived += (_, e) =>
        {
            if (e.Data is not null)
            {
                onLine(e.Data);
            }
        };
        p.ErrorDataReceived += (_, e) =>
        {
            if (e.Data is not null)
            {
                onLine(e.Data);
            }
        };
        p.Start();
        p.BeginOutputReadLine();
        p.BeginErrorReadLine();
        try
        {
            await p.WaitForExitAsync(ct);
        }
        catch (OperationCanceledException)
        {
            try
            {
                p.Kill(entireProcessTree: true);
            }
            catch (InvalidOperationException)
            {
            }

            throw;
        }

        return p.ExitCode;
    }
}
