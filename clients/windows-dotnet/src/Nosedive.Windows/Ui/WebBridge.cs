using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;

namespace Nosedive.Windows.Ui;

/// <summary>
/// Messages between the React interface (ui/src/host.ts) and the app. The page calls methods by
/// name (<c>{id, method, args}</c>) and gets one answer each (<c>{id, ok, result | error}</c>); the
/// app pushes events (<c>{event, data}</c>). Only messages from the app's own page are accepted.
/// Handlers run on the UI thread.
/// </summary>
internal sealed class WebBridge
{
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() },
        DefaultIgnoreCondition = JsonIgnoreCondition.Never,
    };

    private readonly Dictionary<string, Func<JsonElement, Task<object?>>> _methods = new(StringComparer.Ordinal);
    private readonly Dispatcher _ui;
    private readonly string _origin;
    private CoreWebView2? _web;

    public WebBridge(Dispatcher ui, string origin)
    {
        _ui = ui;
        _origin = origin;
    }

    public void Attach(CoreWebView2 web)
    {
        _web = web;
        web.WebMessageReceived += OnMessage;
    }

    public void Register(string method, Func<JsonElement, Task<object?>> handler) => _methods[method] = handler;

    public void Register(string method, Func<JsonElement, object?> handler) => _methods[method] = a => Task.FromResult(handler(a));

    public void Register(string method, Action<JsonElement> handler) => _methods[method] = a =>
    {
        handler(a);
        return Task.FromResult<object?>(null);
    };

    /// <summary>Push an event to the page (any thread).</summary>
    public void Emit(string name, object? data)
    {
        var json = JsonSerializer.Serialize(new { @event = name, data }, Json);
        if (_ui.CheckAccess())
        {
            _web?.PostWebMessageAsJson(json);
        }
        else
        {
            _ui.BeginInvoke(() => _web?.PostWebMessageAsJson(json));
        }
    }

    private async void OnMessage(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        if (!e.Source.StartsWith(_origin, StringComparison.OrdinalIgnoreCase))
        {
            return; // not our page
        }

        JsonNode? msg;
        try
        {
            msg = JsonNode.Parse(e.WebMessageAsJson);
        }
        catch (JsonException)
        {
            return;
        }

        if (msg is not JsonObject obj || obj["id"]?.GetValue<int>() is not { } id || obj["method"]?.GetValue<string>() is not { } method)
        {
            return;
        }

        // Leave WebView2's event first: a handler may show a modal dialog (leaving dry run).
        await Task.Yield();
        var args = obj["args"] is { } a ? JsonSerializer.Deserialize<JsonElement>(a.ToJsonString()) : default;
        string reply;
        if (!_methods.TryGetValue(method, out var handler))
        {
            reply = JsonSerializer.Serialize(new { id, ok = false, error = "Unknown method " + method }, Json);
        }
        else
        {
            try
            {
                var result = await handler(args);
                reply = JsonSerializer.Serialize(new { id, ok = true, result }, Json);
            }
            catch (Exception ex) when (ex is UiException or InvalidOperationException or IOException or JsonException or KeyNotFoundException or FormatException or UnauthorizedAccessException or System.ComponentModel.Win32Exception or System.Net.Http.HttpRequestException or System.Security.Cryptography.CryptographicException or OperationCanceledException)
            {
                reply = JsonSerializer.Serialize(new { id, ok = false, error = ex.Message }, Json);
            }
        }

        _web?.PostWebMessageAsJson(reply);
    }
}

/// <summary>A problem to show to the person as is (validation, a refused step).</summary>
internal sealed class UiException(string message) : Exception(message);

internal static class JsonArgs
{
    public static string Str(this JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";

    public static bool Bool(this JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.True;

    public static uint UInt(this JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetUInt32(out var n) ? n : 0;

    public static JsonElement? Obj(this JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Object ? v : null;
}
