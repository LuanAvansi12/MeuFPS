using Microsoft.Win32;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;

namespace MeuFPS;

public sealed class ProcessMonitorService
{
    private Dictionary<ProcessIdentity, TimeSpan> _previousCpu = [];
    private long _previousSampleAt;
    private static readonly int CurrentSessionId = ReadCurrentSessionId();

    public ProcessMonitorResult Read()
    {
        var sampledAt = Stopwatch.GetTimestamp();
        var elapsedMs = _previousSampleAt == 0 ? 0 : Stopwatch.GetElapsedTime(_previousSampleAt, sampledAt).TotalMilliseconds;
        var nextCpu = new Dictionary<ProcessIdentity, TimeSpan>();
        var snapshots = new List<ProcessSnapshot>();
        var restricted = 0;
        var gameRunning = false;
        var executableBuffer = new StringBuilder(1024);

        foreach (var process in Process.GetProcesses())
        {
            using (process)
            {
                var pid = process.Id;
                var name = TryRead(() => process.ProcessName, "") ?? "";
                var session = TryRead(() => process.SessionId, -1);
                var memory = TryRead<long?>(() => process.WorkingSet64, null);
                var threads = TryRead(() => process.Threads.Count, 0);
                var window = session > 0 ? TryRead(() => process.MainWindowHandle, IntPtr.Zero) : IntPtr.Zero;
                var (path, critical) = pid > 4
                    ? ProcessSafetyService.ReadExecutable(pid, executableBuffer, window != IntPtr.Zero && session == CurrentSessionId)
                    : (null, null);
                var started = TryRead<DateTime?>(() => process.StartTime.ToUniversalTime(), null);
                var totalCpu = TryRead<TimeSpan?>(() => process.TotalProcessorTime, null);

                var identity = new ProcessIdentity(pid, started);
                double? cpu = null;
                if (started.HasValue && totalCpu is TimeSpan total)
                {
                    nextCpu[identity] = total;
                    if (elapsedMs > 0 && _previousCpu.TryGetValue(identity, out var previous) && total >= previous)
                        cpu = Math.Clamp((total - previous).TotalMilliseconds / (elapsedMs * Environment.ProcessorCount) * 100, 0, 100);
                }

                var safety = ProcessSafetyService.Classify(pid, name, path, window != IntPtr.Zero, session, critical, CurrentSessionId);
                if (!started.HasValue && safety.CanTerminate)
                    safety = ProcessSafetyAssessment.ReadOnly("Não foi possível verificar a identidade desta instância.");
                if (session != 0 && ProcessSafetyService.IsGame(name, path, safety.CanTerminate ? window : IntPtr.Zero))
                    gameRunning = true;

                var state = name.Length == 0 || memory is null || started is null ? "Informações parciais" : "Em execução";
                if (state == "Informações parciais") restricted++;
                snapshots.Add(new(pid, name, cpu ?? 0, memory ?? 0, threads, state, path, window != IntPtr.Zero,
                    session, critical == true, safety, started, cpu.HasValue, memory.HasValue));
            }
        }

        if (gameRunning)
            foreach (var snapshot in snapshots.Where(snapshot => snapshot.CanTerminate))
                snapshot.Safety = ProcessSafetyService.GameRunning;

        _previousCpu = nextCpu;
        _previousSampleAt = sampledAt;
        return new(snapshots, Math.Min(100d, snapshots.Sum(p => p.CpuPercent)), snapshots.Sum(p => p.MemoryBytes), restricted, gameRunning);
    }

    internal static T TryRead<T>(Func<T> read, T fallback)
    {
        try { return read(); }
        catch (Exception exception) when (exception is InvalidOperationException or System.ComponentModel.Win32Exception
            or NotSupportedException or ArgumentException or UnauthorizedAccessException)
        {
            return fallback;
        }
    }

    private static int ReadCurrentSessionId()
    {
        using var process = Process.GetCurrentProcess();
        return TryRead(() => process.SessionId, -1);
    }
}

public static class ProcessSafetyService
{
    private const uint ProcessQueryLimitedInformation = 0x1000;
    private static readonly HashSet<string> ProtectedNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "system", "idle", "registry", "memory compression", "secure system",
        "smss", "csrss", "wininit", "services", "lsass", "svchost", "fontdrvhost",
        "winlogon", "dwm", "explorer", "sihost", "taskhostw", "conhost", "audiodg",
        "spoolsv", "searchhost", "searchindexer", "startmenuexperiencehost", "shellexperiencehost",
        "securityhealthservice", "securityhealthsystray", "msmpeng", "mpdefendercoreservice",
        "mssense", "senseir", "nissrv", "wudfhost", "avp", "ekrn", "egui"
    };

    private static readonly string[] ProtectedPrefixes =
    {
        "cs2", "steam", "faceit", "easyanticheat", "vgc", "vgtray", "battleye",
        "nvcontainer", "atiesrxx", "atieclxx", "amdrsserv", "rtkauduservice", "meufps",
        "riotclient", "beservice", "vgk", "avast", "avgsvc", "mbam", "bdservicehost",
        "mcafee", "norton", "sophos", "sentinelagent", "crowdstrike"
    };

    private static readonly string[] GameDirectories =
        [@"\steamapps\common\", @"\riot games\", @"\epic games\", @"\xboxgames\", @"\gog galaxy\games\"];
    private static readonly HashSet<string> GameNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "cs2", "csgo", "valorant", "valorant-win64-shipping", "r5apex", "overwatch", "cod",
        "fortniteclient-win64-shipping", "tslgame", "rainbowsix", "rainbowsix_vulkan", "bf2042"
    };
    private static readonly string WindowsDirectory = DirectoryPrefix(Environment.SpecialFolder.Windows);
    private static readonly string UserDirectory = DirectoryPrefix(Environment.SpecialFolder.UserProfile);
    internal static readonly ProcessSafetyAssessment GameRunning =
        ProcessSafetyAssessment.Protected("Jogo em execução. O MeuFPS preserva os aplicativos que podem dar suporte à sessão.");

    public static ProcessSafetyAssessment Classify(int pid, string name, string? executablePath, bool hasMainWindow, int sessionId, bool? isCritical, int? currentSessionId = null)
    {
        if (pid <= 4 || pid == Environment.ProcessId)
            return ProcessSafetyAssessment.Protected("Processo essencial ou pertencente ao próprio MeuFPS.");
        if (isCritical == true)
            return ProcessSafetyAssessment.Protected("O Windows marcou este processo como crítico para o sistema.");
        if (sessionId == 0)
            return ProcessSafetyAssessment.Protected("Processo da sessão de serviços do Windows.");
        if (ProtectedNames.Contains(name) || ProtectedPrefixes.Any(prefix => name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)))
            return ProcessSafetyAssessment.Protected("Componente do Windows, do jogo, da plataforma ou de hardware protegido pelo MeuFPS.");
        if (IsGame(name, executablePath, IntPtr.Zero))
            return ProcessSafetyAssessment.Protected("Jogo identificado pela origem do executável ou pela lista de jogos protegidos.");
        if (string.IsNullOrWhiteSpace(executablePath) || !Path.IsPathFullyQualified(executablePath))
            return ProcessSafetyAssessment.ReadOnly("Não foi possível confirmar a origem do executável.");

        string normalizedPath;
        try { normalizedPath = Path.GetFullPath(executablePath); }
        catch { return ProcessSafetyAssessment.ReadOnly("O caminho do executável não pôde ser validado."); }
        if (normalizedPath.StartsWith(WindowsDirectory, StringComparison.OrdinalIgnoreCase))
            return ProcessSafetyAssessment.Protected("Executável localizado na pasta do Windows.");
        if (sessionId < 0 || (currentSessionId.HasValue && sessionId != currentSessionId))
            return ProcessSafetyAssessment.ReadOnly("A sessão do processo não foi confirmada como a sessão atual.");
        if (!hasMainWindow)
            return ProcessSafetyAssessment.ReadOnly("Processo sem janela principal. O fechamento normal não está disponível.");
        if (isCritical is null || string.IsNullOrWhiteSpace(name))
            return ProcessSafetyAssessment.ReadOnly("O Windows não confirmou se o processo é crítico ou a identificação está incompleta.");
        if (normalizedPath.StartsWith(UserDirectory, StringComparison.OrdinalIgnoreCase))
            return ProcessSafetyAssessment.Attention("Executável na pasta do usuário. Confirme o aplicativo e salve qualquer trabalho aberto.");
        return ProcessSafetyAssessment.Selectable("Aplicativo com janela própria. Salve o trabalho aberto antes de solicitar o fechamento.");
    }

    private static string DirectoryPrefix(Environment.SpecialFolder folder) =>
        Path.TrimEndingDirectorySeparator(Environment.GetFolderPath(folder)) + Path.DirectorySeparatorChar;

    internal static bool IsWindowsExecutable(string? path) =>
        path?.StartsWith(WindowsDirectory, StringComparison.OrdinalIgnoreCase) == true;

    internal static bool IsGame(string name, string? path, IntPtr window)
    {
        if (GameNames.Contains(name) || (path is not null &&
            GameDirectories.Any(directory => path.Contains(directory, StringComparison.OrdinalIgnoreCase))))
            return true;
        if (window == IntPtr.Zero || IsZoomed(window) || !IsWindowVisible(window) || !GetWindowRect(window, out var bounds))
            return false;
        var monitor = MonitorFromWindow(window, 0);
        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        return monitor != IntPtr.Zero && GetMonitorInfo(monitor, ref info) &&
            Math.Abs(bounds.Left - info.Monitor.Left) <= 2 && Math.Abs(bounds.Top - info.Monitor.Top) <= 2 &&
            Math.Abs(bounds.Right - info.Monitor.Right) <= 2 && Math.Abs(bounds.Bottom - info.Monitor.Bottom) <= 2;
    }

    internal static (string? Path, bool? Critical) ReadExecutable(int pid, StringBuilder buffer, bool checkCritical)
    {
        var handle = OpenProcess(ProcessQueryLimitedInformation, false, pid);
        if (handle == IntPtr.Zero) return (null, null);
        try
        {
            buffer.Clear();
            var length = buffer.Capacity;
            var path = QueryFullProcessImageName(handle, 0, buffer, ref length) && length > 0 ? buffer.ToString() : null;
            bool? critical = checkCritical && IsProcessCritical(handle, out var value) ? value : null;
            return (path, critical);
        }
        finally { CloseHandle(handle); }
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint desiredAccess, bool inheritHandle, int processId);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool QueryFullProcessImageName(IntPtr processHandle, uint flags, StringBuilder path, ref int length);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsProcessCritical(IntPtr processHandle, [MarshalAs(UnmanagedType.Bool)] out bool critical);

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(IntPtr handle);

    [StructLayout(LayoutKind.Sequential)]
    private struct WindowRect { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo { public int Size; public WindowRect Monitor, Work; public uint Flags; }
    [DllImport("user32.dll")] private static extern bool IsZoomed(IntPtr window);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr window);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr window, out WindowRect bounds);
    [DllImport("user32.dll")] private static extern IntPtr MonitorFromWindow(IntPtr window, uint flags);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);
}

public sealed class ProcessPreparationProfileService
{
    private readonly string _path;
    public ProcessPreparationProfileService(string path) => _path = path;

    public ProcessPreparationProfile Load()
    {
        try
        {
            if (!File.Exists(_path)) return ProcessPreparationProfile.Empty;
            using var json = JsonDocument.Parse(File.ReadAllText(_path));
            if (json.RootElement.ValueKind == JsonValueKind.Array)
                return new([], Normalize(json.RootElement.Deserialize<string[]>()));
            var saved = json.RootElement.Deserialize<ProcessPreparationProfile>();
            return saved is null ? ProcessPreparationProfile.Empty
                : new(Normalize(saved.ExecutablePaths), Normalize(saved.LegacyNames));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        {
            return ProcessPreparationProfile.Empty;
        }
    }

    public void Save(ProcessPreparationProfile profile)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        var normalized = new ProcessPreparationProfile(Normalize(profile.ExecutablePaths), Normalize(profile.LegacyNames));
        var temporary = _path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temporary, JsonSerializer.Serialize(normalized, new JsonSerializerOptions { WriteIndented = true }));
            File.Move(temporary, _path, overwrite: true);
        }
        finally { File.Delete(temporary); }
    }

    private static string[] Normalize(IEnumerable<string>? entries) => entries?
        .Where(entry => !string.IsNullOrWhiteSpace(entry))
        .Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(entry => entry, StringComparer.OrdinalIgnoreCase).ToArray() ?? [];
}

public sealed class ProcessTerminationService
{
    public static string? ValidateTarget(ProcessSnapshot snapshot, ProcessSnapshot current, bool attentionConfirmed)
    {
        if (!snapshot.Identity.Matches(current.Identity) ||
            !string.Equals(snapshot.Name, current.Name, StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(snapshot.ExecutablePath, current.ExecutablePath, StringComparison.OrdinalIgnoreCase))
            return "A identidade do processo mudou; ação cancelada.";
        if (!current.CanTerminate)
            return current.SafetyReason;
        return current.Safety.Level == ProcessSafetyLevel.Attention && !attentionConfirmed
            ? "O processo exige confirmação adicional." : null;
    }

    public async Task<ProcessTerminationResult> CloseAsync(ProcessSnapshot snapshot, bool force, bool simulate,
        CancellationToken cancellationToken = default, bool attentionConfirmed = false)
    {
        if (ValidateTarget(snapshot, snapshot, attentionConfirmed) is { } rejection)
            return new(snapshot.Pid, snapshot.Name, false, false, simulate, rejection, snapshot.ExecutablePath, false);
        if (simulate)
            return new(snapshot.Pid, snapshot.Name, true, false, true, "Fechamento simulado.", snapshot.ExecutablePath, snapshot.HasMainWindow);

        try
        {
            using var process = Process.GetProcessById(snapshot.Pid);
            // Keep the process object open across validation and the action so its PID cannot be reused.
            _ = process.SafeHandle;
            if (!snapshot.Identity.Matches(new(process.Id, process.StartTime.ToUniversalTime())))
                return new(snapshot.Pid, snapshot.Name, false, false, false, "O PID agora pertence a outra instância.", null, false);

            var current = await Task.Run(() => new ProcessMonitorService().Read().Processes
                .FirstOrDefault(item => item.Pid == snapshot.Pid), cancellationToken);
            if (current is null || process.HasExited)
                return new(snapshot.Pid, snapshot.Name, false, false, false, "O processo já saiu.", null, false);
            if (ValidateTarget(snapshot, current, attentionConfirmed) is { } reason)
                return new(snapshot.Pid, snapshot.Name, false, false, false, reason, current.ExecutablePath, false);
            var currentPath = current.ExecutablePath;
            var hasMainWindow = current.HasMainWindow;

            if (force)
            {
                process.Kill(entireProcessTree: false);
                var exited = await WaitForExitAsync(process, TimeSpan.FromSeconds(4), cancellationToken);
                return new(snapshot.Pid, snapshot.Name, exited, false, false, exited ? "Encerrado à força após confirmação." : "O processo não confirmou o encerramento.", currentPath, hasMainWindow);
            }

            if (!process.CloseMainWindow())
                return new(snapshot.Pid, snapshot.Name, false, true, false, "O aplicativo não aceitou o pedido de fechamento normal.", currentPath, hasMainWindow);
            var closed = await WaitForExitAsync(process, TimeSpan.FromSeconds(4), cancellationToken);
            return new(snapshot.Pid, snapshot.Name, closed, !closed, false, closed ? "Aplicativo fechado normalmente." : "O aplicativo não fechou dentro do tempo limite.", currentPath, hasMainWindow);
        }
        catch (ArgumentException)
        {
            return new(snapshot.Pid, snapshot.Name, true, false, false, "O processo já havia sido encerrado.", snapshot.ExecutablePath, false);
        }
        catch (Exception ex)
        {
            return new(snapshot.Pid, snapshot.Name, false, false, false, ex.Message, snapshot.ExecutablePath, false);
        }
    }

    private static async Task<bool> WaitForExitAsync(Process process, TimeSpan timeout, CancellationToken cancellationToken)
    {
        using var timeoutSource = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutSource.CancelAfter(timeout);
        try { await process.WaitForExitAsync(timeoutSource.Token); return true; }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested) { return process.HasExited; }
    }
}

public static class AutomaticProcessCandidateSelector
{
    private const long RelevantMemoryBytes = 100L * 1024 * 1024;
    private const double RelevantCpuPercent = 0.5;

    public static IReadOnlyList<ProcessSnapshot> Select(IEnumerable<ProcessSnapshot> processes, int maximum = 8) =>
        processes
            .Where(process => process.CanTerminate && ((process.MemoryAvailable && process.MemoryBytes >= RelevantMemoryBytes) ||
                (process.CpuAvailable && process.CpuPercent >= RelevantCpuPercent)))
            .OrderByDescending(process => process.CpuPercent)
            .ThenByDescending(process => process.MemoryBytes)
            .Take(Math.Max(1, maximum))
            .ToArray();
}

public sealed class HardwareTelemetryService
{
    private ulong? _previousIdle;
    private ulong? _previousKernel;
    private ulong? _previousUser;

    private readonly Func<(double? Usage, double? Temperature, string Source)> _gpuSensor;
    private (double? Usage, double? Temperature, string Source)? _gpuSample;
    private long _gpuRefreshAt, _gpuSampleAt, _lastCpuAt;

    public HardwareTelemetryService() : this(ReadNvidiaTelemetry) { }

    internal HardwareTelemetryService(Func<(double?, double?, string)> gpuSensor) => _gpuSensor = gpuSensor;

    internal (double? Usage, double? Temperature, string Source) SampleGpu(long nowMs)
    {
        if (_gpuSample is { } cached && nowMs < _gpuRefreshAt) return cached;
        var sample = _gpuSensor();
        _gpuSample = sample;
        _gpuSampleAt = nowMs;
        _gpuRefreshAt = nowMs + (sample.Usage is null && sample.Temperature is null ? 30000 : 5000);
        return sample;
    }

    internal static long ReadAvailableMemory()
    {
        var memory = new TelemetryMemoryStatus();
        return GlobalMemoryStatusEx(memory) ? (long)memory.AvailablePhysical : 0;
    }

    public HardwareTelemetry Read()
    {
        var cpu = ReadCpuUsage(out var valid);
        var memory = new TelemetryMemoryStatus();
        var memoryPercent = GlobalMemoryStatusEx(memory) ? memory.MemoryLoad : 0d;
        var (gpu, gpuTemperature, source) = SampleGpu(Environment.TickCount64);

        // O Windows não oferece uma API universal e confiável para a temperatura do processador.
        // Evitamos exibir a zona térmica ACPI como se fosse a temperatura real dos núcleos.
        return new(
            cpu,
            memoryPercent,
            gpu,
            gpuTemperature,
            null,
            source,
            memory.AvailablePhysical > long.MaxValue ? long.MaxValue : (long)memory.AvailablePhysical,
            memory.TotalPhysical > long.MaxValue ? long.MaxValue : (long)memory.TotalPhysical, valid, _gpuSampleAt);
    }

    private double ReadCpuUsage(out bool valid)
    {
        valid = false;
        if (!GetSystemTimes(out var idleTime, out var kernelTime, out var userTime)) return 0;
        var now = Environment.TickCount64;
        var stale = now - _lastCpuAt > 5000;
        _lastCpuAt = now;
        var idle = ToUInt64(idleTime);
        var kernel = ToUInt64(kernelTime);
        var user = ToUInt64(userTime);
        if (_previousIdle is null || stale)
        {
            _previousIdle = idle; _previousKernel = kernel; _previousUser = user;
            return 0;
        }

        var idleDelta = idle - _previousIdle.Value;
        var totalDelta = (kernel - _previousKernel!.Value) + (user - _previousUser!.Value);
        _previousIdle = idle; _previousKernel = kernel; _previousUser = user;
        valid = totalDelta > 0 && idleDelta <= totalDelta;
        return !valid ? 0 : Math.Clamp((totalDelta - idleDelta) * 100d / totalDelta, 0, 100);
    }

    private static (double? Usage, double? Temperature, string Source) ReadNvidiaTelemetry()
    {
        try
        {
            var systemPath = Environment.GetFolderPath(Environment.SpecialFolder.System);
            var candidates = new[]
            {
                Path.Combine(systemPath, "nvidia-smi.exe"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "NVIDIA Corporation", "NVSMI", "nvidia-smi.exe"),
                "nvidia-smi.exe"
            };
            foreach (var candidate in candidates)
            {
                if (Path.IsPathRooted(candidate) && !File.Exists(candidate)) continue;
                using var process = Process.Start(new ProcessStartInfo(candidate, "--query-gpu=utilization.gpu,temperature.gpu --format=csv,noheader,nounits")
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    WindowStyle = ProcessWindowStyle.Hidden
                });
                if (process is null) continue;
                var outputTask = process.StandardOutput.ReadToEndAsync();
                var errorTask = process.StandardError.ReadToEndAsync();
                if (!process.WaitForExit(1200)) { try { process.Kill(); } catch { } continue; }
                if (!Task.WaitAll([outputTask, errorTask], 200)) continue;
                using var lines = new StringReader(outputTask.Result);
                var output = lines.ReadLine();
                if (string.IsNullOrWhiteSpace(output)) continue;
                var values = output.Split(',', StringSplitOptions.TrimEntries);
                if (values.Length < 2) continue;
                var culture = System.Globalization.CultureInfo.InvariantCulture;
                double? usage = double.TryParse(values[0], System.Globalization.NumberStyles.Float, culture, out var u) ? Math.Clamp(u, 0, 100) : null;
                double? temperature = double.TryParse(values[1], System.Globalization.NumberStyles.Float, culture, out var t) ? t : null;
                return (usage, temperature, "NVIDIA");
            }
        }
        catch { }
        return (null, null, "Não disponível");
    }

    private static ulong ToUInt64(FileTime value) => ((ulong)value.High << 32) | value.Low;

    [StructLayout(LayoutKind.Sequential)]
    private struct FileTime { public uint Low; public uint High; }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
    private sealed class TelemetryMemoryStatus
    {
        public uint Length = (uint)Marshal.SizeOf<TelemetryMemoryStatus>(); public uint MemoryLoad;
        public ulong TotalPhysical, AvailablePhysical, TotalPageFile, AvailablePageFile, TotalVirtual, AvailableVirtual, AvailableExtendedVirtual;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetSystemTimes(out FileTime idleTime, out FileTime kernelTime, out FileTime userTime);
    [DllImport("kernel32.dll", CharSet = CharSet.Auto, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalMemoryStatusEx([In, Out] TelemetryMemoryStatus buffer);
}

public sealed class StorageDriveService
{
    public IReadOnlyList<StorageDriveSnapshot> Read()
    {
        var drives = new List<StorageDriveSnapshot>();
        foreach (var drive in DriveInfo.GetDrives())
        {
            try
            {
                if (!drive.IsReady || drive.TotalSize <= 0) continue;
                if (drive.DriveType is not (DriveType.Fixed or DriveType.Removable or DriveType.Network)) continue;
                drives.Add(new(
                    drive.RootDirectory.FullName,
                    drive.VolumeLabel,
                    drive.DriveFormat,
                    FormatDriveType(drive.DriveType),
                    drive.TotalSize,
                    drive.AvailableFreeSpace));
            }
            catch { }
        }
        return drives
            .OrderBy(drive => drive.Type == "Local" ? 0 : drive.Type == "Removível" ? 1 : 2)
            .ThenBy(drive => drive.RootPath, StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    private static string FormatDriveType(DriveType type) => type switch
    {
        DriveType.Fixed => "Local",
        DriveType.Removable => "Removível",
        DriveType.Network => "Rede",
        _ => "Unidade"
    };
}

public sealed class CleanupService
{
    private readonly string _dataDirectory;
    public CleanupService(string? dataDirectory = null) => _dataDirectory = dataDirectory ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MeuFPS");

    public CleanupScanResult Scan(CleanupKind kind)
    {
        if (kind == CleanupKind.RecycleBin) return ScanRecycleBin();
        if (kind == CleanupKind.CrashDumps) return ScanCrashDumps();
        if (kind == CleanupKind.DeliveryOptimization) return ScanDeliveryOptimization();
        if (kind == CleanupKind.DefenderHistory) return ScanDefenderHistory();
        var bytes = 0L;
        var files = 0;
        var skipped = 0;
        foreach (var target in GetTargets(kind))
        {
            foreach (var path in EnumerateTargetFiles(target, () => skipped++))
            {
                try { var info = new FileInfo(path); bytes += Math.Max(0, info.Length); files++; }
                catch { skipped++; }
            }
        }
        return new(bytes, files, skipped, files == 0 ? "Nada elegível foi encontrado." : $"{files:N0} arquivo(s) elegível(is)." );
    }

    private static CleanupScanResult ScanCrashDumps()
    {
        var path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CrashDumps");
        if (!Directory.Exists(path))
            return new(0, 0, 0, "A pasta de dumps do usuário ainda não existe.", "Nenhum dump registrado");

        var cutoff = DateTime.UtcNow.AddDays(-7);
        long eligibleBytes = 0;
        long recentBytes = 0;
        var eligible = 0;
        var recent = 0;
        var skipped = 0;
        try
        {
            foreach (var file in Directory.EnumerateFiles(path, "*.dmp", new EnumerationOptions
            {
                RecurseSubdirectories = true,
                IgnoreInaccessible = true,
                AttributesToSkip = FileAttributes.ReparsePoint,
                MaxRecursionDepth = 16
            }))
            {
                try
                {
                    var info = new FileInfo(file);
                    if (info.LastWriteTimeUtc <= cutoff) { eligible++; eligibleBytes += Math.Max(0, info.Length); }
                    else { recent++; recentBytes += Math.Max(0, info.Length); }
                }
                catch { skipped++; }
            }
        }
        catch (UnauthorizedAccessException) { skipped++; }
        catch (IOException) { skipped++; }

        if (eligible > 0)
            return new(eligibleBytes, eligible, skipped, $"{eligible:N0} dump(s) com mais de sete dias podem ser removidos." + (recent > 0 ? $" {recent:N0} recente(s) serão preservado(s)." : ""));
        if (recent > 0)
            return new(0, 0, skipped, $"{recent:N0} dump(s) encontrado(s), mas preservado(s) por terem menos de sete dias.", $"{recent:N0} recente(s) • {FormatScanBytes(recentBytes)} preservados");
        return new(0, 0, skipped, skipped > 0 ? "A pasta existe, mas parte do conteúdo não pôde ser lida." : "A pasta existe e não contém arquivos .dmp.", skipped > 0 ? "Leitura parcial" : "Nenhum dump registrado");
    }

    private static CleanupScanResult ScanDeliveryOptimization()
    {
        var windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        var programData = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
        var paths = new[]
        {
            Path.Combine(windows, "ServiceProfiles", "NetworkService", "AppData", "Local", "Microsoft", "Windows", "DeliveryOptimization", "Cache"),
            Path.Combine(programData, "Microsoft", "Windows", "DeliveryOptimization", "Cache")
        };
        long bytes = 0;
        var files = 0;
        var denied = 0;
        foreach (var path in paths)
        {
            try
            {
                _ = File.GetAttributes(path);
                foreach (var file in Directory.EnumerateFiles(path, "*", new EnumerationOptions
                {
                    RecurseSubdirectories = true,
                    IgnoreInaccessible = false,
                    AttributesToSkip = FileAttributes.ReparsePoint,
                    MaxRecursionDepth = 32
                }))
                {
                    try { var info = new FileInfo(file); bytes += Math.Max(0, info.Length); files++; }
                    catch { denied++; }
                }
            }
            catch (UnauthorizedAccessException) { denied++; }
            catch (IOException) { }
        }
        if (denied > 0 && files == 0)
            return new(0, 0, denied, "O cache existe, mas o Windows protege sua leitura. A limpeza oficial solicitará administrador.", "Protegido pelo Windows");
        if (files > 0)
            return new(bytes, files, denied, $"{files:N0} arquivo(s) de cache localizado(s)." + (denied > 0 ? " A leitura foi parcial." : ""));
        return new(0, 0, 0, "O serviço não possui cache de entrega armazenado neste momento.", "Cache vazio");
    }

    private static CleanupScanResult ScanDefenderHistory()
    {
        var command = "$ErrorActionPreference='Stop'; [Console]::OutputEncoding=[Text.Encoding]::UTF8; @(Get-MpThreatDetection).Count";
        var result = RunPowerShellReadOnly(command, 15000);
        if (result.TimedOut)
            return new(0, 0, 1, "A consulta do Microsoft Defender excedeu o tempo limite. Use 'Abrir Defender' para consultar o histórico.", "Consulta indisponível");
        if (result.ExitCode != 0)
        {
            var accessDenied = result.Error.Contains("Acesso negado", StringComparison.OrdinalIgnoreCase) || result.Error.Contains("Access denied", StringComparison.OrdinalIgnoreCase);
            return accessDenied
                ? new(0, 0, 1, "O Microsoft Defender protege este histórico contra leitura por aplicativos comuns. Use 'Abrir Defender' para consultá-lo com segurança.", "Acesso protegido")
                : new(0, 0, 1, "Não foi possível consultar o provedor do Defender. Use 'Abrir Defender' para verificar o histórico.", "Consulta indisponível");
        }
        if (!int.TryParse(result.Output.Trim(), out var count))
            return new(0, 0, 1, "O Defender respondeu em um formato inesperado. Use 'Abrir Defender' para consultar o histórico.", "Consulta indisponível");
        return count == 0
            ? new(0, 0, 0, "Nenhuma detecção foi retornada pelo Microsoft Defender.", "Nenhuma detecção")
            : new(0, count, 0, $"{count:N0} registro(s) de detecção retornado(s). A revisão e qualquer ação continuam na Segurança do Windows.", $"{count:N0} registro(s)");
    }

    private static PowerShellReadResult RunPowerShellReadOnly(string command, int timeoutMilliseconds)
    {
        try
        {
            var powershell = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "WindowsPowerShell", "v1.0", "powershell.exe");
            var startInfo = new ProcessStartInfo(powershell)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = System.Text.Encoding.UTF8,
                StandardErrorEncoding = System.Text.Encoding.UTF8
            };
            startInfo.ArgumentList.Add("-NoProfile");
            startInfo.ArgumentList.Add("-NonInteractive");
            startInfo.ArgumentList.Add("-Command");
            startInfo.ArgumentList.Add(command);
            using var process = Process.Start(startInfo) ?? throw new InvalidOperationException("PowerShell não foi iniciado.");
            var outputTask = process.StandardOutput.ReadToEndAsync();
            var errorTask = process.StandardError.ReadToEndAsync();
            if (!process.WaitForExit(timeoutMilliseconds))
            {
                try { process.Kill(true); } catch { }
                return new(-1, "", "Tempo limite excedido.", true);
            }
            Task.WaitAll(outputTask, errorTask);
            return new(process.ExitCode, outputTask.Result, errorTask.Result, false);
        }
        catch (Exception ex) { return new(-1, "", ex.Message, false); }
    }

    private static string FormatScanBytes(long bytes) => bytes >= 1024L * 1024 * 1024
        ? $"{bytes / 1024d / 1024 / 1024:0.0} GB"
        : bytes >= 1024L * 1024
            ? $"{bytes / 1024d / 1024:0.0} MB"
            : $"{bytes / 1024d:0.0} KB";

    private sealed record PowerShellReadResult(int ExitCode, string Output, string Error, bool TimedOut);

    public CleanupExecutionResult Execute(CleanupKind kind)
    {
        if (kind == CleanupKind.RecycleBin) return EmptyRecycleBin();
        if (kind == CleanupKind.DeliveryOptimization) return ClearDeliveryOptimization();
        if (kind == CleanupKind.ChromeCache && IsProcessRunning("chrome")) return new(0, 0, 0, 1, "Feche o Google Chrome antes de limpar o cache.");
        if (kind == CleanupKind.EdgeCache && IsProcessRunning("msedge")) return new(0, 0, 0, 1, "Feche o Microsoft Edge antes de limpar o cache.");

        var bytes = 0L;
        var deleted = 0;
        var skipped = 0;
        var failures = 0;
        var targets = GetTargets(kind);
        foreach (var target in targets)
        {
            foreach (var path in EnumerateTargetFiles(target, () => skipped++))
            {
                try
                {
                    var info = new FileInfo(path);
                    var length = Math.Max(0, info.Length);
                    if (info.IsReadOnly) info.IsReadOnly = false;
                    info.Delete();
                    bytes += length;
                    deleted++;
                }
                catch (IOException) { skipped++; }
                catch (UnauthorizedAccessException) { skipped++; }
                catch { failures++; }
            }
        }
        foreach (var target in targets.Where(target => !target.IsFile)) RemoveEmptyDirectories(target.Path);
        var message = failures > 0
            ? $"Concluído com {failures} falha(s)."
            : deleted == 0 ? "Nenhum arquivo pôde ser removido." : "Limpeza concluída.";
        return new(bytes, deleted, skipped, failures, message);
    }

    public static bool RequiresElevation(CleanupKind kind) => kind is CleanupKind.WindowsTemp or CleanupKind.WerArchive or CleanupKind.DeliveryOptimization;
    public static bool RequiresElevationForScan(CleanupKind kind) => kind is CleanupKind.DeliveryOptimization or CleanupKind.DefenderHistory;

    private IReadOnlyList<CleanupTarget> GetTargets(CleanupKind kind)
    {
        var now = DateTime.UtcNow;
        return kind switch
        {
            CleanupKind.UserTemp => [new(Path.GetTempPath(), false, now.AddHours(-24))],
            CleanupKind.WindowsTemp => [new(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Temp"), false, now.AddDays(-7))],
            CleanupKind.CrashDumps => [new(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CrashDumps"), false, now.AddDays(-7))],
            CleanupKind.WerArchive => [new(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "Microsoft", "Windows", "WER", "ReportArchive"), false, now.AddDays(-14))],
            CleanupKind.ChromeCache => BrowserTargets(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Google", "Chrome", "User Data")),
            CleanupKind.EdgeCache => BrowserTargets(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Microsoft", "Edge", "User Data")),
            CleanupKind.MeuFpsLogs => [new(Path.Combine(_dataDirectory, "meufps.log"), true, DateTime.MaxValue), new(Path.Combine(_dataDirectory, "meufps.log.cleared"), true, DateTime.MaxValue)],
            _ => []
        };
    }

    private static IReadOnlyList<CleanupTarget> BrowserTargets(string userData)
    {
        if (!Directory.Exists(userData)) return [];
        var targets = new List<CleanupTarget>();
        AddDirectoryTarget(targets, Path.Combine(userData, "ShaderCache"));
        AddDirectoryTarget(targets, Path.Combine(userData, "GrShaderCache"));
        IEnumerable<string> profiles;
        try { profiles = Directory.EnumerateDirectories(userData, "*", SearchOption.TopDirectoryOnly).ToArray(); }
        catch { return targets; }
        foreach (var profile in profiles)
        {
            var name = Path.GetFileName(profile);
            if (!(name.Equals("Default", StringComparison.OrdinalIgnoreCase) || name.StartsWith("Profile ", StringComparison.OrdinalIgnoreCase) || name.Equals("Guest Profile", StringComparison.OrdinalIgnoreCase) || name.Equals("System Profile", StringComparison.OrdinalIgnoreCase))) continue;
            AddDirectoryTarget(targets, Path.Combine(profile, "Cache"));
            AddDirectoryTarget(targets, Path.Combine(profile, "Code Cache"));
            AddDirectoryTarget(targets, Path.Combine(profile, "GPUCache"));
        }
        return targets;
    }

    private static void AddDirectoryTarget(List<CleanupTarget> targets, string path)
    {
        try
        {
            if (!Directory.Exists(path)) return;
            var info = new DirectoryInfo(path);
            if ((info.Attributes & FileAttributes.ReparsePoint) == 0) targets.Add(new(path, false, DateTime.MaxValue));
        }
        catch { }
    }

    private static IEnumerable<string> EnumerateTargetFiles(CleanupTarget target, Action skipped)
    {
        if (target.IsFile)
        {
            if (!File.Exists(target.Path)) yield break;
            FileInfo file;
            try { file = new(target.Path); }
            catch { skipped(); yield break; }
            if ((file.Attributes & FileAttributes.ReparsePoint) == 0 && file.LastWriteTimeUtc <= target.OlderThanUtc) yield return file.FullName;
            yield break;
        }
        if (!Directory.Exists(target.Path)) yield break;
        string root;
        try
        {
            var info = new DirectoryInfo(target.Path);
            if ((info.Attributes & FileAttributes.ReparsePoint) != 0) yield break;
            root = Path.GetFullPath(target.Path).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        }
        catch { skipped(); yield break; }
        IEnumerable<string> paths;
        try
        {
            paths = Directory.EnumerateFiles(root, "*", new EnumerationOptions
            {
                RecurseSubdirectories = true,
                IgnoreInaccessible = true,
                AttributesToSkip = FileAttributes.ReparsePoint,
                MaxRecursionDepth = 64
            }).ToArray();
        }
        catch { skipped(); yield break; }
        foreach (var path in paths)
        {
            FileInfo info;
            try { info = new(path); }
            catch { skipped(); continue; }
            if (!info.FullName.StartsWith(root, StringComparison.OrdinalIgnoreCase) || info.LastWriteTimeUtc > target.OlderThanUtc) continue;
            yield return info.FullName;
        }
    }

    private static void RemoveEmptyDirectories(string rootPath)
    {
        if (!Directory.Exists(rootPath)) return;
        string root;
        try { root = Path.GetFullPath(rootPath).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar; }
        catch { return; }
        string[] directories;
        try
        {
            directories = Directory.EnumerateDirectories(root, "*", new EnumerationOptions
            {
                RecurseSubdirectories = true,
                IgnoreInaccessible = true,
                AttributesToSkip = FileAttributes.ReparsePoint,
                MaxRecursionDepth = 64
            }).OrderByDescending(path => path.Length).ToArray();
        }
        catch { return; }
        foreach (var directory in directories)
        {
            try
            {
                var info = new DirectoryInfo(directory);
                if (!info.FullName.StartsWith(root, StringComparison.OrdinalIgnoreCase) || (info.Attributes & FileAttributes.ReparsePoint) != 0) continue;
                if (!info.EnumerateFileSystemInfos().Any()) info.Delete();
            }
            catch { }
        }
    }

    private static bool IsProcessRunning(string name)
    {
        try
        {
            var processes = Process.GetProcessesByName(name);
            var running = processes.Length > 0;
            foreach (var process in processes) process.Dispose();
            return running;
        }
        catch { return true; }
    }

    private static CleanupScanResult ScanRecycleBin()
    {
        var info = new ShQueryRbInfo { Size = Marshal.SizeOf<ShQueryRbInfo>() };
        var result = SHQueryRecycleBin(null, ref info);
        return result == 0
            ? new(info.SizeBytes, info.ItemCount > int.MaxValue ? int.MaxValue : (int)info.ItemCount, 0, info.ItemCount == 0 ? "A Lixeira está vazia." : $"{info.ItemCount:N0} item(ns) na Lixeira.")
            : new(0, 0, 1, "Não foi possível consultar a Lixeira.");
    }

    private static CleanupExecutionResult EmptyRecycleBin()
    {
        var before = ScanRecycleBin();
        const uint noConfirmation = 0x00000001, noProgress = 0x00000002, noSound = 0x00000004;
        var result = SHEmptyRecycleBin(IntPtr.Zero, null, noConfirmation | noProgress | noSound);
        return result == 0
            ? new(before.Bytes, before.Files, 0, 0, "Lixeira esvaziada.")
            : new(0, 0, 0, 1, $"O Windows retornou o código 0x{result:X8}.");
    }

    private static CleanupExecutionResult ClearDeliveryOptimization()
    {
        try
        {
            var system = Environment.GetFolderPath(Environment.SpecialFolder.System);
            var powershell = Path.Combine(system, "WindowsPowerShell", "v1.0", "powershell.exe");
            using var process = Process.Start(new ProcessStartInfo(powershell, "-NoProfile -NonInteractive -Command \"Delete-DeliveryOptimizationCache -Force -ErrorAction Stop\"")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                WindowStyle = ProcessWindowStyle.Hidden
            }) ?? throw new InvalidOperationException("Não foi possível iniciar a limpeza oficial.");
            if (!process.WaitForExit(30000)) { try { process.Kill(); } catch { } return new(0, 0, 0, 1, "A limpeza excedeu o tempo limite."); }
            return process.ExitCode == 0 ? new(0, 0, 0, 0, "Cache da Otimização de Entrega limpo pelo Windows.") : new(0, 0, 0, 1, $"A ferramenta oficial retornou o código {process.ExitCode}.");
        }
        catch (Exception ex) { return new(0, 0, 0, 1, ex.Message); }
    }

    private sealed record CleanupTarget(string Path, bool IsFile, DateTime OlderThanUtc);

    [StructLayout(LayoutKind.Sequential, Pack = 8)]
    private struct ShQueryRbInfo { public int Size; public long SizeBytes; public long ItemCount; }
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] private static extern int SHQueryRecycleBin(string? rootPath, ref ShQueryRbInfo queryInfo);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] private static extern int SHEmptyRecycleBin(IntPtr window, string? rootPath, uint flags);
}

public sealed class ElevatedCleanupService
{
    public async Task<CleanupScanResult> ScanAsync(CleanupKind kind)
    {
        if (!CleanupService.RequiresElevationForScan(kind)) throw new InvalidOperationException("Esta categoria não requer análise elevada.");
        var outputDirectory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MeuFPS", "elevated-scan-results");
        Directory.CreateDirectory(outputDirectory);
        var outputPath = Path.Combine(outputDirectory, Guid.NewGuid().ToString("N") + ".json");
        try
        {
            var executable = Environment.ProcessPath ?? throw new InvalidOperationException("Executável do MeuFPS não localizado.");
            using var process = Process.Start(new ProcessStartInfo(executable, $"--cleanup-scan-elevated {kind} \"{outputPath}\"")
            {
                UseShellExecute = true,
                Verb = "runas",
                WindowStyle = ProcessWindowStyle.Hidden
            }) ?? throw new InvalidOperationException("Não foi possível iniciar a análise como administrador.");
            await process.WaitForExitAsync();
            if (!File.Exists(outputPath)) return new(0, 0, 1, "A análise administrativa não retornou um resultado.", "Falha na análise");
            return JsonSerializer.Deserialize<CleanupScanResult>(File.ReadAllText(outputPath)) ?? new(0, 0, 1, "Resultado administrativo inválido.", "Falha na análise");
        }
        catch (System.ComponentModel.Win32Exception ex) when (ex.NativeErrorCode == 1223)
        {
            throw new OperationCanceledException("A solicitação de administrador foi cancelada.", ex);
        }
        finally { try { if (File.Exists(outputPath)) File.Delete(outputPath); } catch { } }
    }

    public async Task<CleanupExecutionResult> ExecuteAsync(CleanupKind kind)
    {
        if (!CleanupService.RequiresElevation(kind)) throw new InvalidOperationException("Esta categoria não requer elevação.");
        var outputDirectory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MeuFPS", "elevated-results");
        Directory.CreateDirectory(outputDirectory);
        var outputPath = Path.Combine(outputDirectory, Guid.NewGuid().ToString("N") + ".json");
        try
        {
            var executable = Environment.ProcessPath ?? throw new InvalidOperationException("Executável do MeuFPS não localizado.");
            using var process = Process.Start(new ProcessStartInfo(executable, $"--cleanup-elevated {kind} \"{outputPath}\"")
            {
                UseShellExecute = true,
                Verb = "runas",
                WindowStyle = ProcessWindowStyle.Hidden
            }) ?? throw new InvalidOperationException("Não foi possível iniciar a limpeza como administrador.");
            await process.WaitForExitAsync();
            if (!File.Exists(outputPath)) return new(0, 0, 0, 1, "A operação administrativa não retornou um resultado.");
            return JsonSerializer.Deserialize<CleanupExecutionResult>(File.ReadAllText(outputPath)) ?? new(0, 0, 0, 1, "Resultado administrativo inválido.");
        }
        catch (System.ComponentModel.Win32Exception ex) when (ex.NativeErrorCode == 1223)
        {
            throw new OperationCanceledException("A solicitação de administrador foi cancelada.", ex);
        }
        finally { try { if (File.Exists(outputPath)) File.Delete(outputPath); } catch { } }
    }
}

public sealed class DiagnosticService
{
    public DiagnosticInfo Read()
    {
        var cpu = ReadRegistry(Registry.LocalMachine, @"HARDWARE\DESCRIPTION\System\CentralProcessor\0", "ProcessorNameString") ?? "Não identificado";
        var gpu = FindGpu();
        var memory = new MemoryStatusEx();
        var ram = GlobalMemoryStatusEx(memory) ? $"{memory.TotalPhysical / 1024d / 1024 / 1024:0.0} GB" : "Não identificada";
        using var key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion");
        var product = key?.GetValue("ProductName")?.ToString() ?? "Windows";
        var display = key?.GetValue("DisplayVersion")?.ToString();
        var build = key?.GetValue("CurrentBuildNumber")?.ToString();
        return new(cpu.Trim(), gpu, ram, $"{product} {display} (build {build})".Replace("  ", " "));
    }

    private static string FindGpu()
    {
        using var root = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Video");
        if (root is null) return "Não identificada";
        foreach (var id in root.GetSubKeyNames())
        foreach (var index in new[] { "0000", "0001" })
        {
            using var adapter = root.OpenSubKey($@"{id}\{index}");
            var name = adapter?.GetValue("DriverDesc")?.ToString();
            if (!string.IsNullOrWhiteSpace(name)) return name;
        }
        return "Não identificada";
    }

    private static string? ReadRegistry(RegistryKey root, string path, string name)
    { using var key = root.OpenSubKey(path); return key?.GetValue(name)?.ToString(); }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
    private sealed class MemoryStatusEx
    {
        public uint Length = (uint)Marshal.SizeOf<MemoryStatusEx>(); public uint MemoryLoad;
        public ulong TotalPhysical, AvailablePhysical, TotalPageFile, AvailablePageFile, TotalVirtual, AvailableVirtual, AvailableExtendedVirtual;
    }
    [DllImport("kernel32.dll", CharSet = CharSet.Auto, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)] private static extern bool GlobalMemoryStatusEx([In, Out] MemoryStatusEx buffer);
}

public sealed class AdvancedDiagnosticService
{
    private const string Script = """
        [Console]::OutputEncoding = [System.Text.UTF8Encoding]::new($false)
        $OutputEncoding = [System.Text.UTF8Encoding]::new($false)
        $ErrorActionPreference = 'Stop'
        $errors = [System.Collections.Generic.List[string]]::new()
        $hypervisorPresent = $null
        $vbs = $null
        $configured = @()
        $running = @()
        try {
          $computer = Get-CimInstance -ClassName Win32_ComputerSystem
          $hypervisorPresent = [bool]$computer.HypervisorPresent
        } catch { $errors.Add('Não foi possível consultar a presença do hipervisor.') }
        try {
          $deviceGuard = Get-CimInstance -Namespace 'root\Microsoft\Windows\DeviceGuard' -ClassName Win32_DeviceGuard
          $vbs = [int]$deviceGuard.VirtualizationBasedSecurityStatus
          $configured = @($deviceGuard.SecurityServicesConfigured)
          $running = @($deviceGuard.SecurityServicesRunning)
        } catch { $errors.Add('Não foi possível consultar VBS e os serviços de segurança.') }
        $boot = $null
        try {
          $identity = [Security.Principal.WindowsIdentity]::GetCurrent()
          $principal = [Security.Principal.WindowsPrincipal]::new($identity)
          $isAdmin = $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
          if (-not $isAdmin) {
            $boot = 'RequiresAdministrator'
          } else {
            $bcdText = (& "$env:windir\System32\bcdedit.exe" /enum 2>&1 | Out-String)
            if ($LASTEXITCODE -ne 0) { throw 'bcdedit failed' }
            $match = [regex]::Match($bcdText, '(?im)^\s*hypervisorlaunchtype\s+(\S+)')
            $boot = if ($match.Success) { $match.Groups[1].Value } else { 'NotExplicitlySet' }
          }
        } catch { $errors.Add('Não foi possível consultar a configuração de inicialização do hipervisor.') }
        $mitigations = @()
        try {
          $policy = Get-ProcessMitigation -System
          foreach ($group in $policy.PSObject.Properties) {
            if ($group.Name -in @('ProcessName','Source') -or $null -eq $group.Value) { continue }
            foreach ($property in $group.Value.PSObject.Properties) {
              if ($property.Name -like 'Override*') { continue }
              $value = [string]$property.Value
              if ([string]::IsNullOrWhiteSpace($value) -or $value -match '^Microsoft\.') { continue }
              $mitigations += [pscustomobject]@{ Group = $group.Name; Name = $property.Name; State = $value }
            }
          }
        } catch { $errors.Add('Não foi possível consultar as mitigações do sistema.') }
        [pscustomobject]@{
          HypervisorPresent = $hypervisorPresent
          VbsStatus = $vbs
          ServicesConfigured = $configured
          ServicesRunning = $running
          HypervisorBoot = $boot
          Mitigations = $mitigations
          Errors = @($errors)
        } | ConvertTo-Json -Depth 5 -Compress
        """;

    private static readonly Dictionary<string, string> GroupNames = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Dep"] = "Prevenção de execução de dados (DEP)", ["Aslr"] = "Randomização de memória (ASLR)",
        ["StrictHandle"] = "Validação estrita de identificadores", ["SystemCall"] = "Chamadas de sistema Win32k",
        ["ExtensionPoint"] = "Pontos de extensão", ["DynamicCode"] = "Código dinâmico",
        ["Cfg"] = "Proteção de fluxo de controle (CFG)", ["BinarySignature"] = "Assinatura de binários",
        ["FontDisable"] = "Fontes não confiáveis", ["ImageLoad"] = "Carregamento de imagens",
        ["Payload"] = "Proteções contra payloads", ["SEHOP"] = "Proteção de exceções (SEHOP)",
        ["Heap"] = "Integridade do heap", ["ChildProcess"] = "Criação de processos filhos",
        ["UserShadowStack"] = "Pilha protegida por hardware"
    };

    public async Task<AdvancedDiagnosticInfo> ReadAsync(CancellationToken cancellationToken = default)
    {
        var start = new ProcessStartInfo
        {
            FileName = "powershell.exe",
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };
        start.ArgumentList.Add("-NoLogo");
        start.ArgumentList.Add("-NoProfile");
        start.ArgumentList.Add("-NonInteractive");
        start.ArgumentList.Add("-EncodedCommand");
        start.ArgumentList.Add(Convert.ToBase64String(Encoding.Unicode.GetBytes(Script)));

        using var process = Process.Start(start) ?? throw new InvalidOperationException("Não foi possível iniciar o diagnóstico do Windows.");
        var outputTask = process.StandardOutput.ReadToEndAsync(cancellationToken);
        var errorTask = process.StandardError.ReadToEndAsync(cancellationToken);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(15));
        try { await process.WaitForExitAsync(timeout.Token); }
        catch (OperationCanceledException)
        {
            try { process.Kill(true); } catch { }
            throw new TimeoutException("O diagnóstico avançado excedeu 15 segundos.");
        }
        var output = (await outputTask).Trim();
        var error = (await errorTask).Trim();
        if (string.IsNullOrWhiteSpace(output)) throw new InvalidOperationException(string.IsNullOrWhiteSpace(error) ? "O Windows não retornou dados." : error);
        return ParsePowerShellJson(output);
    }

    public static AdvancedDiagnosticInfo ParsePowerShellJson(string json)
    {
        var firstBrace = json.IndexOf('{');
        var lastBrace = json.LastIndexOf('}');
        if (firstBrace < 0 || lastBrace < firstBrace) throw new InvalidDataException("Resposta inválida do diagnóstico avançado.");
        var raw = JsonSerializer.Deserialize<AdvancedRaw>(json[firstBrace..(lastBrace + 1)], new JsonSerializerOptions { PropertyNameCaseInsensitive = true })
            ?? throw new InvalidDataException("Resposta vazia do diagnóstico avançado.");
        var running = raw.ServicesRunning ?? [];
        var configured = raw.ServicesConfigured ?? [];
        var mitigations = (raw.Mitigations ?? []).Select(ToMitigation).ToArray();
        var warnings = raw.Errors?.Where(e => !string.IsNullOrWhiteSpace(e)).ToArray() ?? [];
        return new(
            FormatHypervisorBoot(raw.HypervisorBoot),
            raw.HypervisorPresent switch { true => "Presente e carregado", false => "Não detectado", null => "Não foi possível confirmar" },
            raw.VbsStatus switch { 2 => "Ativo e em execução", 1 => "Habilitado, mas não está em execução", 0 => "Não habilitado", _ => "Não foi possível confirmar" },
            ServiceState(1, configured, running),
            ServiceState(2, configured, running),
            mitigations,
            warnings);
    }

    public static string FormatHypervisorBoot(string? value) => value switch
    {
        "Auto" => "Automático",
        "Off" => "Desativado na inicialização",
        "NotExplicitlySet" => "Padrão do Windows (não definido explicitamente)",
        "RequiresAdministrator" => "Requer administrador para confirmar",
        _ => "Não foi possível confirmar"
    };

    private static string ServiceState(int code, int[] configured, int[] running) =>
        running.Contains(code) ? "Ativo e em execução" : configured.Contains(code) ? "Configurado, mas não está em execução" : "Não configurado";

    private static MitigationDiagnostic ToMitigation(MitigationRaw raw)
    {
        var state = raw.State?.Trim().ToUpperInvariant() switch
        {
            "ON" => ("Ativa", "Configurada explicitamente como ativa.", "#63B79A"),
            "OFF" => ("Desativada", "Configurada explicitamente como desativada.", "#E28C7A"),
            "NOTSET" => ("Padrão do Windows", "Sem substituição global; o comportamento efetivo pode ser herdado pelo aplicativo.", "#79AFC2"),
            var value => (value ?? "Indeterminada", "Estado retornado pelo Windows.", "#FFD479")
        };
        var group = GroupNames.GetValueOrDefault(raw.Group ?? "", raw.Group ?? "Mitigação");
        return new($"{group} · {SplitName(raw.Name)}", $"{raw.Group}.{raw.Name}", state.Item1, state.Item2, state.Item3);
    }

    private static string SplitName(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return "Política";
        return System.Text.RegularExpressions.Regex.Replace(value, "(?<!^)([A-Z])", " $1");
    }

    private sealed class AdvancedRaw
    {
        public bool? HypervisorPresent { get; set; }
        public int? VbsStatus { get; set; }
        public int[]? ServicesConfigured { get; set; }
        public int[]? ServicesRunning { get; set; }
        public string? HypervisorBoot { get; set; }
        public MitigationRaw[]? Mitigations { get; set; }
        public string[]? Errors { get; set; }
    }
    private sealed class MitigationRaw { public string? Group { get; set; } public string? Name { get; set; } public string? State { get; set; } }
}

public sealed class ElevatedHypervisorBootReader
{
    public string Read()
    {
        var outputPath = Path.Combine(Path.GetTempPath(), $"MeuFPS-bcd-{Guid.NewGuid():N}.txt");
        try
        {
            var escapedPath = outputPath.Replace("'", "''", StringComparison.Ordinal);
            var script = $"$ErrorActionPreference='Stop'; $text = (& \"$env:windir\\System32\\bcdedit.exe\" /enum '{{current}}' 2>&1 | Out-String); [IO.File]::WriteAllText('{escapedPath}', $text, [Text.UTF8Encoding]::new($false)); if ($LASTEXITCODE -ne 0) {{ exit $LASTEXITCODE }}";
            var encoded = Convert.ToBase64String(Encoding.Unicode.GetBytes(script));
            var powershell = Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe");
            try
            {
                using var process = Process.Start(new ProcessStartInfo(powershell, $"-NoProfile -NonInteractive -ExecutionPolicy Bypass -EncodedCommand {encoded}")
                {
                    UseShellExecute = true,
                    Verb = "runas",
                    WindowStyle = ProcessWindowStyle.Hidden
                }) ?? throw new InvalidOperationException("Não foi possível iniciar a consulta elevada.");
                process.WaitForExit();
                if (process.ExitCode != 0) throw new InvalidOperationException($"A consulta do BCD retornou o código {process.ExitCode}.");
            }
            catch (System.ComponentModel.Win32Exception ex) when (ex.NativeErrorCode == 1223)
            {
                throw new OperationCanceledException("A solicitação de administrador foi cancelada.", ex);
            }
            if (!File.Exists(outputPath)) throw new InvalidOperationException("A consulta não retornou dados do BCD.");
            var text = File.ReadAllText(outputPath, Encoding.UTF8);
            var match = System.Text.RegularExpressions.Regex.Match(text, @"(?im)^\s*hypervisorlaunchtype\s+(\S+)");
            return AdvancedDiagnosticService.FormatHypervisorBoot(match.Success ? match.Groups[1].Value : "NotExplicitlySet");
        }
        finally
        {
            try { if (File.Exists(outputPath)) File.Delete(outputPath); } catch { }
        }
    }
}

public interface ISettingsStore
{
    SettingValue Read(TweakItem tweak);
    void Write(TweakItem tweak, object value, RegistryValueKind kind);
    void Delete(TweakItem tweak);
}

public sealed class RegistrySettingsStore : ISettingsStore
{
    public SettingValue Read(TweakItem t)
    {
        using var root = RegistryKey.OpenBaseKey(t.Hive, RegistryView.Default);
        using var key = root.OpenSubKey(t.Path, false);
        if (key is null || !key.GetValueNames().Contains(t.ValueName, StringComparer.OrdinalIgnoreCase)) return new(false, null, RegistryValueKind.None);
        return new(true, key.GetValue(t.ValueName, null, RegistryValueOptions.DoNotExpandEnvironmentNames), key.GetValueKind(t.ValueName));
    }
    public void Write(TweakItem t, object value, RegistryValueKind kind)
    { using var root = RegistryKey.OpenBaseKey(t.Hive, RegistryView.Default); using var key = root.CreateSubKey(t.Path, true); key.SetValue(t.ValueName, value, kind); }
    public void Delete(TweakItem t)
    { using var root = RegistryKey.OpenBaseKey(t.Hive, RegistryView.Default); using var key = root.OpenSubKey(t.Path, true); key?.DeleteValue(t.ValueName, false); }
}

public sealed class ReadOnlyRegistrySettingsStore : ISettingsStore
{
    private readonly RegistrySettingsStore _registry = new();
    public SettingValue Read(TweakItem tweak) => _registry.Read(tweak);
    public void Write(TweakItem tweak, object value, RegistryValueKind kind) =>
        throw new NotSupportedException("O diagnóstico do Windows é somente leitura.");
    public void Delete(TweakItem tweak) =>
        throw new NotSupportedException("O diagnóstico do Windows é somente leitura.");
}

public sealed class ElevatedRegistrySettingsService
{
    public void WriteDword(TweakItem tweak, object value)
    {
        EnsureSupported(tweak);
        var number = Convert.ToInt32(value, System.Globalization.CultureInfo.InvariantCulture);
        RunReg($"add \"HKLM\\{tweak.Path}\" /v \"{tweak.ValueName}\" /t REG_DWORD /d {number} /f");
    }

    public void Restore(TweakItem tweak, BackupEntry entry)
    {
        EnsureSupported(tweak);
        if (!entry.Existed)
        {
            RunReg($"delete \"HKLM\\{tweak.Path}\" /v \"{tweak.ValueName}\" /f", allowMissing: true);
            return;
        }
        if (entry.Kind != RegistryValueKind.DWord)
            throw new NotSupportedException("O valor original não é DWORD; a restauração automática foi bloqueada para preservar o tipo original.");
        WriteDword(tweak, BackupService.ConvertJson(entry.OriginalValue));
    }

    private static void EnsureSupported(TweakItem tweak)
    {
        if (tweak.Hive != RegistryHive.LocalMachine) throw new InvalidOperationException("A alteração avançada esperava uma configuração HKLM.");
        if (tweak.Path.Contains('"') || tweak.ValueName.Contains('"')) throw new InvalidOperationException("Identificador de registro inválido.");
    }

    private static void RunReg(string arguments, bool allowMissing = false)
    {
        try
        {
            using var process = Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "reg.exe"), arguments)
            {
                UseShellExecute = true,
                Verb = "runas",
                WindowStyle = ProcessWindowStyle.Hidden
            }) ?? throw new InvalidOperationException("Não foi possível iniciar a operação elevada.");
            process.WaitForExit();
            if (process.ExitCode != 0 && !(allowMissing && process.ExitCode == 1))
                throw new InvalidOperationException($"A operação elevada retornou o código {process.ExitCode}.");
        }
        catch (System.ComponentModel.Win32Exception ex) when (ex.NativeErrorCode == 1223)
        {
            throw new OperationCanceledException("A solicitação de administrador foi cancelada.", ex);
        }
    }
}

public sealed class SimulationSettingsStore : ISettingsStore
{
    private readonly string _path; private Dictionary<string, SettingValue> _values;
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };
    public SimulationSettingsStore(string path) { _path = path; _values = Load(path); }
    public SettingValue Read(TweakItem t) => _values.TryGetValue(t.Id, out var value) ? value : new(false, null, RegistryValueKind.None);
    public void Write(TweakItem t, object value, RegistryValueKind kind) { _values[t.Id] = new(true, value, kind); Save(); }
    public void Delete(TweakItem t) { _values.Remove(t.Id); Save(); }
    private void Save() { Directory.CreateDirectory(Path.GetDirectoryName(_path)!); File.WriteAllText(_path, JsonSerializer.Serialize(_values, JsonOptions)); }
    private static Dictionary<string, SettingValue> Load(string path)
    { try { return File.Exists(path) ? JsonSerializer.Deserialize<Dictionary<string, SettingValue>>(File.ReadAllText(path)) ?? [] : []; } catch { return []; } }
}

public sealed class BackupService
{
    private readonly string _path; private readonly JsonSerializerOptions _json = new() { WriteIndented = true };
    public BackupService(string path) => _path = path;
    public BackupFile Load() { try { return File.Exists(_path) ? JsonSerializer.Deserialize<BackupFile>(File.ReadAllText(_path)) ?? new() : new(); } catch { return new(); } }
    public void CaptureOnce(TweakItem tweak, SettingValue value)
    {
        var backup = Load(); if (backup.Entries.ContainsKey(tweak.Id)) return;
        backup.Entries[tweak.Id] = new(tweak.Id, value.Exists, value.Value, value.Kind, DateTimeOffset.Now);
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!); File.WriteAllText(_path, JsonSerializer.Serialize(backup, _json));
    }
    public bool Restore(TweakItem tweak, ISettingsStore store)
    {
        var backup = Load(); if (!backup.Entries.TryGetValue(tweak.Id, out var entry)) return false;
        if (entry.Existed) store.Write(tweak, ConvertJson(entry.OriginalValue), entry.Kind); else store.Delete(tweak);
        return true;
    }
    public static object ConvertJson(object? value) => value is JsonElement e ? e.ValueKind switch
    { JsonValueKind.Number when e.TryGetInt32(out var i) => i, JsonValueKind.Number => e.GetInt64(), JsonValueKind.String => e.GetString() ?? "", JsonValueKind.True => 1, _ => 0 } : value ?? 0;
}

public sealed class LogService
{
    private readonly string _path;
    private readonly string _clearMarkerPath;
    public LogService(string path) { _path = path; _clearMarkerPath = path + ".cleared"; }
    public void Write(string message) { Directory.CreateDirectory(Path.GetDirectoryName(_path)!); File.AppendAllText(_path, $"{DateTimeOffset.Now:O} | {message}{Environment.NewLine}"); }
    public void WriteOnce(string message)
    {
        if (ReadVisibleLines().Any(line => line.EndsWith("| " + message, StringComparison.Ordinal))) return;
        Write(message);
    }
    public void RemoveCorruptedAdvancedDiagnosticEntries()
    {
        try
        {
            if (!File.Exists(_path)) return;
            var lines = File.ReadAllLines(_path);
            var retained = lines.Where(line => !(line.Contains("Diagnóstico avançado", StringComparison.OrdinalIgnoreCase) && line.Contains('\uFFFD'))).ToArray();
            if (retained.Length != lines.Length) File.WriteAllLines(_path, retained);
        }
        catch { }
    }
    public string ReadTail() { var lines = ReadVisibleLines().TakeLast(100).ToArray(); return lines.Length == 0 ? "Nenhum evento registrado." : string.Join(Environment.NewLine, lines); }
    public string[] ReadTailLines() => ReadVisibleLines().TakeLast(100).Reverse().ToArray();
    public void Clear()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        var clearedAt = DateTimeOffset.UtcNow;
        File.WriteAllText(_clearMarkerPath, clearedAt.ToString("O", System.Globalization.CultureInfo.InvariantCulture));
        File.WriteAllText(_path, string.Empty);
    }
    private IEnumerable<string> ReadVisibleLines()
    {
        try
        {
            if (!File.Exists(_path)) return [];
            var clearedAt = ReadClearMarker();
            return File.ReadLines(_path).Where(line => IsVisible(line, clearedAt)).ToArray();
        }
        catch { return []; }
    }
    private DateTimeOffset? ReadClearMarker()
    {
        try { return DateTimeOffset.TryParse(File.ReadAllText(_clearMarkerPath), out var value) ? value : null; }
        catch { return null; }
    }
    private static bool IsVisible(string line, DateTimeOffset? clearedAt)
    {
        if (clearedAt is null) return true;
        var separator = line.IndexOf('|');
        return separator > 0 && DateTimeOffset.TryParse(line[..separator].Trim(), out var timestamp) && timestamp >= clearedAt.Value;
    }
}
