using System.Security.Cryptography;
using System.Text;

namespace Nosedive.Core.Protocol;

/// <summary>
/// The owner proof: the app that starts the brain passes it a random token
/// (env <c>FREEFALL_OWNER_TOKEN</c>), then proves the token in <c>session.create</c>
/// without sending it, and checks the brain's proof back before trusting it.
/// Mirrors <c>owner_proof</c> in <c>src/freefall/server/__init__.py</c>.
/// </summary>
public static class OwnerProof
{
    public const string TokenEnvironmentVariable = "FREEFALL_OWNER_TOKEN";
    private const string AppRole = "freefall owner app\n";
    private const string BrainRole = "freefall owner brain\n";

    /// <summary>A fresh 64-character hex token (the brain requires at least 32 characters).</summary>
    public static string NewToken() => Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32));

    /// <summary>A fresh single-use nonce: 48 ASCII alphanumerics (the schema allows 32 to 128).</summary>
    public static string NewNonce() => Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(24));

    public static string AppProof(string token, string nonce) => Proof(token, AppRole, nonce);

    public static string BrainProof(string token, string nonce) => Proof(token, BrainRole, nonce);

    public static bool VerifyBrain(string token, string nonce, string? presented) =>
        presented is not null &&
        CryptographicOperations.FixedTimeEquals(
            Encoding.ASCII.GetBytes(presented),
            Encoding.ASCII.GetBytes(BrainProof(token, nonce)));

    private static string Proof(string token, string role, string nonce)
    {
        var mac = HMACSHA256.HashData(Encoding.UTF8.GetBytes(token), Encoding.UTF8.GetBytes(role + nonce));
        return Convert.ToHexStringLower(mac);
    }
}
