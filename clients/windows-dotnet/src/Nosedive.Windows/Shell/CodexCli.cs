using System.Diagnostics;
using Nosedive.Core.Brain;

namespace Nosedive.Windows.Shell;

/// <summary>
/// "Sign in with ChatGPT": OpenAI's Codex CLI owns the OAuth sign-in and the tokens
/// (in %USERPROFILE%\.codex); Nosedive only starts <c>codex login</c> in its own console
/// window and reads <c>codex login status</c>. Nosedive never sees or stores the tokens.
/// The brain then plans through the signed-in Codex with the <c>chatgpt:</c> model.
/// </summary>
internal static class CodexCli
{
    public const string InstallCommand = "npm install -g @openai/codex";

    public static string? Find()
    {
        // The Codex inside OpenAI's VS Code / Cursor extension, newest first (the brain looks there too).
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        foreach (var root in new[] { ".vscode", ".vscode-insiders", ".cursor", ".windsurf" })
        {
            var extensions = Path.Combine(home, root, "extensions");
            if (!Directory.Exists(extensions))
            {
                continue;
            }

            var exe = Directory.EnumerateDirectories(extensions, "openai.chatgpt-*")
                .OrderByDescending(d => d, StringComparer.OrdinalIgnoreCase)
                .Select(d => Path.Combine(d, "bin"))
                .Where(Directory.Exists)
                .SelectMany(b => Directory.EnumerateDirectories(b, "windows-*"))
                .Select(d => Path.Combine(d, "codex.exe"))
                .FirstOrDefault(File.Exists);
            if (exe is not null)
            {
                return exe;
            }
        }

        var path = Environment.GetEnvironmentVariable("PATH") ?? "";
        foreach (var dir in path.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            foreach (var name in new[] { "codex.cmd", "codex.exe" })
            {
                var candidate = Path.Combine(dir, name);
                if (File.Exists(candidate))
                {
                    return candidate;
                }
            }
        }

        return null;
    }

    public static async Task<CodexSignIn> StatusAsync(CancellationToken ct)
    {
        var codex = Find();
        if (codex is null)
        {
            return CodexSignIn.NotInstalled;
        }

        try
        {
            using var p = Process.Start(new ProcessStartInfo(codex, ["login", "status"])
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
                WorkingDirectory = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            });
            if (p is null)
            {
                return CodexSignIn.Unknown;
            }

            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(15));
            var stdout = p.StandardOutput.ReadToEndAsync(timeout.Token);
            var stderr = p.StandardError.ReadToEndAsync(timeout.Token);
            await p.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
            return CodexLoginStatus.Classify(p.ExitCode, await stdout.ConfigureAwait(false) + "\n" + await stderr.ConfigureAwait(false));
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException or OperationCanceledException or IOException)
        {
            return CodexSignIn.Unknown;
        }
    }

    /// <summary>Opens a console running <c>codex login</c>; it opens the browser for the ChatGPT sign-in.</summary>
    public static void StartLogin()
    {
        var codex = Find() ?? throw new InvalidOperationException("The Codex CLI isn't installed. Run: " + InstallCommand);
        using var p = Process.Start(new ProcessStartInfo("cmd.exe")
        {
            // /k keeps the console open so the user sees Codex's result; cmd's quoting: /k ""path" login".
            Arguments = $"/k \"\"{codex}\" login\"",
            UseShellExecute = true,
            WorkingDirectory = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
        });
    }
}
