using System.Globalization;
using System.IO;
using System.Text.Json;

namespace MeuFPS;

internal sealed record FrameStats(int Count, double Average, double Minimum, double Maximum,
    double? Low1, double? Low01, double MeanMs, double? P95, double? P99, double? StuttersPerMinute, int? Stutters)
{
    internal static FrameStats? Calculate(float[] times)
    {
        if (times.Length == 0 || times.Any(t => !float.IsFinite(t) || t <= 0)) return null;
        Array.Sort(times);
        var n = times.Length;
        double Percentile(double p) => times[(int)Math.Ceiling(n * p) - 1];
        double? Low(int divisor) => n < divisor ? null :
            1000 / times.Skip(n - (int)Math.Ceiling(n / (double)divisor)).Average(x => (double)x);
        var mean = times.Average(x => (double)x);
        var threshold = Math.Max(50, 3 * Percentile(.5));
        int? stalls = n >= 100 ? times.Count(t => t > threshold) : null;
        return new(n, 1000 / mean, 1000 / times[^1], 1000 / times[0], Low(100), Low(1000),
            mean, n >= 20 ? Percentile(.95) : null, n >= 100 ? Percentile(.99) : null,
            stalls * 60000d / (mean * n), stalls);
    }
}

internal record FramePoint(int Second, double Fps, double Ms);
internal record HardwarePoint(double Second, double? Cpu, double? Gpu, double? Ram, double? CpuTemp,
    double? GpuTemp, AdapterSample[] Adapters);
internal record Match(Guid Id, string Game, string GameKey, DateTimeOffset Start, double Seconds,
    FrameStats Stats, FramePoint[] Frames, HardwarePoint[] Hardware, string Settings, string CaptureNote)
{
    public string Label => $"{Game} · {Start:dd/MM/yyyy HH:mm:ss} · {TimeSpan.FromSeconds(Seconds):g}";
    internal bool SameGame(Match other) => Id != other.Id && GameKey == other.GameKey;
    internal string Conditions(Match other) =>
        (Math.Abs(Seconds - other.Seconds) > .2 * Math.Max(Seconds, other.Seconds) ? "Durações diferentes. " : "") +
        (Math.Min(Seconds, other.Seconds) < 60 ? "Amostra curta. " : "") +
        (Settings != other.Settings ? "Ajustes diferentes. " : "") +
        (CaptureNote != "" || other.CaptureNote != "" ? "Verifique os avisos da captura. " : "") +
        "Compare o mesmo mapa, resolução e cena. Essas condições não são verificadas. Diferenças não comprovam efeito dos ajustes.";
}

internal record MetricChange(string Name, string Values, string Delta, string Trend)
{
    internal static MetricChange Between(string name, double? a, double? b, bool lower = false)
    {
        var values = $"{a?.ToString("N2") ?? "N/D"} → {b?.ToString("N2") ?? "N/D"}";
        if (a == null || b == null) return new(name, values, "N/D", "Insuficiente");
        var diff = b.Value - a.Value;
        var pct = a == 0 ? "N/D" : (diff / a.Value).ToString("+0.00%;-0.00%;0.00%");
        var trend = Math.Round(diff, 2) == 0 ? "Estável" : (diff > 0) != lower ? "Melhora" : "Piora";
        return new(name, values, $"{diff:+0.00;-0.00;0.00} ({pct})", trend);
    }
    internal static MetricChange[] Compare(Match a, Match b)
    {
        if (!a.SameGame(b)) return [];
        var x = a.Stats;
        var y = b.Stats;
        return [Between("FPS médio", x.Average, y.Average), Between("1% Low", x.Low1, y.Low1),
            Between("0,1% Low", x.Low01, y.Low01), Between("Tempo por quadro (ms)", x.MeanMs, y.MeanMs, true),
            Between("P95 (ms)", x.P95, y.P95, true), Between("P99 (ms)", x.P99, y.P99, true),
            Between("Picos por minuto", x.StuttersPerMinute, y.StuttersPerMinute, true)];
    }
}

internal sealed class MatchStore(string directory)
{
    private const long Limit = 32 * 1024 * 1024;
    private string FileFor(Guid id) => Path.Combine(directory, $"{id:N}.json");
    private IEnumerable<FileInfo> Files() => Directory.Exists(directory)
        ? new DirectoryInfo(directory).EnumerateFiles("*.json")
            .Where(f => Guid.TryParseExact(Path.GetFileNameWithoutExtension(f.Name), "N", out _))
            .OrderByDescending(f => f.LastWriteTimeUtc) : [];
    internal Match[] Load()
    {
        var result = new List<Match>();
        long size = 0;
        foreach (var file in Files().Take(50))
        {
            if ((size += file.Length) > Limit) break;
            try
            {
                using var input = file.OpenRead();
                if (JsonSerializer.Deserialize<Match>(input) is { Stats: not null, Frames: not null, Hardware: not null } m &&
                    file.Name == $"{m.Id:N}.json" && m.Seconds is >= 0 and <= 15000) result.Add(m);
            }
            catch (Exception ex) when (ex is JsonException or IOException) { }
        }
        return result.ToArray();
    }
    internal void Save(Match match)
    {
        Directory.CreateDirectory(directory);
        var path = FileFor(match.Id);
        var temp = path + ".tmp";
        try
        {
            using (var output = File.Create(temp))
            {
                JsonSerializer.Serialize(output, match);
                if (output.Length > Limit) throw new IOException("Sessão excedeu o limite local.");
            }
            File.Move(temp, path);
        }
        finally { File.Delete(temp); }
        long size = 0;
        int count = 0;
        foreach (var file in Files())
            if (++count > 50 || (size += file.Length) > Limit) file.Delete();
    }
    internal void Delete(Guid id) => File.Delete(FileFor(id));
}
