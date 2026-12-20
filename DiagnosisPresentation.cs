namespace MeuFPS;

internal sealed class DiagnosisRun
{
    internal bool Busy { get; private set; }
    internal bool Running { get; private set; }
    internal bool Request()
    {
        if (Busy) return false;
        return Busy = true;
    }
    internal bool Confirm(bool accepted)
    {
        if (!Busy || Running) return false;
        Busy = Running = accepted;
        return Running;
    }
    internal void End() => Busy = Running = false;

    internal static int Columns(double width) => width >= 1120 ? 4 : width >= 560 ? 2 : 1;
    internal static int Percent(TimeSpan observed) =>
        Math.Clamp((int)(observed.TotalMilliseconds * 100 / ComputerAnalysisService.Duration.TotalMilliseconds), 0, 100);

    internal static string Group(DiagnosticFinding f) => f.Category != "Desempenho e sistema" ? f.Category :
        f.Title switch
        {
            "Processador" => "Processador", "Placa de vídeo" => "Placas de vídeo", "Memória RAM" => "Memória",
            "Aplicativos e processos" => "Processos", "Energia" => "Energia",
            _ when f.Title.StartsWith("Disco ") => "Armazenamento", _ => f.Title
        };
    internal static string Icon(string name) => name switch
    {
        "Processador" => "Processor", "Memória" => "Memory", "Placas de vídeo" => "GraphicsCard",
        "Dispositivos" => "Shield", "Windows e gráficos" => "Monitor", "Drivers" => "Download",
        "Energia" => "Bolt", "Armazenamento" => "HardDrive", "Processos" => "Activity",
        "Inicialização" => "History", "Ajustes do MeuFPS" => "Settings", _ => "Search"
    };
    internal static DiagnosticFinding[][] Groups(IEnumerable<DiagnosticFinding> findings) =>
        findings.OrderBy(f => f.Severity).GroupBy(Group).Select(g => g.ToArray()).ToArray();
}
