using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Nosedive.Core.Brain;
using Nosedive.Windows.Security;
using Nosedive.Windows.Settings;

namespace Nosedive.Windows.Shell;

/// <summary>
/// "Add ChatGPT account" (the direct way, no Codex CLI): OpenAI's official "Sign in with ChatGPT"
/// for open-source local apps. Opens the sign-in in the default browser, waits on
/// http://127.0.0.1:1455/auth/callback, trades the code for tokens, checks the ID token, and keeps
/// the refresh token + issued client id in Windows Credential Manager (<c>Nosedive/chatgpt-account</c>).
/// The brain's <c>chatgpt-account:</c> model uses them. The registration (host id and client id)
/// lives in %APPDATA%\Nosedive\chatgpt-registration.json and survives sign-out.
/// </summary>
internal static class ChatGptSignIn
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(30) };

    private static string RegistrationPath => Path.Combine(SettingsStore.Folder, "chatgpt-registration.json");

    public static bool IsSignedIn => CredentialStore.Exists(ChatGptOAuth.Vendor);

    /// <summary>Forgets the sign-in here and asks OpenAI to revoke it (best effort).</summary>
    public static async Task SignOutAsync()
    {
        var saved = CredentialStore.Read(ChatGptOAuth.Vendor);
        CredentialStore.Delete(ChatGptOAuth.Vendor);
        if (saved is null)
        {
            return;
        }

        try
        {
            using var doc = JsonDocument.Parse(saved);
            var refresh = doc.RootElement.GetProperty("refresh").GetString();
            var clientId = doc.RootElement.GetProperty("client_id").GetString();
            if (string.IsNullOrEmpty(refresh) || string.IsNullOrEmpty(clientId))
            {
                return;
            }

            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            var endpoint = (await DiscoveryAsync(cts.Token)).TryGetProperty("revocation_endpoint", out var r) ? r.GetString() : null;
            if (endpoint is not null && endpoint.StartsWith(ChatGptOAuth.Issuer + "/", StringComparison.Ordinal))
            {
                using var _ = await Http.PostAsync(new Uri(endpoint), new FormUrlEncodedContent(ChatGptOAuth.RevokeFields(refresh, clientId).Fields), cts.Token);
            }
        }
        catch (Exception e) when (e is HttpRequestException or OperationCanceledException or JsonException or KeyNotFoundException or InvalidOperationException)
        {
            // Signed out here either way; the token also expires on its own.
        }
    }

    public static async Task SignInAsync(CancellationToken ct)
    {
        var registration = LoadRegistration();
        var request = ChatGptOAuth.Begin(registration);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromMinutes(5));
        var listener = new TcpListener(IPAddress.Loopback, ChatGptOAuth.CallbackPort);
        try
        {
            listener.Start();
        }
        catch (SocketException)
        {
            throw new InvalidOperationException("Port 1455 is in use (is Codex or OpenClaw signing in right now?). Close it and try again.");
        }

        try
        {
            using (Process.Start(new ProcessStartInfo(request.Url) { UseShellExecute = true }))
            {
            }

            var callback = await WaitForCodeAsync(listener, request, timeout.Token);
            using var reply = await Http.PostAsync(new Uri(ChatGptOAuth.TokenUrl), new FormUrlEncodedContent(ChatGptOAuth.ExchangeFields(callback, request.Verifier).Fields), timeout.Token);
            var body = await reply.Content.ReadAsStringAsync(timeout.Token);
            if (!reply.IsSuccessStatusCode)
            {
                throw new InvalidOperationException($"OpenAI refused the sign-in (HTTP {(int)reply.StatusCode}).");
            }

            var tokens = ChatGptOAuth.ParseTokenReply(body);
            var jwksUri = (await DiscoveryAsync(timeout.Token)).GetProperty("jwks_uri").GetString() ?? "";
            if (!jwksUri.StartsWith(ChatGptOAuth.Issuer + "/", StringComparison.Ordinal))
            {
                throw new InvalidOperationException("OpenAI's sign-in configuration looked wrong; try again later.");
            }

            var jwks = await Http.GetStringAsync(new Uri(jwksUri), timeout.Token);
            ChatGptOAuth.VerifyIdToken(tokens.IdToken, jwks, callback.ClientId, request.Nonce, DateTimeOffset.UtcNow);

            CredentialStore.Save(ChatGptOAuth.Vendor, new ChatGptAccount(tokens.Refresh, callback.ClientId).ToJson());
            if (registration.ClientId is null)
            {
                SaveRegistration(registration with { ClientId = callback.ClientId });
            }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new InvalidOperationException("The sign-in took longer than 5 minutes. Try again.");
        }
        finally
        {
            listener.Stop();
        }
    }

    private static async Task<JsonElement> DiscoveryAsync(CancellationToken ct)
    {
        var json = await Http.GetStringAsync(new Uri(ChatGptOAuth.DiscoveryUrl), ct);
        using var doc = JsonDocument.Parse(json);
        return doc.RootElement.Clone();
    }

    private static ChatGptRegistration LoadRegistration()
    {
        try
        {
            if (File.Exists(RegistrationPath) && ChatGptRegistration.FromJson(File.ReadAllText(RegistrationPath)) is { } saved)
            {
                return saved;
            }
        }
        catch (IOException)
        {
        }

        var fresh = ChatGptRegistration.New();
        SaveRegistration(fresh);
        return fresh;
    }

    private static void SaveRegistration(ChatGptRegistration registration)
    {
        Directory.CreateDirectory(SettingsStore.Folder);
        File.WriteAllText(RegistrationPath, registration.ToJson());
    }

    private static async Task<ChatGptOAuth.Callback> WaitForCodeAsync(TcpListener listener, ChatGptOAuth.Request request, CancellationToken ct)
    {
        while (true)
        {
            using var client = await listener.AcceptTcpClientAsync(ct);
            var stream = client.GetStream();
            using var reader = new StreamReader(stream, Encoding.ASCII, leaveOpen: true);
            var line = await reader.ReadLineAsync(ct) ?? "";
            var parts = line.Split(' ');
            var (code, error) = parts.Length >= 2 && parts[0] == "GET" ? ChatGptOAuth.ReadCallback(parts[1], request) : (null, "bad request");
            var ok = code is not null;
            var page = ok
                ? "Nosedive is signed in to ChatGPT. You can close this tab."
                : "Nosedive couldn't finish the sign-in: " + WebUtility.HtmlEncode(error ?? "") + ". Go back to Nosedive and try again.";
            var html = $"<!doctype html><meta charset=utf-8><title>Nosedive</title><body style=\"font-family:Segoe UI,sans-serif;padding:3em\"><h2>{page}</h2>";
            var bytes = Encoding.UTF8.GetBytes(html);
            var head = $"HTTP/1.1 {(ok ? "200 OK" : "400 Bad Request")}\r\nContent-Type: text/html; charset=utf-8\r\nContent-Length: {bytes.Length}\r\nConnection: close\r\n\r\n";
            await stream.WriteAsync(Encoding.ASCII.GetBytes(head), ct);
            await stream.WriteAsync(bytes, ct);
            if (ok)
            {
                return code!;
            }

            if (error is not null && error.StartsWith("OpenAI said", StringComparison.Ordinal))
            {
                throw new InvalidOperationException(error);
            }

            // Anything else (a favicon request, a stray tab): keep waiting for the real reply.
        }
    }
}
