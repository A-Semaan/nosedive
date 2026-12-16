using Nosedive.Core.Protocol;

namespace Nosedive.Core.Safety;

/// <summary>May a command run in this session? The client checks every command itself, whatever the brain sends.</summary>
public static class ModeGate
{
    /// <returns>null when allowed, else the error to report.</returns>
    public static string? Check(SessionMode session, SessionMode? command, bool driveConsent, bool targetBound)
    {
        if (command is { } m && m != session)
        {
            return $"bad_command: mode {m.ToWire()} in a {session.ToWire()} session";
        }

        return session switch
        {
            SessionMode.DryRun => null,
            SessionMode.Guide => "bad_command: guide mode never acts",
            SessionMode.Background when !targetBound => ClientErrors.NoTargetApp,
            SessionMode.Background => null,
            SessionMode.Drive when !driveConsent => "bad_command: drive needs consent",
            SessionMode.Drive => null,
            _ => "bad_command: unknown mode",
        };
    }
}
