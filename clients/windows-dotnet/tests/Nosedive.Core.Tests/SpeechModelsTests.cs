using Nosedive.Core.Brain;

namespace Nosedive.Core.Tests;

public sealed class SpeechModelsTests
{
    [Fact]
    public void Install_output_is_read_as_progress_then_ready_or_error()
    {
        Assert.Equal((0.42, false, null), SpeechModels.ParseInstallLine("progress 0.42"));
        Assert.Equal((1.0, true, null), SpeechModels.ParseInstallLine("ready"));
        var (p, done, error) = SpeechModels.ParseInstallLine("error checksum mismatch");
        Assert.Null(p);
        Assert.True(done);
        Assert.Equal("checksum mismatch", error);
        Assert.Equal((null, false, null), SpeechModels.ParseInstallLine("Downloading onnx-asr"));
    }

    [Fact]
    public void Mac_only_advice_is_replaced()
    {
        var (_, _, error) = SpeechModels.ParseInstallLine("error On-device speech is not part of this brain ... run in the Freefall folder: make app");
        Assert.DoesNotContain("make app", error, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(new[] { "unavailable" }, SpeechModelState.WrongPython)]
    [InlineData(new[] { "needs-runtime", "parakeet:v3 missing" }, SpeechModelState.NeedsRuntime)]
    [InlineData(new[] { "parakeet:v3 ready", "whisper:small missing" }, SpeechModelState.Ready)]
    [InlineData(new[] { "parakeet:v3 missing" }, SpeechModelState.Missing)]
    [InlineData(new string[0], SpeechModelState.Unknown)]
    public void Status_output_is_read_per_model(string[] lines, SpeechModelState expected) =>
        Assert.Equal(expected, SpeechModels.ParseStatus(lines, "parakeet:v3"));

    [Fact]
    public void Commands_set_up_python_313_with_the_engine_and_never_download_on_a_status_check()
    {
        Assert.Equal(["sync", "--frozen", "--no-dev", "--inexact", "--extra", "local-stt", "--python", "3.13"], SpeechModels.PrepareArguments());
        Assert.Equal(["run", "--frozen", "--no-dev", "freefall", "speech-model", "status", "parakeet:v3"], SpeechModels.ModelArguments("uv", "status", "parakeet:v3"));
        Assert.Equal(["-I", "-m", "freefall", "speech-model", "install", "whisper:small"], SpeechModels.ModelArguments(@"C:\py\python.exe", "install", "whisper:small"));
        Assert.Equal(["speech-model", "install", "parakeet:v3"], SpeechModels.ModelArguments("freefall", "install", "parakeet:v3"));
    }

    [Fact]
    public void Every_listed_model_is_one_the_brain_knows() =>
        Assert.Equal(BrainLaunchOptions.LocalSpeechModels.Order(), SpeechModels.All.Select(m => m.Spec).Order());
}
