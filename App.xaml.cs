using System.IO;
using System.Text.Json;
using System.Windows;

namespace MeuFPS;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        if (e.Args.Length == 3 && e.Args[0].Equals("--cleanup-elevated", StringComparison.OrdinalIgnoreCase))
        {
            RunElevatedCleanup(e.Args[1], e.Args[2]);
            Shutdown();
            return;
        }
        if (e.Args.Length == 3 && e.Args[0].Equals("--cleanup-scan-elevated", StringComparison.OrdinalIgnoreCase))
        {
            RunElevatedCleanupScan(e.Args[1], e.Args[2]);
            Shutdown();
            return;
        }
        MainWindow = new MainWindow();
        MainWindow.Show();
    }

    private static void RunElevatedCleanup(string kindText, string outputPath)
    {
        CleanupExecutionResult result;
        try
        {
            if (!Enum.TryParse<CleanupKind>(kindText, true, out var kind) || !CleanupService.RequiresElevation(kind))
                throw new InvalidOperationException("Categoria administrativa inválida.");
            var allowedDirectory = Path.GetFullPath(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MeuFPS", "elevated-results")).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            var normalizedOutput = Path.GetFullPath(outputPath);
            if (!normalizedOutput.StartsWith(allowedDirectory, StringComparison.OrdinalIgnoreCase))
                throw new UnauthorizedAccessException("Destino do resultado administrativo não permitido.");
            Directory.CreateDirectory(allowedDirectory);
            result = new CleanupService().Execute(kind);
            File.WriteAllText(normalizedOutput, JsonSerializer.Serialize(result));
        }
        catch (Exception ex)
        {
            try
            {
                var allowedDirectory = Path.GetFullPath(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MeuFPS", "elevated-results")).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
                var normalizedOutput = Path.GetFullPath(outputPath);
                if (normalizedOutput.StartsWith(allowedDirectory, StringComparison.OrdinalIgnoreCase))
                {
                    Directory.CreateDirectory(allowedDirectory);
                    File.WriteAllText(normalizedOutput, JsonSerializer.Serialize(new CleanupExecutionResult(0, 0, 0, 1, ex.Message)));
                }
            }
            catch { }
        }
    }

    private static void RunElevatedCleanupScan(string kindText, string outputPath)
    {
        try
        {
            if (!Enum.TryParse<CleanupKind>(kindText, true, out var kind) || !CleanupService.RequiresElevationForScan(kind))
                throw new InvalidOperationException("Categoria de análise administrativa inválida.");
            var allowedDirectory = Path.GetFullPath(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MeuFPS", "elevated-scan-results")).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            var normalizedOutput = Path.GetFullPath(outputPath);
            if (!normalizedOutput.StartsWith(allowedDirectory, StringComparison.OrdinalIgnoreCase))
                throw new UnauthorizedAccessException("Destino do diagnóstico administrativo não permitido.");
            Directory.CreateDirectory(allowedDirectory);
            var result = new CleanupService().Scan(kind);
            File.WriteAllText(normalizedOutput, JsonSerializer.Serialize(result));
        }
        catch (Exception ex)
        {
            try
            {
                var allowedDirectory = Path.GetFullPath(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MeuFPS", "elevated-scan-results")).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
                var normalizedOutput = Path.GetFullPath(outputPath);
                if (normalizedOutput.StartsWith(allowedDirectory, StringComparison.OrdinalIgnoreCase))
                {
                    Directory.CreateDirectory(allowedDirectory);
                    File.WriteAllText(normalizedOutput, JsonSerializer.Serialize(new CleanupScanResult(0, 0, 1, ex.Message, "Falha na análise")));
                }
            }
            catch { }
        }
    }
}
