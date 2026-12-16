using System.Diagnostics;
using Nosedive.Core.Protocol;
using Nosedive.Core.Session;

namespace Nosedive.Windows.Shell;

/// <summary>
/// <c>open "Name"</c>: starts an app the user has installed, found by its Start-menu shortcut
/// name, or opens an http(s) link in the default browser. Anything else (paths, commands,
/// arguments) is refused, so the model can't run arbitrary programs through this verb.
/// </summary>
internal sealed class AppLauncher : IAppLauncher
{
    public Task<string> OpenAsync(string target, CancellationToken ct) => Task.Run(() =>
    {
        var name = target.Trim();
        if (Uri.TryCreate(name, UriKind.Absolute, out var uri) && (uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp))
        {
            Start(uri.AbsoluteUri);
            return "opened link";
        }

        if (name.Length == 0 || name.IndexOfAny(['\\', '/', ':', '"', '<', '>', '|', '*', '?', '%', '&', '^']) >= 0)
        {
            throw new InputRefusedException(ClientErrors.BadCommand, "bad_command: open takes an app name or an http(s) link");
        }

        var shortcut = FindShortcut(name) ?? throw new InputRefusedException(ClientErrors.NoTargetApp, $"no_target_app: no Start-menu app called \"{name}\"");
        Start(shortcut);
        return "opened " + Path.GetFileNameWithoutExtension(shortcut);
    }, ct);

    internal static string? FindShortcut(string name)
    {
        string[] roots =
        [
            Environment.GetFolderPath(Environment.SpecialFolder.StartMenu),
            Environment.GetFolderPath(Environment.SpecialFolder.CommonStartMenu),
        ];
        var shortcuts = roots
            .Where(Directory.Exists)
            .SelectMany(r => SafeEnumerate(r))
            .ToList();
        return shortcuts.FirstOrDefault(s => string.Equals(Path.GetFileNameWithoutExtension(s), name, StringComparison.OrdinalIgnoreCase))
            ?? shortcuts.FirstOrDefault(s => Path.GetFileNameWithoutExtension(s).StartsWith(name, StringComparison.OrdinalIgnoreCase));
    }

    private static IEnumerable<string> SafeEnumerate(string root)
    {
        try
        {
            return Directory.EnumerateFiles(root, "*.lnk", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true });
        }
        catch (IOException)
        {
            return [];
        }
    }

    private static void Start(string file)
    {
        using var p = Process.Start(new ProcessStartInfo(file) { UseShellExecute = true });
    }
}
