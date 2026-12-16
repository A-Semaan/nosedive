using System.Buffers.Binary;
using Nosedive.Core.Accessibility;
using Nosedive.Core.Audio;
using Nosedive.Core.Brain;
using Nosedive.Core.Geometry;

namespace Nosedive.Core.Tests;

public sealed class MiscTests
{
    [Fact]
    public void Resampler_outputs_24k_mono_pcm16_without_drift_across_chunks()
    {
        var c = new PcmConverter(48_000, 2);
        var total = 0;
        for (var chunk = 0; chunk < 100; chunk++)
        {
            var samples = new float[480 * 2]; // 10 ms of stereo at 48 kHz
            for (var i = 0; i < samples.Length; i++)
            {
                samples[i] = 0.5f;
            }

            var bytes = c.Convert(samples);
            Assert.Equal(0, bytes.Length % 2);
            total += bytes.Length / 2;
            if (bytes.Length > 0)
            {
                Assert.InRange(BinaryPrimitives.ReadInt16LittleEndian(bytes), (short)16382, (short)16385);
            }
        }

        Assert.InRange(total, 23_990, 24_001); // one second of input is one second of output
    }

    [Fact]
    public void Resampler_handles_44_1k_and_clips()
    {
        var c = new PcmConverter(44_100, 1);
        var out1 = c.Convert(Enumerable.Repeat(2f, 4410).ToArray());
        Assert.InRange(out1.Length / 2, 2398, 2401);
        Assert.Equal(short.MaxValue, BinaryPrimitives.ReadInt16LittleEndian(out1));
        var pcm = new byte[4];
        BinaryPrimitives.WriteInt16LittleEndian(pcm, -32768);
        BinaryPrimitives.WriteInt16LittleEndian(pcm.AsSpan(2), -32768);
        Assert.Throws<ArgumentOutOfRangeException>(() => new PcmConverter(4000, 1));
    }

    [Fact]
    public void Element_table_orders_controls_and_never_lists_secrets_or_other_apps()
    {
        var map = new FrameMapping(new PhysicalRect(0, 0, 1000, 1000), 500, 500);
        AxNode N(string role, double x, double y, string? title = null, bool enabled = true, bool secure = false, int pid = 7, IReadOnlyList<AxNode>? children = null) =>
            new() { Role = role, Title = title, Bounds = new PhysicalRect(x, y, 100, 40), Enabled = enabled, IsSecure = secure, ProcessId = pid, Children = children ?? [] };

        var tree = new[]
        {
            N("window", 0, 0, "Fixture", children:
            [
                N("text", 10, 10, "Hello"),
                N("button", 500, 600, "Later"),
                N("button", 100, 600, "Disabled", enabled: false),
                N("field", 100, 100, "Name"),
                N("group", 0, 0, children: [N("field", 100, 300, "Password", secure: true, children: [N("text", 100, 300, "secret")])]),
                N("button", 100, 200, "Other app", pid: 99),
                N("button", 1500, 100, "Off frame"),
            ]),
        };
        var (elements, truncated) = ElementTableBuilder.Build(tree, 7, map);
        Assert.False(truncated);
        Assert.Equal(["Name", "Later", "Disabled", "Hello"], elements.Select(e => e.Title));
        Assert.Equal([1, 2, 3, 4], elements.Select(e => e.N!.Value));
        Assert.Equal(false, elements[2].Enabled);
        Assert.Null(elements[0].Enabled);
        Assert.Equal((50, 50, 50, 20), (elements[0].X, elements[0].Y, elements[0].W, elements[0].H));
        Assert.DoesNotContain(elements, e => e.Title is "Password" or "secret" or "Other app");
    }

    [Fact]
    public void Element_table_truncates_at_150()
    {
        var map = new FrameMapping(new PhysicalRect(0, 0, 1000, 1000), 1000, 1000);
        var nodes = Enumerable.Range(0, 200).Select(i => new AxNode { Role = "button", Title = $"b{i}", Bounds = new PhysicalRect(i % 20 * 40, i / 20 * 40, 30, 30), ProcessId = 1 }).ToList();
        var (elements, truncated) = ElementTableBuilder.Build(nodes, 1, map);
        Assert.True(truncated);
        Assert.Equal(150, elements.Count);
    }

    [Fact]
    public void Uia_roles_and_value_rules()
    {
        Assert.Equal("button", UiaRoles.FromControlType(UiaRoles.SplitButton));
        Assert.Equal("field", UiaRoles.FromControlType(UiaRoles.Edit));
        Assert.Equal("row", UiaRoles.FromControlType(UiaRoles.TreeItem));
        Assert.Equal("group", UiaRoles.FromControlType(UiaRoles.Pane));
        Assert.True(UiaRoles.ReadsValue(UiaRoles.Edit, false, false));
        Assert.False(UiaRoles.ReadsValue(UiaRoles.Edit, true, false));
        Assert.False(UiaRoles.ReadsValue(UiaRoles.Edit, false, true));
        Assert.False(UiaRoles.ReadsValue(UiaRoles.Button, false, false));
    }

    [Theory]
    [InlineData("openai:gpt-5.2", "openai", "gpt-5.2", true)]
    [InlineData("ollama:qwen3-vl:8b", "ollama", "qwen3-vl:8b", false)]
    [InlineData("demo", "fake", "demo", false)]
    [InlineData("Anthropic:claude-opus-5-5", "anthropic", "claude-opus-5-5", true)]
    public void Provider_specs(string text, string vendor, string model, bool needsKey)
    {
        Assert.True(ProviderSpec.TryParse(text, out var spec, out _));
        Assert.Equal((vendor, model, needsKey), (spec!.Vendor, spec.Model, spec.NeedsApiKey));
    }

    [Theory]
    [InlineData("")]
    [InlineData("gpt-5")]
    [InlineData("nope:model")]
    [InlineData("openai:")]
    [InlineData("openai:has space")]
    public void Bad_provider_specs(string text) => Assert.False(ProviderSpec.TryParse(text, out _, out _));

    [Fact]
    public void Brain_arguments_are_a_list_and_the_demo_is_fully_offline()
    {
        var demo = new BrainLaunchOptions { Port = 8799 };
        Assert.Equal(["run", "--frozen", "--no-dev", "freefall", "serve", "--host", "127.0.0.1", "--port", "8799", "--provider", "fake:demo", "--decider", "fake", "--stt", "fake:search"], demo.BuildArguments());
        Assert.Equal("ws://127.0.0.1:8799/v1/session", demo.BrainUrl);
        var py = new BrainLaunchOptions { Executable = @"C:\py\python.exe", Provider = new ProviderSpec("ollama", "qwen3-vl") };
        Assert.Equal(["-I", "-m", "freefall", "serve", "--host", "127.0.0.1", "--port", "8765", "--provider", "ollama:qwen3-vl"], py.BuildArguments());
    }

    [Fact]
    public void Local_speech_names_its_uv_extra_and_needs_no_key()
    {
        var local = new BrainLaunchOptions { Provider = new ProviderSpec("chatgpt-account", ""), SpeechToText = "parakeet:v3" };
        Assert.True(local.UsesLocalSpeech);
        Assert.Null(local.SpeechVendor);
        Assert.Equal(["run", "--frozen", "--no-dev", "--extra", "local-stt", "freefall", "serve", "--host", "127.0.0.1", "--port", "8765", "--provider", "chatgpt-account:", "--stt", "parakeet:v3"], local.BuildArguments());
        var cloud = local with { SpeechToText = "openai:gpt-4o-mini-transcribe" };
        Assert.False(cloud.UsesLocalSpeech);
        Assert.Equal("openai", cloud.SpeechVendor);
        Assert.DoesNotContain("--extra", cloud.BuildArguments());
    }

    [Fact]
    public void Speech_key_reaches_the_brain_only_for_cloud_speech()
    {
        var options = new BrainLaunchOptions { Provider = new ProviderSpec("chatgpt-account", ""), SpeechToText = "openai:gpt-4o-mini-transcribe" };
        Assert.Equal("sk-speech", new BrainProcessHost(options, null, "sk-speech").BuildStartInfo().Environment["OPENAI_API_KEY"]);
        var local = new BrainProcessHost(options with { SpeechToText = "parakeet:v3" }, null, "sk-speech").BuildStartInfo();
        Assert.False(local.Environment.TryGetValue("OPENAI_API_KEY", out var v) && v is not null);
    }

    [Fact]
    public void Brain_environment_carries_only_the_chosen_key_and_the_owner_token()
    {
        Environment.SetEnvironmentVariable("ANTHROPIC_API_KEY", "leak");
        try
        {
            var host = new BrainProcessHost(new BrainLaunchOptions { Provider = new ProviderSpec("openai", "gpt-5.2") }, "sk-test");
            var psi = host.BuildStartInfo();
            Assert.Equal("sk-test", psi.Environment["OPENAI_API_KEY"]);
            Assert.False(psi.Environment.ContainsKey("ANTHROPIC_API_KEY"));
            Assert.Equal(host.OwnerToken, psi.Environment["FREEFALL_OWNER_TOKEN"]);
            Assert.DoesNotContain("sk-test", string.Join(' ', psi.ArgumentList), StringComparison.Ordinal);
        }
        finally
        {
            Environment.SetEnvironmentVariable("ANTHROPIC_API_KEY", null);
        }
    }

    [Fact]
    public void Reconnect_backoff_grows_and_caps()
    {
        var p = new ReconnectPolicy(TimeSpan.FromMilliseconds(500), TimeSpan.FromSeconds(30), () => 1.0);
        var delays = Enumerable.Range(0, 10).Select(_ => p.NextDelay().TotalMilliseconds).ToList();
        Assert.Equal([500, 1000, 2000, 4000, 8000, 16000, 30000, 30000, 30000, 30000], delays);
        p.Reset();
        Assert.Equal(500, p.NextDelay().TotalMilliseconds);
        var low = new ReconnectPolicy(TimeSpan.FromMilliseconds(500), TimeSpan.FromSeconds(30), () => 0.0);
        Assert.Equal(250, low.NextDelay().TotalMilliseconds);
    }

    [Fact]
    public void Only_loopback_or_tls_brains()
    {
        Assert.True(Session.WebSocketTransport.IsAllowed(new Uri("ws://127.0.0.1:8765/v1/session")));
        Assert.True(Session.WebSocketTransport.IsAllowed(new Uri("ws://localhost:8765/v1/session")));
        Assert.True(Session.WebSocketTransport.IsAllowed(new Uri("wss://brain.example/v1/session")));
        Assert.False(Session.WebSocketTransport.IsAllowed(new Uri("ws://192.168.1.10:8765/v1/session")));
    }

    [Theory]
    [InlineData("chatgpt")]
    [InlineData("chatgpt:")]
    [InlineData("ChatGPT:")]
    public void ChatGpt_plan_needs_no_model_and_no_key(string text)
    {
        Assert.True(ProviderSpec.TryParse(text, out var spec, out _));
        Assert.Equal("chatgpt:", spec!.ToString());
        Assert.False(spec.NeedsApiKey);
        Assert.Equal(["serve", "--host", "127.0.0.1", "--port", "8765", "--provider", "chatgpt:"], new BrainLaunchOptions { Executable = "freefall", Provider = spec }.BuildArguments());
    }

    [Theory]
    [InlineData(0, "Logged in using ChatGPT", CodexSignIn.ChatGpt)]
    [InlineData(0, "Logged in using an API key - sk-***", CodexSignIn.ApiKey)]
    [InlineData(1, "Not logged in", CodexSignIn.SignedOut)]
    [InlineData(0, "Not logged in", CodexSignIn.SignedOut)]
    [InlineData(2, "Logged in using ChatGPT", CodexSignIn.SignedOut)]
    [InlineData(0, "something else", CodexSignIn.Unknown)]
    [InlineData(null, null, CodexSignIn.Unknown)]
    public void Codex_login_status_is_classified_like_the_brain(int? exit, string? output, CodexSignIn expected) =>
        Assert.Equal(expected, CodexLoginStatus.Classify(exit, output));
}
