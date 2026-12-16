using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Nosedive.Core.Brain;

/// <summary>The part of a ChatGPT sign-in Nosedive keeps: never the access token (see the brain's chatgpt_account.py).</summary>
public sealed record ChatGptAccount(string Refresh, string ClientId)
{
    public string ToJson() => JsonSerializer.Serialize(new Dictionary<string, string> { ["refresh"] = Refresh, ["client_id"] = ClientId });
}

/// <summary>
/// This install's registration with OpenAI: a stable opaque host id, and the client id OpenAI
/// issued at the first sign-in (null until then). Neither is a secret; both outlive sign-out.
/// </summary>
public sealed record ChatGptRegistration(string HostId, string? ClientId)
{
    public static ChatGptRegistration New() => new("urn:uuid:" + Guid.NewGuid().ToString("D"), null);

    public string ToJson() => JsonSerializer.Serialize(new Dictionary<string, string?> { ["host_id"] = HostId, ["client_id"] = ClientId });

    public static ChatGptRegistration? FromJson(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            var host = root.TryGetProperty("host_id", out var h) ? h.GetString() : null;
            var client = root.TryGetProperty("client_id", out var c) && c.ValueKind == JsonValueKind.String ? c.GetString() : null;
            return string.IsNullOrEmpty(host) ? null : new ChatGptRegistration(host, string.IsNullOrEmpty(client) ? null : client);
        }
        catch (JsonException)
        {
            return null;
        }
    }
}

/// <summary>
/// "Add ChatGPT account": OpenAI's "Sign in with ChatGPT" for open-source, locally hosted apps
/// (preview, https://developers.openai.com/siwc/token-sharing-open-source). OAuth 2 with PKCE on
/// auth.openai.com, a client id issued to this install on first sign-in, a loopback redirect on
/// 127.0.0.1, and tokens for the public Responses API (api.openai.com/v1). Pure logic here; the
/// Windows app owns the browser, the listener and the HTTP calls.
/// </summary>
public static class ChatGptOAuth
{
    public const string FirstRegistrationClientId = "dynamic_agent_client";
    public const string AgentName = "Nosedive";
    public const string Issuer = "https://auth.openai.com";
    public const string AuthorizeUrl = "https://auth.openai.com/api/accounts/authorize";
    public const string TokenUrl = "https://auth.openai.com/api/accounts/oauth/token";
    public const string DiscoveryUrl = "https://auth.openai.com/.well-known/openid-configuration";
    public const string Resource = "https://api.openai.com/v1";
    public const string RedirectUri = "http://127.0.0.1:1455/auth/callback";
    public const int CallbackPort = 1455;
    public const string PlanScope = "chatgpt.tokens.use.direct";
    public const string Scope = "openid profile email offline_access resource.invoke " + PlanScope;
    public const string Vendor = "chatgpt-account";

    public sealed record Request(string Url, string State, string Nonce, string Verifier, string? SavedClientId);

    public sealed record Callback(string Code, string ClientId);

    public static Request Begin(ChatGptRegistration registration)
    {
        var verifier = Base64Url(RandomNumberGenerator.GetBytes(32));
        var challenge = Base64Url(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));
        var state = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16));
        var nonce = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16));
        var query = new List<KeyValuePair<string, string>>
        {
            new("client_id", registration.ClientId ?? FirstRegistrationClientId),
        };
        if (registration.ClientId is null)
        {
            query.Add(new("agent_name_hint", AgentName));
        }

        query.AddRange(
        [
            new("ext_agent_host_id", registration.HostId),
            new("response_type", "code"),
            new("redirect_uri", RedirectUri),
            new("scope", Scope),
            new("resource", Resource),
            new("state", state),
            new("nonce", nonce),
            new("code_challenge", challenge),
            new("code_challenge_method", "S256"),
        ]);
        var url = AuthorizeUrl + "?" + string.Join('&', query.Select(kv => $"{kv.Key}={Uri.EscapeDataString(kv.Value)}"));
        return new Request(url, state, nonce, verifier, registration.ClientId);
    }

    /// <summary>The code and issued client id from the callback's request target, or why not.</summary>
    public static (Callback? Reply, string? Error) ReadCallback(string requestTarget, Request request)
    {
        var q = requestTarget.IndexOf('?', StringComparison.Ordinal);
        var path = q < 0 ? requestTarget : requestTarget[..q];
        if (path != "/auth/callback")
        {
            return (null, "not the sign-in callback");
        }

        var args = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var p in (q < 0 ? "" : requestTarget[(q + 1)..]).Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var kv = p.Split('=', 2);
            args[Uri.UnescapeDataString(kv[0])] = kv.Length > 1 ? Uri.UnescapeDataString(kv[1].Replace('+', ' ')) : "";
        }

        // State first: nothing else in a reply that isn't ours is trusted.
        if (!args.TryGetValue("state", out var state) || !CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(state), Encoding.ASCII.GetBytes(request.State)))
        {
            return (null, "the sign-in reply didn't match this request (state mismatch)");
        }

        if (args.TryGetValue("error", out var error))
        {
            return (null, error == "access_denied" ? "OpenAI said: access_denied (sign-in was cancelled)" : "OpenAI said: " + error);
        }

        if (!args.TryGetValue("code", out var code) || code.Length == 0)
        {
            return (null, "the sign-in reply had no code");
        }

        if (!args.TryGetValue("client_id", out var clientId) || clientId.Length == 0 || clientId == FirstRegistrationClientId)
        {
            return (null, "the sign-in reply had no client id");
        }

        if (request.SavedClientId is not null && clientId != request.SavedClientId)
        {
            return (null, "the sign-in reply named a different app registration");
        }

        return (new Callback(code, clientId), null);
    }

    public static FormUrlEncodedContentFields ExchangeFields(Callback reply, string verifier) => new(
    [
        new("grant_type", "authorization_code"),
        new("client_id", reply.ClientId),
        new("code", reply.Code),
        new("code_verifier", verifier),
        new("redirect_uri", RedirectUri),
        new("resource", Resource),
    ]);

    public static FormUrlEncodedContentFields RevokeFields(string refreshToken, string clientId) => new(
    [
        new("token", refreshToken),
        new("token_type_hint", "refresh_token"),
        new("client_id", clientId),
    ]);

    public sealed record TokenReply(string Refresh, string IdToken);

    /// <summary>The tokens from the token endpoint's JSON reply, once it grants plan usage.</summary>
    public static TokenReply ParseTokenReply(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        string? Str(string name) => root.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
        var refresh = Str("refresh_token");
        var idToken = Str("id_token");
        if (string.IsNullOrEmpty(refresh) || string.IsNullOrEmpty(Str("access_token")) || string.IsNullOrEmpty(idToken))
        {
            throw new InvalidOperationException("OpenAI's sign-in reply had no tokens.");
        }

        var scopes = (Str("scope") ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (!scopes.Contains(PlanScope, StringComparer.Ordinal))
        {
            throw new InvalidOperationException("OpenAI didn't allow Nosedive to use your ChatGPT plan (the plan-usage permission wasn't granted).");
        }

        return new TokenReply(refresh, idToken);
    }

    /// <summary>
    /// Checks the ID token: RS256 signature against OpenAI's JWKS, issuer, audience (the issued
    /// client id), expiry and nonce. Returns the account id (<c>sub</c>) or throws.
    /// </summary>
    public static string VerifyIdToken(string idToken, string jwksJson, string clientId, string nonce, DateTimeOffset now)
    {
        var parts = idToken.Split('.');
        if (parts.Length != 3)
        {
            throw Bad("malformed");
        }

        using var header = JsonDocument.Parse(FromBase64Url(parts[0]));
        if (!header.RootElement.TryGetProperty("alg", out var alg) || alg.GetString() != "RS256")
        {
            throw Bad("unexpected signature algorithm");
        }

        var kid = header.RootElement.TryGetProperty("kid", out var k) ? k.GetString() : null;
        using var jwks = JsonDocument.Parse(jwksJson);
        var verified = false;
        foreach (var key in jwks.RootElement.GetProperty("keys").EnumerateArray())
        {
            if (key.TryGetProperty("kty", out var kty) && kty.GetString() == "RSA" &&
                (kid is null || (key.TryGetProperty("kid", out var keyId) && keyId.GetString() == kid)))
            {
                using var rsa = RSA.Create(new RSAParameters
                {
                    Modulus = FromBase64Url(key.GetProperty("n").GetString() ?? ""),
                    Exponent = FromBase64Url(key.GetProperty("e").GetString() ?? ""),
                });
                if (rsa.VerifyData(Encoding.ASCII.GetBytes(parts[0] + "." + parts[1]), FromBase64Url(parts[2]), HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1))
                {
                    verified = true;
                    break;
                }
            }
        }

        if (!verified)
        {
            throw Bad("signature check failed");
        }

        using var payload = JsonDocument.Parse(FromBase64Url(parts[1]));
        var claims = payload.RootElement;
        if (!claims.TryGetProperty("iss", out var iss) || iss.GetString()?.TrimEnd('/') != Issuer)
        {
            throw Bad("wrong issuer");
        }

        var audOk = claims.TryGetProperty("aud", out var aud) && (aud.ValueKind == JsonValueKind.Array
            ? aud.EnumerateArray().Any(a => a.GetString() == clientId)
            : aud.GetString() == clientId);
        if (!audOk)
        {
            throw Bad("issued for another app");
        }

        if (!claims.TryGetProperty("exp", out var exp) || !exp.TryGetInt64(out var expSeconds) || DateTimeOffset.FromUnixTimeSeconds(expSeconds) < now.AddMinutes(-2))
        {
            throw Bad("expired");
        }

        if (!claims.TryGetProperty("nonce", out var n) || n.GetString() != nonce)
        {
            throw Bad("nonce mismatch");
        }

        return claims.TryGetProperty("sub", out var sub) && sub.GetString() is { Length: > 0 } s ? s : throw Bad("no account");
    }

    private static InvalidOperationException Bad(string why) => new("OpenAI's sign-in reply didn't check out (ID token: " + why + ").");

    private static byte[] FromBase64Url(string s)
    {
        var b = s.Replace('-', '+').Replace('_', '/');
        return Convert.FromBase64String(b + new string('=', (4 - (b.Length % 4)) % 4));
    }

    public static string Base64Url(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}

/// <summary>Form fields for a token request (kept as data so the logic stays testable without HTTP).</summary>
public sealed record FormUrlEncodedContentFields(IReadOnlyList<KeyValuePair<string, string>> Fields);
