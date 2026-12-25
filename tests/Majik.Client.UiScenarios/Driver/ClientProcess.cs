using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net.Sockets;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Majik.Client.UiScenarios.Driver;

/// <summary>
/// [Fact] for a UI scenario: Category=UiScenario, and skipped unless <c>MAJIK_UI_SCENARIOS=1</c>
/// (set by <c>tools/visual-check.ps1 -Full</c> / <c>-Tests</c>), so the normal
/// <c>dotnet test Majik.Client.sln</c> never starts Godot.
/// </summary>
[AttributeUsage(AttributeTargets.Method)]
public sealed class UiScenarioFactAttribute : FactAttribute
{
    public UiScenarioFactAttribute()
    {
        if (System.Environment.GetEnvironmentVariable("MAJIK_UI_SCENARIOS") != "1")
            Skip = "UI scenario (starts Godot): run with tools/visual-check.ps1 -Full or -Tests, or set MAJIK_UI_SCENARIOS=1";
    }
}

/// <summary>[Theory] for a UI scenario, skipped as <see cref="UiScenarioFactAttribute"/> is.</summary>
[AttributeUsage(AttributeTargets.Method)]
public sealed class UiScenarioTheoryAttribute : TheoryAttribute
{
    public UiScenarioTheoryAttribute() => Skip = new UiScenarioFactAttribute().Skip;
}

/// <summary>Every scenario class shares one collection: they run one after another (one window at a time).</summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class UiScenarioCollection
{
    public const string Name = "UiScenario";
}

/// <summary>
/// One Godot client process for a test class (an xUnit class fixture): started on first use with
/// <c>--scenario-host</c> (fixed size, offline, motion off, cues frozen), connected over
/// 127.0.0.1 on the port it prints, and stopped when the class is done. A change of window
/// size or display mode restarts it.
/// </summary>
public sealed class ClientProcess : IDisposable
{
    private Process? _process;
    private TcpClient? _tcp;
    private StreamReader? _reader;
    private StreamWriter? _writer;
    private readonly ConcurrentQueue<string> _output = new();

    public string? Size { get; private set; }
    private string? _decksDir;
    private (string?, string?) _precons;
    internal bool Headless { get; private set; }

    public static string RepoRoot { get; } = FindRoot();

    public static string ArtifactsRoot =>
        System.Environment.GetEnvironmentVariable("MAJIK_SCENARIO_ARTIFACTS") is { Length: > 0 } a ? a : Path.Combine(RepoRoot, "artifacts", "ui-scenarios");

    private static string FindRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "Majik.Client.sln"))) dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("Majik.Client.sln not found above the test binaries.");
    }

    private static string LauncherPath => Path.Combine(RepoRoot, "tools", "VisualCheck", "bin", "Debug", "net10.0", "Majik.Client.VisualCheck.exe");

    private static string GodotPath => Path.Combine(RepoRoot, "tools", "godot", "Godot_v4.7.2-stable_mono_win64", "Godot_v4.7.2-stable_mono_win64_console.exe");

    /// <summary>The last lines the client printed (for failure reports).</summary>
    public IReadOnlyList<string> OutputTail => _output.TakeLast(60).ToList();

    /// <summary>The card the preview sweep showed last: kept apart from the tail, which a dying
    /// client fills with its own errors.</summary>
    public string? LastSwept { get; private set; }

    public void EnsureStarted(string size, bool headless, string? decksDir = null, string? preconSource = null, string? preconCache = null)
    {
        if (_process is { HasExited: false } && Size == size && Headless == headless && _decksDir == decksDir
            && _precons == (preconSource, preconCache)) return;
        Stop();
        _decksDir = decksDir;
        _precons = (preconSource, preconCache);
        if (!File.Exists(GodotPath)) throw new InvalidOperationException($"Godot not found at {GodotPath}; run tools/get-godot.ps1.");
        var shots = Path.Combine(ArtifactsRoot, "_shots");
        Directory.CreateDirectory(shots);
        // Render on a private desktop through VisualCheck. MAJIK_SCENARIO_VISIBLE=1
        // allows a visible render for manual debugging.
        var visible = !headless && Environment.GetEnvironmentVariable("MAJIK_SCENARIO_VISIBLE") == "1";
        var hidden = !visible && !headless;
        if (hidden && !File.Exists(LauncherPath))
            throw new InvalidOperationException($"Launcher not found at {LauncherPath}; build tools/VisualCheck (the solution builds it).");
        var psi = new ProcessStartInfo(hidden ? LauncherPath : GodotPath)
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = !visible,
            WorkingDirectory = RepoRoot,
        };
        if (hidden)
            foreach (var a in new[] { "hidden", "--", GodotPath }) psi.ArgumentList.Add(a);
        if (headless) psi.ArgumentList.Add("--headless");
        if (!visible)
            foreach (var a in new[] { "--audio-driver", "Dummy" }) psi.ArgumentList.Add(a);
        foreach (var a in new[] { "--path", Path.Combine(RepoRoot, "game"), "--", "--scenario-host", "--offline", $"--resolution={size}", $"--scenario-out={shots}" })
            psi.ArgumentList.Add(a);
        if (decksDir != null) psi.ArgumentList.Add($"--decks-dir={decksDir}");
        if (preconSource != null) psi.ArgumentList.Add($"--precon-source={preconSource}");
        if (preconCache != null) psi.ArgumentList.Add($"--precon-cache={preconCache}");
        _output.Clear();
        LastSwept = null;
        var port = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        _process = new Process { StartInfo = psi, EnableRaisingEvents = true };
        void OnLine(string? line)
        {
            if (line == null) return;
            _output.Enqueue(line);
            if (line.StartsWith("[sweep] ", StringComparison.Ordinal)) LastSwept = line;
            while (_output.Count > 400) _output.TryDequeue(out _);
            if (Regex.Match(line, @"\[scenario-host\] port (\d+)") is { Success: true } m) port.TrySetResult(int.Parse(m.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture));
        }
        _process.OutputDataReceived += (_, e) => OnLine(e.Data);
        _process.ErrorDataReceived += (_, e) => OnLine(e.Data);
        _process.Exited += (_, _) => port.TrySetException(new InvalidOperationException("the client exited before it was ready"));
        _process.Start();
        Headless = headless;
        _process.BeginOutputReadLine();
        _process.BeginErrorReadLine();
        if (!port.Task.Wait(TimeSpan.FromSeconds(90)))
            throw new InvalidOperationException($"the client did not open its scenario port within 90 s:\n{string.Join("\n", OutputTail)}");
        _tcp = new TcpClient();
        _tcp.Connect("127.0.0.1", port.Task.Result);
        var stream = _tcp.GetStream();
        _reader = new StreamReader(stream, Encoding.UTF8);
        _writer = new StreamWriter(stream, new UTF8Encoding(false)) { AutoFlush = true, NewLine = "\n" };
        Size = size;
    }

    /// <summary>One request, one reply. A reply that does not come in time is a failure.</summary>
    public JsonObject Send(JsonObject request, TimeSpan timeout)
    {
        if (_writer == null || _reader == null) throw new InvalidOperationException("the client is not running");
        _writer.WriteLine(request.ToJsonString());
        var read = _reader.ReadLineAsync();
        if (!read.Wait(timeout))
        {
            var tail = string.Join("\n", OutputTail);
            Stop(); // the connection is out of step now: the next test starts a fresh client
            throw new TimeoutException($"no reply to {request["op"]} within {timeout.TotalSeconds:0} s:\n{tail}");
        }
        var line = read.Result ?? throw new IOException($"the client closed the connection (exit {(_process is { HasExited: true } p ? p.ExitCode : -1)}):\n{string.Join("\n", OutputTail)}");
        return JsonNode.Parse(line)!.AsObject();
    }

    /// <summary>Ask the client to quit, wait until it is gone, and return its exit code and
    /// everything it printed (for the shutdown scenario). The next scenario starts a fresh one.</summary>
    public (int ExitCode, IReadOnlyList<string> Output) QuitAndWait(TimeSpan timeout)
    {
        var process = _process ?? throw new InvalidOperationException("the client is not running");
        _writer!.WriteLine("{\"op\":\"quit\"}");
        if (!process.WaitForExit(timeout)) throw new TimeoutException($"the client did not exit:\n{string.Join("\n", OutputTail)}");
        process.WaitForExit(); // drains the redirected output
        var result = (process.ExitCode, (IReadOnlyList<string>)_output.ToArray());
        Stop();
        return result;
    }

    /// <summary>Ask the client to quit (it writes what it has yet to save), kill it if it has not
    /// in 5 s. False when the process is still there 30 s after the kill. The next scenario starts a
    /// fresh one.</summary>
    public bool Stop()
    {
        if (_process == null) return true;
        var gone = true;
        try
        {
            if (!_process.HasExited && _writer != null)
            {
                _writer.WriteLine("{\"op\":\"quit\"}");
                _process.WaitForExit(5000);
            }
        }
        catch (IOException) { /* already gone */ }
        try
        {
            if (!_process.HasExited) _process.Kill(entireProcessTree: true);
            gone = _process.WaitForExit(30_000); // a kill returns before the process has ended
        }
        catch (InvalidOperationException) { /* exited meanwhile */ }
        _tcp?.Dispose();
        _process.Dispose();
        _process = null;
        _tcp = null;
        _reader = null;
        _writer = null;
        Size = null;
        Headless = false;
        return gone;
    }

    public void Dispose() => Stop();
}
