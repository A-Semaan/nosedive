namespace Nosedive.Core.Brain;

public enum CodexSignIn
{
    NotInstalled,
    SignedOut,
    ChatGpt,
    ApiKey,
    Unknown,
}

/// <summary>
/// Reads <c>codex login status</c> the way the brain does (src/freefall/providers/chatgpt.py:
/// login_status): only the words are classified; the output is never shown or stored.
/// </summary>
public static class CodexLoginStatus
{
    public static CodexSignIn Classify(int? exitCode, string? output)
    {
        if (exitCode is null)
        {
            return CodexSignIn.Unknown;
        }

        var text = (output ?? "").ToLowerInvariant();
        if (exitCode != 0 || text.Contains("not logged in", StringComparison.Ordinal))
        {
            return CodexSignIn.SignedOut;
        }

        if (text.Contains("chatgpt", StringComparison.Ordinal))
        {
            return CodexSignIn.ChatGpt;
        }

        return text.Contains("api key", StringComparison.Ordinal) ? CodexSignIn.ApiKey : CodexSignIn.Unknown;
    }
}
