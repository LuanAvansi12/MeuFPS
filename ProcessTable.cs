using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace MeuFPS;

public enum ProcessCategory { Applications, Background, Windows }

public static class ProcessTable
{
    public static ProcessCategory CategoryOf(ProcessSnapshot process) =>
        process.Pid <= 4 || process.SessionId == 0 || ProcessSafetyService.IsWindowsExecutable(process.ExecutablePath)
            ? ProcessCategory.Windows : process.HasMainWindow ? ProcessCategory.Applications : ProcessCategory.Background;

    public static IReadOnlyList<ProcessSnapshot> Filter(IEnumerable<ProcessSnapshot> processes, string search, string filter, string sort)
    {
        var matches = processes.Where(process => filter switch
        {
            "selected" => process.IsSelected,
            "eligible" => process.CanTerminate,
            "attention" => process.Safety.Level == ProcessSafetyLevel.Attention,
            "protected" => process.Safety.Level == ProcessSafetyLevel.Protected,
            "unverified" => process.Safety.Level == ProcessSafetyLevel.Unverified,
            _ => true
        });
        if (search.Length > 0)
            matches = matches.Where(process => process.DisplayName.Contains(search, StringComparison.OrdinalIgnoreCase) ||
                process.Name.Contains(search, StringComparison.OrdinalIgnoreCase) ||
                process.Pid.ToString(System.Globalization.CultureInfo.InvariantCulture).Contains(search, StringComparison.Ordinal));

        return (sort switch
        {
            "memory" => matches.OrderByDescending(process => process.MemoryAvailable).ThenByDescending(process => process.MemoryBytes),
            "name" => matches.OrderBy(process => process.DisplayName, StringComparer.CurrentCultureIgnoreCase),
            "pid" => matches.OrderBy(process => process.Pid),
            _ => matches.OrderByDescending(process => process.CpuAvailable).ThenByDescending(process => process.CpuPercent)
        }).ThenBy(process => process.Pid).ToArray();
    }

    internal static ProcessSection[] CreateSections() =>
    [
        new(ProcessCategory.Applications, "Aplicativos", "Programas com uma janela própria.", isExpanded: true),
        new(ProcessCategory.Background, "Processos em segundo plano", "Tarefas que costumam rodar sem uma janela aberta.", isExpanded: false),
        new(ProcessCategory.Windows, "Processos do Windows", "Serviços e componentes do sistema.", isExpanded: false)
    ];

    internal static (List<object> Rows, List<ProcessSnapshot> Visible) ProjectRows(
        IReadOnlyList<ProcessSnapshot> matches, IReadOnlyList<ProcessSection> sections)
    {
        var groups = matches.ToLookup(CategoryOf);
        var rows = new List<object>();
        var visible = new List<ProcessSnapshot>();
        foreach (var section in sections)
        {
            var items = groups[section.Category];
            section.SetCount(items.Count());
            rows.Add(section);
            if (!section.IsExpanded) continue;
            rows.AddRange(items);
            visible.AddRange(items);
        }
        return (rows, visible);
    }
}

public sealed class ProcessSelection
{
    private readonly HashSet<ProcessIdentity> _identities = [];

    public bool Contains(ProcessSnapshot process) =>
        process.CanTerminate && _identities.Contains(process.Identity);

    public void Set(ProcessSnapshot process, bool selected)
    {
        if (selected && process.CanTerminate && process.StartedAtUtc.HasValue)
            _identities.Add(process.Identity);
        else
            _identities.Remove(process.Identity);
    }

    public void ToggleVisible(IEnumerable<ProcessSnapshot> visible)
    {
        var eligible = visible.Where(process => process.CanTerminate).ToArray();
        var select = eligible.Any(process => !Contains(process));
        foreach (var process in eligible) Set(process, select);
    }

    public void Reconcile(IEnumerable<ProcessSnapshot> snapshots)
    {
        _identities.IntersectWith(snapshots.Where(process => process.CanTerminate).Select(process => process.Identity));
        foreach (var process in snapshots) process.IsSelected = Contains(process);
    }
}

public sealed record ProcessPreparationProfile(string[] ExecutablePaths, string[] LegacyNames)
{
    public static ProcessPreparationProfile Empty { get; } = new([], []);
}

public sealed record ProcessProfileReview(IReadOnlyList<ProcessSnapshot> Candidates, IReadOnlyList<string> AmbiguousNames);

public static class ProcessProfileMatching
{
    public static ProcessProfileReview Review(ProcessPreparationProfile profile, IReadOnlyList<ProcessSnapshot> processes)
    {
        var paths = profile.ExecutablePaths.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var ambiguous = new List<string>();
        var names = processes.ToLookup(process => process.Name, StringComparer.OrdinalIgnoreCase);
        foreach (var name in profile.LegacyNames)
        {
            var known = names[name].ToArray();
            var matchingPaths = known.Select(process => process.ExecutablePath).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            if (matchingPaths.Length == 1 && matchingPaths[0] is { } path && Path.IsPathFullyQualified(path))
                paths.Add(path);
            else if (known.Length > 0)
                ambiguous.Add(name);
        }
        return new(processes.Where(process => process.CanTerminate && process.StartedAtUtc.HasValue &&
            process.ExecutablePath is { } path && paths.Contains(path)).ToArray(), ambiguous);
    }
}

public sealed class ProcessSection(ProcessCategory category, string label, string description, bool isExpanded) : INotifyPropertyChanged
{
    public ProcessCategory Category { get; } = category;
    public string Label { get; } = label;
    public string Description { get; } = description;
    public bool IsExpanded { get; private set; } = isExpanded;
    public int Count { get; private set; }
    public string Chevron => IsExpanded ? "ChevronUp" : "ChevronDown";
    public string ExpansionText => IsExpanded ? "Expandido. Pressione para recolher." : "Recolhido. Pressione para expandir.";
    public event PropertyChangedEventHandler? PropertyChanged;

    public void SetCount(int count)
    {
        if (Count != count) { Count = count; PropertyChanged?.Invoke(this, new(nameof(Count))); }
    }

    public void Toggle()
    {
        IsExpanded = !IsExpanded;
        PropertyChanged?.Invoke(this, new(nameof(IsExpanded)));
        PropertyChanged?.Invoke(this, new(nameof(Chevron)));
        PropertyChanged?.Invoke(this, new(nameof(ExpansionText)));
    }
}

internal sealed record ProcessMetadata(string? DisplayName, ImageSource? Icon);

internal sealed class ProcessMetadataCache
{
    private const int Capacity = 192;
    private const int LoadsPerRefresh = 12;
    private static readonly ProcessMetadata Unavailable = new(null, null);
    private readonly Dictionary<string, ProcessMetadata> _cache = new(StringComparer.OrdinalIgnoreCase);
    private readonly Queue<string> _insertionOrder = new();

    // Only called on the sampling worker while the processes tab is open.
    public void Enrich(IEnumerable<ProcessSnapshot> processes, IReadOnlyDictionary<string, ProcessMetadata> liveMetadata)
    {
        var remaining = LoadsPerRefresh;
        foreach (var process in processes)
        {
            if (process.ExecutablePath is not { Length: > 0 } path) continue;
            if (liveMetadata.TryGetValue(path, out var previous) || _cache.TryGetValue(path, out previous))
            {
                process.Metadata = previous;
                continue;
            }
            if (remaining == 0) continue;
            remaining--;
            if (_cache.Count >= Capacity) _cache.Remove(_insertionOrder.Dequeue());
            var metadata = Read(path);
            _cache.Add(path, metadata);
            _insertionOrder.Enqueue(path);
            process.Metadata = metadata;
        }
    }

    internal static ProcessMetadata Read(string path)
    {
        try
        {
            if (!Path.IsPathFullyQualified(path) || path.StartsWith(@"\\", StringComparison.Ordinal) ||
                new DriveInfo(Path.GetPathRoot(path)!).DriveType != DriveType.Fixed || !File.Exists(path))
                return Unavailable;
        }
        catch (Exception error) when (error is IOException or ArgumentException or UnauthorizedAccessException)
        {
            return Unavailable;
        }

        string? name = null;
        try { name = FileVersionInfo.GetVersionInfo(path).FileDescription?.Trim(); }
        catch (Exception error) when (error is IOException or ArgumentException or UnauthorizedAccessException or System.ComponentModel.Win32Exception) { }
        return new(string.IsNullOrWhiteSpace(name) ? null : name, ReadIcon(path));
    }

    private static ImageSource? ReadIcon(string path)
    {
        var icon = IntPtr.Zero;
        try
        {
            if (SHDefExtractIcon(path, 0, 0, out icon, IntPtr.Zero, 24) != 0 || icon == IntPtr.Zero) return null;
            var image = Imaging.CreateBitmapSourceFromHIcon(icon, Int32Rect.Empty, BitmapSizeOptions.FromWidthAndHeight(24, 24));
            image.Freeze();
            return image;
        }
        catch (Exception error) when (error is ArgumentException or InvalidOperationException or ExternalException or NotSupportedException)
        {
            return null;
        }
        finally { if (icon != IntPtr.Zero) DestroyIcon(icon); }
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHDefExtractIcon(string path, int index, uint flags, out IntPtr largeIcon, IntPtr smallIcon, uint size);
    [DllImport("user32.dll")] private static extern bool DestroyIcon(IntPtr icon);
}
