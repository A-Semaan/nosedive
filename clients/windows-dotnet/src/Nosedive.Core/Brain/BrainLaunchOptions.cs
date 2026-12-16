using System.Globalization;

namespace Nosedive.Core.Brain;

/// <summary>
/// How Nosedive starts the Python brain. By default it runs <c>uv run freefall serve</c> in the
/// repository checkout; <see cref="Executable"/> can point at an installed <c>freefall.exe</c> or a python.
/// </summary>
public sealed record BrainLaunchOptions
{
    /// <summary><c>uv</c>, <c>freefall</c>, or a full path to python.exe / freefall.exe.</summary>
    public string Executable { get; init; } = "uv";

    /// <summary>Folder to run in: the Nosedive checkout when using uv.</summary>
    public string? WorkingDirectory { get; init; }

    public int Port { get; init; } = 8765;

    public ProviderSpec Provider { get; init; } = ProviderSpec.Demo;

    /// <summary>Decider for the safety gate; null = the brain's default. The Demo uses the scripted decider.</summary>
    public string? Decider { get; init; }

    /// <summary>Speech-to-text; null = the brain's default.</summary>
    public string? SpeechToText { get; init; }

    public string BrainUrl => string.Create(CultureInfo.InvariantCulture, $"ws://127.0.0.1:{Port}/v1/session");

    /// <summary>The command-line arguments, as a list (never a single shell string).</summary>
    public IReadOnlyList<string> BuildArguments()
    {
        var args = new List<string>();
        var exe = Path.GetFileNameWithoutExtension(Executable.Replace('\\', '/')).ToLowerInvariant();
        if (exe == "uv")
        {
            args.AddRange(["run", "--frozen", "--no-dev", "freefall"]);
        }
        else if (exe.StartsWith("python", StringComparison.Ordinal))
        {
            args.AddRange(["-I", "-m", "freefall"]);
        }

        args.AddRange(["serve", "--host", "127.0.0.1", "--port", Port.ToString(CultureInfo.InvariantCulture), "--provider", Provider.ToString()]);
        var decider = Decider ?? (Provider == ProviderSpec.Demo ? "fake" : null);
        if (decider is not null)
        {
            args.AddRange(["--decider", decider]);
        }

        var stt = SpeechToText ?? (Provider == ProviderSpec.Demo ? "fake:search" : null);
        if (stt is not null)
        {
            args.AddRange(["--stt", stt]);
        }

        return args;
    }
}
