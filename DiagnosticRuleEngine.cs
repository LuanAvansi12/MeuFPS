using static MeuFPS.DiagnosticSeverity;

namespace MeuFPS;

internal static class DiagnosticRuleEngine
{
    private const long GiB = 1L << 30;

    // Screening thresholds only. Utilization never confirms a fault.
    internal static DiagnosticFinding[] Evaluate(DiagnosticSnapshot s)
    {
        var results = new List<DiagnosticFinding>();
        var light = s.Context == DiagnosticContext.Light;
        var game = s.Context == DiagnosticContext.Game;
        var cpu = s.Sensors.Where(x => x.Data.CpuValid).ToArray();
        var sustained = cpu.Length >= 10 && cpu[^1].Time - cpu[0].Time >= 20000 &&
            cpu.Zip(cpu.Skip(1)).All(pair => pair.Second.Time - pair.First.Time < 5000);
        var busy = sustained && cpu.All(x => x.Data.CpuPercent >= 30);
        var cpuLevel = !sustained ? Unknown : light && busy ? Attention :
            !game && cpu.Average(x => x.Data.CpuPercent) >= 30 ? Unknown : Normal;
        results.Add(new("Processador", cpuLevel,
            cpu.Length == 0 ? "Sem leitura válida." : $"Média de {cpu.Average(x => x.Data.CpuPercent):0}% em {cpu.Length} leituras.",
            cpuLevel == Attention ? "Uso acima de 30% por pelo menos 20 s em uso leve. Confira quais aplicativos estavam ativos."
                : "Uma média alta durante o jogo pode ser esperada. Para investigar tarefas concorrentes, repita em uso leve.",
            "Tempo de CPU do Windows", cpuLevel == Attention ? 2 : null));

        var gpu = s.Sensors.Where(x => x.Data.GpuPercent.HasValue && x.Data.GpuSampleAt > 0)
            .DistinctBy(x => x.Data.GpuSampleAt).ToArray();
        var gpuBusy = gpu.Length >= 3 && gpu.All(x => x.Data.GpuPercent >= 80);
        var gpuLevel = gpu.Length < 3 ? Unknown : gpuBusy && light ? Attention :
            !game && gpu.Average(x => x.Data.GpuPercent) >= 80 ? Unknown : Normal;
        results.Add(new("Placa de vídeo", gpuLevel,
            gpu.Length == 0 ? "Uso da GPU indisponível." : $"{gpu.Average(x => x.Data.GpuPercent):0}% em média · {gpu.Length} leituras distintas.",
            gpuLevel == Attention ? "Uso gráfico elevado em uso leve. Confira gravações e aplicativos gráficos."
                : "Uso alto em jogos pode ser esperado. A leitura cobre apenas o adaptador informado pelo sensor.",
            gpu.FirstOrDefault().Data?.GpuSource ?? "Sensor indisponível", gpuLevel == Attention ? 2 : null));

        var ram = s.Sensors.Where(x => x.Data.TotalMemoryBytes > 0).ToArray();
        var low = s.Sensors.Any(x => x.Pressure.Low == true);
        var tight = ram.Length >= 3 && ram.TakeLast(3).All(x =>
            x.Data.AvailableMemoryBytes < x.Data.TotalMemoryBytes * .1);
        var pressure = tight && ram.TakeLast(3).All(x => x.Pressure.Commit >= 90);
        var memoryLevel = low ? Problem : pressure ? Attention :
            ram.Length < 3 || tight || ram.All(x => x.Pressure.Low is null) ? Unknown : Normal;
        var m = ram.LastOrDefault().Data;
        var available = m is null ? "Capacidade indisponível." :
            $"{(m.TotalMemoryBytes - m.AvailableMemoryBytes) / (double)GiB:0.0} GB em uso · {m.AvailableMemoryBytes / (double)GiB:0.0} GB livres.";
        results.Add(new("Memória RAM", memoryLevel, available,
            low ? "O Windows sinalizou pouca memória durante a análise. Salve seu trabalho antes de revisar aplicativos."
                : pressure ? "Menos de 10% livres e pelo menos 90% do limite de memória comprometida em três leituras. Revise os aplicativos abertos."
                : "Memória ocupada também pode ser cache. Só o percentual de uso não comprova falta de RAM.",
            "Memória física, comprometimento e sinal de pouca memória do Windows", low || pressure ? 2 : null));

        var power = s.Power;
        var warnPower = game && (power.Battery == true || power.Plan == "Economia de energia");
        results.Add(new("Energia", warnPower ? Attention : power.Plan is null or "Plano personalizado" ? Unknown : Normal,
            (power.Plan ?? "Plano indisponível") + (power.Battery switch { true => " · bateria", false => " · tomada", _ => "" }),
            warnPower ? "Durante jogos, a bateria ou a economia de energia pode limitar o desempenho. Confira a alimentação."
                : "O plano equilibrado costuma ser adequado. Planos personalizados exigem avaliação individual.", "Plano ativo e alimentação do Windows"));

        if (s.Drives.Length == 0) results.Add(new("Armazenamento", Unknown, "Sem unidade local disponível.",
            "Confira a disponibilidade das unidades.", "Volumes locais"));
        foreach (var d in s.Drives)
        {
            var shortSpace = d.FreeBytes < GiB || d.FreeBytes < 20 * GiB && d.FreeBytes < d.TotalBytes * .1;
            results.Add(new($"Disco {d.RootPath}", d.TotalBytes <= 0 ? Unknown : shortSpace ? Attention : Normal,
                d.FreeText, shortSpace ? "Pouca margem para atualizações. Confira os arquivos antes de liberar espaço."
                    : "Confira também o espaço exigido pelo jogo antes de instalar atualizações.", "Espaço disponível no volume", shortSpace ? 3 : null));
        }

        var last = s.Processes.TakeLast(3).ToArray();
        var top = last.SelectMany(x => x).Where(p => p.Cpu.HasValue).GroupBy(p => p.Id)
            .Where(g => g.Count() == 3).OrderByDescending(g => g.Average(p => p.Cpu)).FirstOrDefault();
        var heavy = top != null && top.All(p => p.Cpu >= 10);
        var largest = last.LastOrDefault()?.Where(p => p.Bytes.HasValue).MaxBy(p => p.Bytes);
        var detail = top == null ? "Sem série de CPU comparável." :
            $"{top.First().Name} · {top.Average(p => p.Cpu):0.0}% de CPU em média.";
        if (largest is { } app) detail += $" Maior uso de RAM observado na última leitura: {app.Name} ({app.Bytes / 1048576d:0} MB).";
        results.Add(new("Aplicativos e processos", top is null || heavy && !light && !game ? Unknown : heavy && light ? Attention : Normal, detail,
            "Consumo não significa desperdício. Confira a função do aplicativo e salve seu trabalho antes de fechar algo.",
            "Três amostras da mesma instância por PID e início · memória residente", 2));
        results.AddRange(s.Settings);
        return results.OrderBy(r => r.Severity).ToArray();
    }
}
