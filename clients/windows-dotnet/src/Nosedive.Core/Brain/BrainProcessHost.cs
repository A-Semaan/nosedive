using System.Diagnostics;
using System.Net.Sockets;
using Nosedive.Core.Protocol;

namespace Nosedive.Core.Brain;

/// <summary>
/// Starts and stops the brain as a child process. The owner token and the chosen API key go to
/// the child through its environment only; neither is logged. Output lines are surfaced through
/// <see cref="OutputReceived"/> with any key value redacted.
/// </summary>
public sealed class BrainProcessHost : IAsyncDisposable
{
    private readonly BrainLaunchOptions _options;
    private readonly string? _apiKey;
    private Process? _process;

    private readonly string? _speechKey;

    public BrainProcessHost(BrainLaunchOptions options, string? apiKey, string? speechKey = null)
    {
        _options = options;
        _apiKey = string.IsNullOrEmpty(apiKey) ? null : apiKey;
        _speechKey = string.IsNullOrEmpty(speechKey) ? null : speechKey;
        OwnerToken = OwnerProof.NewToken();
    }

    /// <summary>The token this brain will prove itself with. Kept in memory only.</summary>
    public string OwnerToken { get; }

    public event Action<string>? OutputReceived;

    public event Action<int>? Exited;

    public bool IsRunning => _process is { HasExited: false };

    public ProcessStartInfo BuildStartInfo()
    {
        var psi = new ProcessStartInfo(_options.Executable)
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = true,
            CreateNoWindow = true,
            WorkingDirectory = _options.WorkingDirectory ?? Environment.CurrentDirectory,
        };
        foreach (var a in _options.BuildArguments())
        {
            psi.ArgumentList.Add(a);
        }

        foreach (var name in ApiKeyEnvironment.AllVariables)
        {
            psi.Environment.Remove(name);
        }

        psi.Environment[OwnerProof.TokenEnvironmentVariable] = OwnerToken;
        psi.Environment["PYTHONUNBUFFERED"] = "1";
        psi.Environment["PYTHONUTF8"] = "1";
        if (_apiKey is not null && ApiKeyEnvironment.VariableFor(_options.Provider.Vendor) is { } variable)
        {
            psi.Environment[variable] = _apiKey;
        }

        // Speech-to-text from another vendor than the model (e.g. OpenAI transcription with a ChatGPT plan).
        if (_speechKey is not null && _options.SpeechVendor is { } speechVendor && speechVendor != _options.Provider.Vendor &&
            ApiKeyEnvironment.VariableFor(speechVendor) is { } speechVariable)
        {
            psi.Environment[speechVariable] = _speechKey;
        }

        return psi;
    }

    public void Start()
    {
        if (IsRunning)
        {
            return;
        }

        var p = new Process { StartInfo = BuildStartInfo(), EnableRaisingEvents = true };
        p.OutputDataReceived += (_, e) => Emit(e.Data);
        p.ErrorDataReceived += (_, e) => Emit(e.Data);
        p.Exited += (_, _) => Exited?.Invoke(SafeExitCode(p));
        if (!p.Start())
        {
            throw new InvalidOperationException($"could not start {_options.Executable}");
        }

        p.BeginOutputReadLine();
        p.BeginErrorReadLine();
        _process = p;
    }

    /// <summary>Wait until the brain accepts TCP connections on its port, or it exits, or the timeout passes.</summary>
    public async Task<bool> WaitUntilListeningAsync(TimeSpan timeout, CancellationToken ct)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline && !ct.IsCancellationRequested)
        {
            if (_process is { HasExited: true })
            {
                return false;
            }

            if (await IsListeningAsync(_options.Port, ct).ConfigureAwait(false))
            {
                return true;
            }

            await Task.Delay(250, ct).ConfigureAwait(false);
        }

        return false;
    }

    public static async Task<bool> IsListeningAsync(int port, CancellationToken ct)
    {
        try
        {
            using var client = new TcpClient();
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(500);
            await client.ConnectAsync("127.0.0.1", port, cts.Token).ConfigureAwait(false);
            return true;
        }
        catch (Exception e) when (e is SocketException or OperationCanceledException)
        {
            return false;
        }
    }

    public async Task StopAsync()
    {
        var p = _process;
        _process = null;
        if (p is null)
        {
            return;
        }

        try
        {
            if (!p.HasExited)
            {
                // The brain exits when stdin closes in some launchers; kill the tree either way.
                try
                {
                    p.StandardInput.Close();
                }
                catch (IOException)
                {
                }

                p.Kill(entireProcessTree: true);
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                await p.WaitForExitAsync(cts.Token).ConfigureAwait(false);
            }
        }
        catch (Exception e) when (e is InvalidOperationException or OperationCanceledException or System.ComponentModel.Win32Exception)
        {
        }
        finally
        {
            p.Dispose();
        }
    }

    public ValueTask DisposeAsync() => new(StopAsync());

    private void Emit(string? line)
    {
        if (line is null)
        {
            return;
        }

        if (_apiKey is not null)
        {
            line = line.Replace(_apiKey, "[key]", StringComparison.Ordinal);
        }

        line = line.Replace(OwnerToken, "[owner token]", StringComparison.Ordinal);
        OutputReceived?.Invoke(line);
    }

    private static int SafeExitCode(Process p)
    {
        try
        {
            return p.ExitCode;
        }
        catch (InvalidOperationException)
        {
            return -1;
        }
    }
}
