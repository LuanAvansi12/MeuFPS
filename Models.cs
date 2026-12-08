using Microsoft.Win32;
using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace MeuFPS;

public sealed record DiagnosticInfo(string Cpu, string Gpu, string Ram, string Windows);
public sealed record LogEntryView(string Time, string Category, string Message, string Accent);
public sealed class ProcessSnapshot : INotifyPropertyChanged
{
    private bool _isSelected;

    public ProcessSnapshot(
        int pid,
        string name,
        double cpuPercent,
        long memoryBytes,
        int threadCount,
        string state,
        string? executablePath = null,
        bool hasMainWindow = false,
        int sessionId = -1,
        bool isCritical = false,
        ProcessSafetyAssessment? safety = null)
    {
        Pid = pid;
        Name = name;
        CpuPercent = cpuPercent;
        MemoryBytes = memoryBytes;
        ThreadCount = threadCount;
        State = state;
        ExecutablePath = executablePath;
        HasMainWindow = hasMainWindow;
        SessionId = sessionId;
        IsCritical = isCritical;
        Safety = safety ?? ProcessSafetyAssessment.ReadOnly("Ainda não classificado.");
    }

    public int Pid { get; }
    public string Name { get; }
    public double CpuPercent { get; set; }
    public long MemoryBytes { get; }
    public int ThreadCount { get; }
    public string State { get; }
    public string? ExecutablePath { get; }
    public bool HasMainWindow { get; }
    public int SessionId { get; }
    public bool IsCritical { get; }
    public ProcessSafetyAssessment Safety { get; }
    public bool CanTerminate => Safety.CanTerminate;
    public string SafetyLabel => Safety.Label;
    public string SafetyReason => Safety.Reason;
    public string SafetyAccent => Safety.Accent;
    public bool IsSelected { get => _isSelected; set { if (_isSelected == value) return; _isSelected = value; Changed(); } }
    public string CpuText => $"{CpuPercent:0.0}%";
    public string MemoryText => MemoryBytes >= 1024L * 1024 * 1024
        ? $"{MemoryBytes / 1024d / 1024 / 1024:0.00} GB"
        : $"{MemoryBytes / 1024d / 1024:0.0} MB";
    public string ThreadText => ThreadCount > 0 ? ThreadCount.ToString("N0") : "—";
    public string Accent => Name.Equals("cs2", StringComparison.OrdinalIgnoreCase) ? "#A8D8E5" : "#79AFC2";

    public event PropertyChangedEventHandler? PropertyChanged;
    private void Changed([CallerMemberName] string? name = null) => PropertyChanged?.Invoke(this, new(name));
}

public sealed record ProcessSafetyAssessment(bool CanTerminate, string Label, string Reason, string Accent)
{
    public static ProcessSafetyAssessment Protected(string reason) => new(false, "Protegido", reason, "#E28C7A");
    public static ProcessSafetyAssessment ReadOnly(string reason) => new(false, "Somente leitura", reason, "#91A8B5");
    public static ProcessSafetyAssessment Selectable(string reason) => new(true, "Pode fechar", reason, "#63B79A");
}

public sealed record ProcessTerminationResult(
    int Pid,
    string Name,
    bool Success,
    bool RequiresForce,
    bool Simulated,
    string Message,
    string? ExecutablePath,
    bool CanReopen);
public sealed record ProcessMonitorResult(IReadOnlyList<ProcessSnapshot> Processes, double TotalCpuPercent, long TotalMemoryBytes, int RestrictedCount);
public sealed record HardwareTelemetry(
    double CpuPercent,
    double MemoryPercent,
    double? GpuPercent,
    double? GpuTemperatureCelsius,
    double? CpuTemperatureCelsius,
    string GpuSource,
    long AvailableMemoryBytes = 0,
    long TotalMemoryBytes = 0);
public sealed record StorageDriveSnapshot(
    string RootPath,
    string VolumeLabel,
    string FileSystem,
    string Type,
    long TotalBytes,
    long FreeBytes)
{
    public long UsedBytes => Math.Max(0, TotalBytes - FreeBytes);
    public double UsedPercent => TotalBytes <= 0 ? 0 : Math.Clamp(UsedBytes * 100d / TotalBytes, 0, 100);
    public string DisplayName => string.IsNullOrWhiteSpace(VolumeLabel) ? $"Disco {RootPath.TrimEnd('\\')}" : VolumeLabel;
    public string Detail => $"{RootPath} • {Type} • {FileSystem}";
    public string UsedText => $"{FormatBytes(UsedBytes)} usados";
    public string FreeText => $"{FormatBytes(FreeBytes)} livres de {FormatBytes(TotalBytes)}";

    private static string FormatBytes(long bytes) => bytes >= 1024L * 1024 * 1024 * 1024
        ? $"{bytes / 1024d / 1024 / 1024 / 1024:0.00} TB"
        : bytes >= 1024L * 1024 * 1024
            ? $"{bytes / 1024d / 1024 / 1024:0.0} GB"
            : $"{bytes / 1024d / 1024:0.0} MB";
}
public enum CleanupKind
{
    UserTemp,
    WindowsTemp,
    CrashDumps,
    WerArchive,
    ChromeCache,
    EdgeCache,
    RecycleBin,
    MeuFpsLogs,
    DeliveryOptimization,
    WindowsStorageSettings,
    DefenderHistory
}

public sealed class CleanupItem : INotifyPropertyChanged
{
    private string _state = "Aguardando análise";
    private string _sizeText = "—";
    private bool _isBusy;
    private bool _hasScan;

    public required CleanupKind Kind { get; init; }
    public required string Section { get; init; }
    public required string Title { get; init; }
    public required string Description { get; init; }
    public required string IconGlyph { get; init; }
    public required string RiskLabel { get; init; }
    public string RiskAccent { get; init; } = "#79AFC2";
    public bool RequiresAdministrator { get; init; }
    public bool IsActionOnly { get; init; }
    public bool AllowActionWhenEmpty { get; init; }
    public string ActionLabel { get; init; } = "Limpar";
    public long ScannedBytes { get; set; }
    public int ScannedFiles { get; set; }
    public string State { get => _state; set { _state = value; Changed(); } }
    public string SizeText { get => _sizeText; set { _sizeText = value; Changed(); } }
    public bool IsBusy { get => _isBusy; set { _isBusy = value; Changed(); Changed(nameof(CanAnalyze)); Changed(nameof(CanRun)); } }
    public bool HasScan { get => _hasScan; set { _hasScan = value; Changed(); Changed(nameof(CanRun)); } }
    public bool CanAnalyze => !IsBusy && !IsActionOnly;
    public bool CanRun => !IsBusy && (IsActionOnly || (HasScan && (ScannedFiles > 0 || AllowActionWhenEmpty)));

    public event PropertyChangedEventHandler? PropertyChanged;
    private void Changed([CallerMemberName] string? name = null) => PropertyChanged?.Invoke(this, new(name));
}

public sealed record CleanupScanResult(long Bytes, int Files, int Skipped, string Detail, string? DisplayText = null);
public sealed record CleanupExecutionResult(long FreedBytes, int DeletedFiles, int Skipped, int Failures, string Message);
public sealed record MitigationDiagnostic(string Name, string TechnicalName, string State, string Detail, string Accent);
public sealed record AdvancedDiagnosticInfo(
    string HypervisorBoot,
    string HypervisorRuntime,
    string Vbs,
    string CredentialGuard,
    string MemoryIntegrity,
    IReadOnlyList<MitigationDiagnostic> Mitigations,
    IReadOnlyList<string> Warnings);

public sealed class TweakItem : INotifyPropertyChanged
{
    private bool _isEnabled;
    private string _currentState = "Carregando…";
    public required string Id { get; init; }
    public required string Name { get; init; }
    public required string Description { get; init; }
    public string ImpactLabel { get; init; } = "";
    public string IconGlyph { get; init; } = "\uE946";
    public required RegistryHive Hive { get; init; }
    public required string Path { get; init; }
    public required string ValueName { get; init; }
    public object EnabledValue { get; init; } = 1;
    public object DisabledValue { get; init; } = 0;
    public bool RequiresRestart { get; init; }
    public bool IsImplemented { get; init; } = true;
    public string Effect { get; init; } = "";
    public bool IsEnabled { get => _isEnabled; set { _isEnabled = value; Changed(); } }
    public string CurrentState { get => _currentState; set { _currentState = value; Changed(); } }
    public event PropertyChangedEventHandler? PropertyChanged;
    private void Changed([CallerMemberName] string? name = null) => PropertyChanged?.Invoke(this, new(name));
}

public sealed record SettingValue(bool Exists, object? Value, RegistryValueKind Kind);
public sealed record BackupEntry(string TweakId, bool Existed, object? OriginalValue, RegistryValueKind Kind, DateTimeOffset CapturedAt);
public sealed class BackupFile { public int Version { get; set; } = 1; public Dictionary<string, BackupEntry> Entries { get; set; } = []; }
