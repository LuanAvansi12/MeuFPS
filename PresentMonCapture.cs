using System.Diagnostics;
using System.Globalization;
using System.IO;

namespace MeuFPS;

internal record GameTarget(int Pid, DateTime Started, string Name, string Key, bool Detected)
{
    public string Label => $"{Name} · PID {Pid}" + (Detected ? " · jogo detectado" : "");
    internal bool Matches(int pid, DateTime started) => Pid == pid && Started == started;
    internal static GameTarget[] Find()
    {
        var games = new List<GameTarget>();
        var buffer = new System.Text.StringBuilder(2048);
        foreach (var p in Process.GetProcesses())
        {
            using (p)
            try
            {
                if (p.Id == Environment.ProcessId || p.SessionId == 0) continue;
                var window = p.MainWindowHandle;
                var name = p.ProcessName;
                if (window == IntPtr.Zero && !ProcessSafetyService.IsGame(name, null, window)) continue;
                var path = ProcessSafetyService.ReadExecutable(p.Id, buffer, false).Path;
                if (path == null) continue;
                var key = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
                    System.Text.Encoding.UTF8.GetBytes(path.ToUpperInvariant())));
                games.Add(new(p.Id, p.StartTime.ToUniversalTime(), name, key,
                    ProcessSafetyService.IsGame(name, path, window)));
            }
            catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException) { }
        }
        return games.OrderByDescending(p => p.Detected).ThenBy(p => p.Name).ToArray();
    }
}

// PresentMon console v1_metrics. Frame timestamps and Stopwatch share Windows QPC.
internal sealed class FrameStream(int pid, long origin)
{
    private sealed class Chain
    {
        internal readonly List<float> Times = [];
        internal readonly List<FramePoint> Points = [];
        private int _second = -1, _count;
        private double _sum;
        internal void Add(int second, float ms)
        {
            if (second < _second) return;
            if (second != _second)
            {
                FinishBucket();
                _second = second;
                _sum = 0;
                _count = 0;
            }
            Times.Add(ms);
            _sum += ms;
            _count++;
        }
        internal void FinishBucket()
        {
            if (_count > 0) Points.Add(new(_second, 1000 * _count / _sum, _sum / _count));
        }
    }
    private readonly Dictionary<string, Chain> _chains = [];
    private Chain? _primary;
    private int _pid, _swap, _time, _ms, _required, _count;
    internal bool Full => _count >= 3000000;
    internal void Accept(string line)
    {
        if (Full) return;
        if (_required == 0)
        {
            var fields = line.TrimStart('\uFEFF').Split(',');
            int Index(string column) => Array.FindIndex(fields, s => s.Equals(column, StringComparison.OrdinalIgnoreCase));
            _pid = Index("ProcessID"); _swap = Index("SwapChainAddress");
            _time = Index("QPCTime"); _ms = Index("msBetweenPresents");
            int[] indices = [_pid, _swap, _time, _ms];
            if (indices.Min() >= 0) _required = indices.Max() + 1;
            return;
        }
        Span<Range> parts = stackalloc Range[48];
        var csv = line.AsSpan();
        if (csv.Split(parts, ',') < _required || _required > parts.Length ||
            !int.TryParse(csv[parts[_pid]], out var id) || id != pid ||
            !long.TryParse(csv[parts[_time]], out var qpc) || qpc < origin ||
            !float.TryParse(csv[parts[_ms]], NumberStyles.Float, CultureInfo.InvariantCulture, out var ms) ||
            !float.IsFinite(ms) || ms <= 0) return;
        var second = (qpc - origin) / Stopwatch.Frequency;
        if (second > 14400) return;
        var key = csv[parts[_swap]].ToString();
        if (key.Length == 0) return;
        lock (_chains)
        {
            if (!_chains.TryGetValue(key, out var chain))
            {
                if (_chains.Count >= 8) return;
                _chains.Add(key, chain = new());
            }
            chain.Add((int)second, ms);
            _count++;
            if (_primary == null || chain.Times.Count > _primary.Times.Count) _primary = chain;
        }
    }
    internal FramePoint[] Recent()
    {
        lock (_chains) return _primary?.Points.TakeLast(60).ToArray() ?? [];
    }
    internal Match? Finish(GameTarget game, DateTimeOffset date, double duration, HardwarePoint[] hardware, string settings)
    {
        if (_primary == null) return null;
        _primary.FinishBucket();
        var stats = FrameStats.Calculate(_primary.Times.ToArray());
        if (stats == null) return null;
        var note = _chains.Count > 1 ? "Várias superfícies. Usada a de maior número de quadros. " : "";
        if (Full || duration >= 14400) note += "Limite de captura atingido.";
        return new(Guid.NewGuid(), game.Name, game.Key, date, duration, stats, _primary.Points.ToArray(), hardware, settings, note);
    }
}

internal sealed class PresentMonCapture(GameTarget game, string settings)
{
    internal static readonly string ConsolePath = Path.Combine(AppContext.BaseDirectory, "PresentMon", "PresentMon.exe");
    private readonly string _session = $"MeuFPS-{Guid.NewGuid():N}";
    private readonly TaskCompletionSource _stop = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly long _origin = Stopwatch.GetTimestamp();
    private readonly DateTimeOffset _date = DateTimeOffset.Now;
    private readonly List<HardwarePoint> _hardware = [];
    private FrameStream? _frames;
    private double _nextGraphics, _nextTemperature;
    internal double? ReadTemperature()
    {
        if (Seconds < _nextTemperature) return null;
        var sensors = HardwareInventory.CpuTemperatures();
        _nextTemperature = Seconds + (sensors.Count == 0 ? 60 : 10);
        return sensors.Count > 0 ? sensors.Max(t => t.Value) : null;
    }
    internal double Seconds => Stopwatch.GetElapsedTime(_origin).TotalSeconds;
    internal bool NeedsGraphics => Seconds >= _nextGraphics;
    internal HardwarePoint Sample(double at, HardwareTelemetry h, AdapterSample[]? gpu)
    {
        if (gpu != null) _nextGraphics = at + 5;
        var point = new HardwarePoint(at, h.CpuValid ? h.CpuPercent : null,
                h.GpuSampleAt > 0 ? h.GpuPercent : null, h.TotalMemoryBytes > 0 ? h.MemoryPercent : null,
                h.CpuTemperatureCelsius, h.GpuTemperatureCelsius, gpu ?? []);
        lock (_hardware) _hardware.Add(point);
        return point;
    }
    internal FramePoint[] Recent() => _frames?.Recent() ?? [];
    internal void Stop() => _stop.TrySetResult();
    internal Task<Task> WaitForEnd(Task collector, Task gameExit, Task reader) =>
        Task.WhenAny(collector, gameExit, _stop.Task, reader);
    private ProcessStartInfo Command(string args) => new(ConsolePath, $"--session_name {_session} {args}")
    {
        WorkingDirectory = Path.GetDirectoryName(ConsolePath)!, UseShellExecute = false,
        CreateNoWindow = true, RedirectStandardError = true, RedirectStandardOutput = true
    };

    internal async Task<Match> RunAsync()
    {
        using var target = Process.GetProcessById(game.Pid);
        if (!game.Matches(target.Id, target.StartTime.ToUniversalTime()) || target.HasExited)
            throw new InvalidOperationException("O processo mudou. Atualize a lista de jogos.");
        if (_stop.Task.IsCompleted) throw new OperationCanceledException("Captura cancelada antes do início.");
        var frames = _frames = new FrameStream(game.Pid, _origin);
        using var pm = Process.Start(Command($"--process_id {game.Pid} --output_stdout --no_console_stats --v1_metrics --qpc_time " +
            "--no_track_input --no_track_display --no_track_gpu --terminate_on_proc_exit --timed 14400 --terminate_after_timed"))
            ?? throw new InvalidOperationException("Não foi possível iniciar o PresentMon.");
        var errors = pm.StandardError.ReadToEndAsync();
        async Task Pump()
        {
            while (await pm.StandardOutput.ReadLineAsync().ConfigureAwait(false) is { } line)
            {
                frames.Accept(line);
                if (frames.Full) Stop();
            }
        }
        var pump = Pump();
        using var cancel = new CancellationTokenSource();
        var exit = pm.WaitForExitAsync();
        var gameExit = target.WaitForExitAsync(cancel.Token);
        try
        {
            await WaitForEnd(exit, gameExit, pump);
        }
        finally
        {
            cancel.Cancel();
            // Address only our private ETW session, never the game or another capture.
            for (int attempt = 0; attempt < 3 && !pm.HasExited; attempt++)
            {
                if (await Task.WhenAny(exit, Task.Delay(300)) == exit) break;
                using var stop = Process.Start(Command("--terminate_existing_session"));
                if (stop != null) await Task.WhenAny(stop.WaitForExitAsync(), Task.Delay(1200));
            }
            if (!pm.HasExited && await Task.WhenAny(exit, Task.Delay(2000)) != exit)
                throw new IOException("O PresentMon não confirmou o fim da sessão. Verifique o console antes de iniciar outra captura.");
        }
        await pump;
        await errors;
        if (pm.ExitCode != 0 && !_stop.Task.IsCompleted && !target.HasExited)
            throw new InvalidOperationException($"PresentMon retornou {pm.ExitCode}. Confira a versão e a permissão de leitura ETW.");
        HardwarePoint[] hardware;
        lock (_hardware) hardware = _hardware.ToArray();
        return frames.Finish(game, _date, Seconds, hardware, settings)
            ?? throw new InvalidOperationException("Nenhum intervalo válido. Confira o processo, o PresentMon e as permissões ETW.");
    }
}
