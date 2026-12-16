using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Nosedive.Core.Brain;

namespace Nosedive.Core.Tests;

public sealed class ChatGptOAuthTests
{
    private static readonly ChatGptRegistration Fresh = new("urn:uuid:11111111-2222-3333-4444-555555555555", null);
    private static readonly ChatGptRegistration Registered = Fresh with { ClientId = "oaiapp_1" };

    private static Dictionary<string, string> Query(string url) =>
        new Uri(url).Query.TrimStart('?').Split('&').Select(p => p.Split('=', 2))
            .ToDictionary(p => p[0], p => Uri.UnescapeDataString(p[1]), StringComparer.Ordinal);

    [Fact]
    public void First_sign_in_registers_this_install_with_pkce()
    {
        var r = ChatGptOAuth.Begin(Fresh);
        Assert.StartsWith(ChatGptOAuth.AuthorizeUrl + "?", r.Url, StringComparison.Ordinal);
        var q = Query(r.Url);
        Assert.Equal("dynamic_agent_client", q["client_id"]);
        Assert.Equal("Nosedive", q["agent_name_hint"]);
        Assert.Equal(Fresh.HostId, q["ext_agent_host_id"]);
        Assert.Equal("http://127.0.0.1:1455/auth/callback", q["redirect_uri"]);
        Assert.Contains("chatgpt.tokens.use.direct", q["scope"], StringComparison.Ordinal);
        Assert.Contains("offline_access", q["scope"], StringComparison.Ordinal);
        Assert.Equal("https://api.openai.com/v1", q["resource"]);
        Assert.Equal("S256", q["code_challenge_method"]);
        Assert.Equal(r.State, q["state"]);
        Assert.Equal(r.Nonce, q["nonce"]);
        Assert.DoesNotContain(r.Verifier, r.Url, StringComparison.Ordinal); // only the challenge leaves
        Assert.NotEqual(r.State, ChatGptOAuth.Begin(Fresh).State);
    }

    [Fact]
    public void Later_sign_ins_reuse_the_issued_client_without_a_name_hint()
    {
        var q = Query(ChatGptOAuth.Begin(Registered).Url);
        Assert.Equal("oaiapp_1", q["client_id"]);
        Assert.False(q.ContainsKey("agent_name_hint"));
    }

    [Fact]
    public void Callback_checks_state_first_then_the_client()
    {
        var r = ChatGptOAuth.Begin(Fresh);
        var s = r.State;
        Assert.Equal(new ChatGptOAuth.Callback("abc", "oaiapp_9"), ChatGptOAuth.ReadCallback($"/auth/callback?code=abc&state={s}&client_id=oaiapp_9", r).Reply);
        Assert.NotNull(ChatGptOAuth.ReadCallback("/auth/callback?code=abc&state=evil&client_id=oaiapp_9", r).Error);
        Assert.Contains("state", ChatGptOAuth.ReadCallback("/auth/callback?error=access_denied&state=evil", r).Error, StringComparison.Ordinal);
        Assert.Contains("access_denied", ChatGptOAuth.ReadCallback($"/auth/callback?error=access_denied&state={s}", r).Error, StringComparison.Ordinal);
        Assert.NotNull(ChatGptOAuth.ReadCallback($"/auth/callback?code=abc&state={s}", r).Error);
        Assert.NotNull(ChatGptOAuth.ReadCallback($"/auth/callback?code=abc&state={s}&client_id=dynamic_agent_client", r).Error);
        Assert.NotNull(ChatGptOAuth.ReadCallback("/favicon.ico", r).Error);

        var again = ChatGptOAuth.Begin(Registered);
        Assert.NotNull(ChatGptOAuth.ReadCallback($"/auth/callback?code=abc&state={again.State}&client_id=oaiapp_other", again).Error);
        Assert.NotNull(ChatGptOAuth.ReadCallback($"/auth/callback?code=abc&state={again.State}&client_id=oaiapp_1", again).Reply);
    }

    [Fact]
    public void Exchange_uses_the_issued_client_and_the_resource()
    {
        var fields = ChatGptOAuth.ExchangeFields(new("c", "oaiapp_1"), "v").Fields.ToDictionary(kv => kv.Key, kv => kv.Value);
        Assert.Equal("authorization_code", fields["grant_type"]);
        Assert.Equal("oaiapp_1", fields["client_id"]);
        Assert.Equal("v", fields["code_verifier"]);
        Assert.Equal(ChatGptOAuth.Resource, fields["resource"]);
        Assert.False(fields.ContainsKey("client_secret"));
    }

    [Fact]
    public void Token_reply_must_grant_plan_usage()
    {
        var ok = ChatGptOAuth.ParseTokenReply("""{"access_token":"a","refresh_token":"rt_x","id_token":"i","scope":"openid chatgpt.tokens.use.direct"}""");
        Assert.Equal(new ChatGptOAuth.TokenReply("rt_x", "i"), ok);
        Assert.Throws<InvalidOperationException>(() => ChatGptOAuth.ParseTokenReply("""{"access_token":"a","refresh_token":"r","id_token":"i","scope":"openid"}"""));
        Assert.Throws<InvalidOperationException>(() => ChatGptOAuth.ParseTokenReply("""{"refresh_token":"r"}"""));
    }

    [Fact]
    public void Saved_account_fits_a_credential_manager_blob_and_has_no_access_token()
    {
        var json = new ChatGptAccount(new string('r', 400), "oaiapp_" + new string('a', 40)).ToJson();
        Assert.True(Encoding.Unicode.GetByteCount(json) <= 2560);
        Assert.DoesNotContain("access", json, StringComparison.Ordinal);
        Assert.Contains("client_id", json, StringComparison.Ordinal);
    }

    [Fact]
    public void Registration_round_trips()
    {
        Assert.Equal(Registered, ChatGptRegistration.FromJson(Registered.ToJson()));
        Assert.Equal(Fresh, ChatGptRegistration.FromJson(Fresh.ToJson()));
        Assert.Null(ChatGptRegistration.FromJson("not json"));
        Assert.StartsWith("urn:uuid:", ChatGptRegistration.New().HostId, StringComparison.Ordinal);
    }

    private static (string Token, string Jwks) SignedIdToken(RSA key, object claims, string kid = "k1")
    {
        var header = ChatGptOAuth.Base64Url(JsonSerializer.SerializeToUtf8Bytes(new { alg = "RS256", kid }));
        var payload = ChatGptOAuth.Base64Url(JsonSerializer.SerializeToUtf8Bytes(claims));
        var sig = key.SignData(Encoding.ASCII.GetBytes(header + "." + payload), HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        var p = key.ExportParameters(false);
        var jwks = JsonSerializer.Serialize(new { keys = new[] { new { kty = "RSA", kid = "k1", n = ChatGptOAuth.Base64Url(p.Modulus!), e = ChatGptOAuth.Base64Url(p.Exponent!) } } });
        return ($"{header}.{payload}.{ChatGptOAuth.Base64Url(sig)}", jwks);
    }

    [Fact]
    public void Id_token_is_verified_against_the_jwks_and_claims()
    {
        using var key = RSA.Create(2048);
        var now = DateTimeOffset.UtcNow;
        var exp = now.AddHours(1).ToUnixTimeSeconds();
        var (token, jwks) = SignedIdToken(key, new { iss = "https://auth.openai.com", aud = "oaiapp_1", exp, nonce = "n1", sub = "user-1" });
        Assert.Equal("user-1", ChatGptOAuth.VerifyIdToken(token, jwks, "oaiapp_1", "n1", now));
        Assert.Throws<InvalidOperationException>(() => ChatGptOAuth.VerifyIdToken(token, jwks, "oaiapp_2", "n1", now));
        Assert.Throws<InvalidOperationException>(() => ChatGptOAuth.VerifyIdToken(token, jwks, "oaiapp_1", "n2", now));
        Assert.Throws<InvalidOperationException>(() => ChatGptOAuth.VerifyIdToken(token, jwks, "oaiapp_1", "n1", now.AddHours(2)));

        using var other = RSA.Create(2048);
        var (_, otherJwks) = SignedIdToken(other, new { });
        Assert.Throws<InvalidOperationException>(() => ChatGptOAuth.VerifyIdToken(token, otherJwks, "oaiapp_1", "n1", now));

        var (wrongIssuer, jwks2) = SignedIdToken(key, new { iss = "https://evil.example", aud = "oaiapp_1", exp, nonce = "n1", sub = "u" });
        Assert.Throws<InvalidOperationException>(() => ChatGptOAuth.VerifyIdToken(wrongIssuer, jwks2, "oaiapp_1", "n1", now));
    }

    [Theory]
    [InlineData("chatgpt-account")]
    [InlineData("chatgpt-account:")]
    public void Chatgpt_account_needs_no_key(string text)
    {
        Assert.True(ProviderSpec.TryParse(text, out var spec, out _));
        Assert.Equal("chatgpt-account:", spec!.ToString());
        Assert.False(spec.NeedsApiKey);
    }
}
