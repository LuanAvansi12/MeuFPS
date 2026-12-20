using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace MeuFPS;

internal enum DiagnosticSeverity { Problem, Attention, Unknown, Normal }
internal enum DiagnosticContext { Unknown, Light, Game }
internal sealed record DiagnosticFinding(string Title, DiagnosticSeverity Severity, string Evidence,
    string Advice, string Source, int? Tab = null)
{
    public string Category { get; init; } = "Desempenho e sistema";
    public string Label => Severity switch
    {
        DiagnosticSeverity.Problem => "×  Problema confirmado",
        DiagnosticSeverity.Attention => "!  Atenção",
        DiagnosticSeverity.Normal => "✓  Normal",
        _ => "—  Dados insuficientes"
    };
    public string? Action => Tab switch { 2 => "Ver processos", 3 => "Abrir limpeza", _ => null };
}

internal record struct PowerReading(string? Plan, bool? Battery);
internal record struct MemoryReading(bool? Low, double? Commit);
internal record struct SensorPoint(long Time, HardwareTelemetry Data, MemoryReading Pressure);
internal record struct ProcessPoint(ProcessIdentity Id, string Name, double? Cpu, long? Bytes);
internal sealed record DiagnosticSnapshot(List<SensorPoint> Sensors, List<ProcessPoint[]> Processes,
    DiagnosticContext Context, PowerReading Power, StorageDriveSnapshot[] Drives, DiagnosticFinding[] Settings)
{
    internal GraphicsPoint[] Graphics { get; init; } = [];
}

// Relative timestamps allow future frame events to share the observation timeline.
internal readonly record struct GraphicsPoint(long Time, AdapterSample[] Adapters);

// One bounded observation, fed by the existing UI sampling loop.
internal sealed class ComputerAnalysisService
{
    private readonly long _start = Environment.TickCount64;
    private readonly List<SensorPoint> _sensors = [];
    private readonly List<ProcessPoint[]> _processes = [];
    private long _nextProcess, _nextGraphics;
    private readonly List<GraphicsPoint> _graphics = [];
    internal bool HasGraphics => _graphics.Any(p => p.Adapters.Length > 0) || _sensors.Any(p => p.Data.GpuPercent.HasValue);
    internal bool HasProcesses => _processes.Any(p => p.Length > 0);
    internal bool NeedsGraphics => Environment.TickCount64 >= _nextGraphics;

    internal void AddGraphics(AdapterSample[] adapters)
    {
        _nextGraphics = Environment.TickCount64 + 5000;
        _graphics.Add(new(Environment.TickCount64 - _start, adapters));
    }
    private bool _game;
    internal bool NeedsProcesses => Environment.TickCount64 >= _nextProcess;
    internal static readonly TimeSpan Duration = TimeSpan.FromSeconds(25);

    internal void Add(HardwareTelemetry sample, MemoryReading pressure)
    {
        if (sample.GpuSampleAt < _start) sample = sample with { GpuSampleAt = 0 };
        if (_sensors.Count < 16) _sensors.Add(new(Environment.TickCount64 - _start, sample, pressure));
    }

    internal void Add(ProcessMonitorResult sample)
    {
        _game |= sample.GameDetected;
        if (!NeedsProcesses || _processes.Count >= 5) return;
        _nextProcess = Environment.TickCount64 + 5500;
        _processes.Add(sample.Processes.Where(p => p.StartedAtUtc.HasValue && p.Pid > 4)
            .Select(p => new ProcessPoint(p.Identity, p.Name, _processes.Count > 0 && p.CpuAvailable ? p.CpuPercent : null,
                p.MemoryAvailable ? p.MemoryBytes : null)).ToArray());
    }

    internal DiagnosticSnapshot Finish(bool light, PowerReading power, StorageDriveSnapshot[] drives,
        DiagnosticFinding[] settings) => new(_sensors, _processes,
            _game ? DiagnosticContext.Game : light && _processes.Count >= 2 ? DiagnosticContext.Light : DiagnosticContext.Unknown,
            power, drives, settings) { Graphics = _graphics.ToArray() };
}

internal static class AnalysisNative
{
    [DllImport("powrprof.dll")]
    private static extern uint PowerGetActiveScheme(IntPtr root, out IntPtr scheme);
    [DllImport("kernel32.dll")]
    private static extern IntPtr LocalFree(IntPtr memory);
    [DllImport("kernel32.dll")]
    private static extern bool GetSystemPowerStatus(out PowerStatus status);
    [StructLayout(LayoutKind.Sequential)]
    private struct PowerStatus { public byte Ac, Flag, Percent, Saver; public uint Life, Full; }

    internal static Guid ActivePlan()
    {
        if (PowerGetActiveScheme(IntPtr.Zero, out var ptr) != 0 || ptr == IntPtr.Zero) return Guid.Empty;
        try { return Marshal.PtrToStructure<Guid>(ptr); }
        finally { LocalFree(ptr); }
    }

    internal static PowerReading Power()
    {
        var plan = ActivePlan().ToString() switch
                {
                    "00000000-0000-0000-0000-000000000000" => null,
                    "381b4222-f694-41f0-9685-ff5bb260df2e" => "Equilibrado",
                    "8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c" => "Alto desempenho",
                    "a1841308-3541-4fab-bc81-f71556f20b4a" => "Economia de energia",
                    _ => "Plano personalizado"
                };
        return new(plan, GetSystemPowerStatus(out var status) && status.Ac <= 1 ? status.Ac == 0 : null);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Performance
    {
        public uint Size;
        public nuint Total, Limit, Peak, Physical, Available, Cache, Kernel, Paged, NonPaged, PageSize;
        public uint Handles, Processes, Threads;
    }
    [DllImport("psapi.dll")]
    private static extern bool GetPerformanceInfo(out Performance info, uint size);
    [DllImport("kernel32.dll")]
    private static extern SafeFileHandle CreateMemoryResourceNotification(int type);
    [DllImport("kernel32.dll")]
    private static extern bool QueryMemoryResourceNotification(SafeFileHandle handle, out bool low);

    internal static MemoryReading Memory()
    {
        using var handle = CreateMemoryResourceNotification(0);
        return new(!handle.IsInvalid && QueryMemoryResourceNotification(handle, out var low) ? low : null,
            GetPerformanceInfo(out var info, (uint)Marshal.SizeOf<Performance>()) && info.Limit > 0
                ? 100d * info.Total / info.Limit : null);
    }
}
