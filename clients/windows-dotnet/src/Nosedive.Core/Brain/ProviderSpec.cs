namespace Nosedive.Core.Brain;

/// <summary>
/// A model choice as the brain names it: <c>vendor:model</c> (e.g. <c>openai:gpt-5.2</c>,
/// <c>anthropic:claude-opus-5-5</c>, <c>ollama:qwen3-vl</c>, <c>fake:demo</c>).
/// </summary>
public sealed record ProviderSpec(string Vendor, string Model)
{
    /// <summary>The scripted Demo model: no key, no network, dry-run only.</summary>
    public static readonly ProviderSpec Demo = new("fake", "demo");

    /// <summary>Vendors that need no API key (local servers or the scripted model).</summary>
    public static readonly IReadOnlySet<string> LocalVendors = new HashSet<string>(StringComparer.Ordinal) { "fake", "ollama", "lmstudio", "vllm" };

    public static readonly IReadOnlyList<string> KnownVendors =
        ["openai", "anthropic", "gemini", "openrouter", "deepseek", "vercel", "openai-compatible", "ollama", "lmstudio", "vllm", "chatgpt", "chatgpt-account", "fake"];

    public bool NeedsApiKey => !LocalVendors.Contains(Vendor) && Vendor is not ("chatgpt" or "chatgpt-account");

    public bool IsLocalOnly => LocalVendors.Contains(Vendor);

    public override string ToString() => $"{Vendor}:{Model}";

    public static bool TryParse(string? text, out ProviderSpec? spec, out string? error)
    {
        spec = null;
        error = null;
        text = text?.Trim();
        if (string.IsNullOrEmpty(text))
        {
            error = "Enter a model as vendor:model, for example ollama:qwen3-vl or fake:demo.";
            return false;
        }

        if (text.Equals("demo", StringComparison.OrdinalIgnoreCase))
        {
            spec = Demo;
            return true;
        }

        // "chatgpt:" (no model) uses the ChatGPT plan's default model through the signed-in Codex CLI.
        if (text.Equals("chatgpt", StringComparison.OrdinalIgnoreCase) || text.Equals("chatgpt:", StringComparison.OrdinalIgnoreCase))
        {
            spec = new ProviderSpec("chatgpt", "");
            return true;
        }

        // "chatgpt-account:" (no model) uses the brain's default model for a signed-in ChatGPT plan.
        if (text.Equals("chatgpt-account", StringComparison.OrdinalIgnoreCase) || text.Equals("chatgpt-account:", StringComparison.OrdinalIgnoreCase))
        {
            spec = new ProviderSpec("chatgpt-account", "");
            return true;
        }

        var colon = text.IndexOf(':', StringComparison.Ordinal);
        if (colon <= 0 || colon == text.Length - 1)
        {
            error = "Use vendor:model, for example openai:gpt-5.2.";
            return false;
        }

        var vendor = text[..colon].ToLowerInvariant();
        var model = text[(colon + 1)..];
        if (!KnownVendors.Contains(vendor))
        {
            error = $"Unknown vendor \"{vendor}\". Known: {string.Join(", ", KnownVendors)}.";
            return false;
        }

        if (model.Any(char.IsWhiteSpace) || model.Any(char.IsControl))
        {
            error = "The model name can't contain spaces.";
            return false;
        }

        spec = new ProviderSpec(vendor, model);
        return true;
    }
}

/// <summary>The environment variable the brain reads each vendor's key from (<c>src/freefall/config.py</c>).</summary>
public static class ApiKeyEnvironment
{
    private static readonly Dictionary<string, string> Names = new(StringComparer.Ordinal)
    {
        ["openai"] = "OPENAI_API_KEY",
        ["anthropic"] = "ANTHROPIC_API_KEY",
        ["gemini"] = "GEMINI_API_KEY",
        ["openrouter"] = "OPENROUTER_API_KEY",
        ["deepseek"] = "DEEPSEEK_API_KEY",
        ["vercel"] = "AI_GATEWAY_API_KEY",
        ["openai-compatible"] = "OPENAI_COMPATIBLE_API_KEY",
    };

    public static string? VariableFor(string vendor) => Names.GetValueOrDefault(vendor);

    /// <summary>Every key variable the brain might read: cleared from the child environment so only the chosen key reaches it.</summary>
    public static IEnumerable<string> AllVariables => Names.Values.Concat(["CLAUDE_API_KEY", "GOOGLE_API_KEY", "DEEPGRAM_API_KEY", "DASHSCOPE_API_KEY", "TYPESAFE_API_KEY"]);
}
