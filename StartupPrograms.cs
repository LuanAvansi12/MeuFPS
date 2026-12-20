using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Windows.Media;
using Microsoft.Win32;

namespace MeuFPS;

internal record StartupBackup(string Key, string Command, string Hash);
internal record StartupRow(string Key, string Name, string Vendor, string Source, string Category,
    string Advice, bool? Registered, ImageSource? Icon, StartupBackup? Action = null)
{
    public bool Editable => Action != null;
    public bool Enabled => Registered == true;
    public string State => Registered switch { true => "Registrado", false => "Desativado pelo MeuFPS", _ => "N/D" };
    public string Detail => $"{Vendor} · {Source} · {State} · Impacto: N/D";
    public System.Windows.Visibility ToggleVisibility => Editable ? System.Windows.Visibility.Visible : System.Windows.Visibility.Collapsed;
}

internal interface IUserRun
{
    string? Read(string key);
    void Change(StartupBackup entry, bool enable);
}

internal sealed class WindowsRun : IUserRun
{
    internal const string Run = @"Software\Microsoft\Windows\CurrentVersion\Run";
    public string? Read(string key)
    {
        using var run = Registry.CurrentUser.OpenSubKey(Run) ?? throw new IOException("Run indisponível.");
        return run.GetValue(key, null, RegistryValueOptions.DoNotExpandEnvironmentNames)?.ToString();
    }
    public void Change(StartupBackup entry, bool enable)
    {
        using var run = Registry.CurrentUser.OpenSubKey(Run, true) ?? throw new IOException("Acesso negado.");
        var current = run.GetValue(entry.Key, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
        if (enable)
        {
            if (current != null) throw new IOException("Já existe uma entrada com este nome.");
            run.SetValue(entry.Key, entry.Command, RegistryValueKind.String);
        }
        else
        {
            if (!Equals(current, entry.Command) || run.GetValueKind(entry.Key) != RegistryValueKind.String)
                throw new IOException("Entrada alterada.");
            run.DeleteValue(entry.Key, true);
        }
    }
}

internal sealed class StartupPrograms(string directory, IUserRun run, Func<StartupBackup, bool> validate)
{
    private readonly string _file = Path.Combine(directory, "initialization-backups.json");
    private List<StartupBackup> Backups() => LocalState.Load<List<StartupBackup>>(_file) ?? [];
    internal void Change(StartupRow row, bool confirmed)
    {
        if (!confirmed) return;
        var entry = row.Action ?? throw new InvalidOperationException("Somente leitura.");
        var saved = Backups();
        var enable = !row.Enabled;
        if (!validate(entry) || run.Read(entry.Key) != (enable ? null : entry.Command))
            throw new InvalidOperationException("A identidade mudou. Atualize a lista.");
        if (enable)
        {
            if (!saved.Contains(entry)) throw new InvalidOperationException("Backup não encontrado.");
        }
        else
        {
            if (saved.Any(x => x.Key.Equals(entry.Key, StringComparison.OrdinalIgnoreCase) && x != entry))
                throw new InvalidOperationException("Existe um backup diferente. Entrada preservada.");
            if (!saved.Contains(entry)) saved.Add(entry);
            LocalState.Save(_file, saved);
        }
        run.Change(entry, enable);
        if (enable) { saved.Remove(entry); LocalState.Save(_file, saved); }
    }

    private static string? Target(string command)
    {
        var text = Environment.ExpandEnvironmentVariables(command.Trim());
        var i = text.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
        if (i < 0) return null;
        var path = text[..(i + 4)].Trim('"');
        return Path.IsPathFullyQualified(path) && !path.StartsWith('\\') &&
            new DriveInfo(Path.GetPathRoot(path)!).DriveType == DriveType.Fixed && File.Exists(path) ? path : null;
    }

    // Allow only direct, known user applications. Never restore an arbitrary command from JSON.
    private static string? Fingerprint(string command)
    {
        var path = Target(command);
        if (path == null) return null;
        var suffix = command.StartsWith($"\"{path}\"", StringComparison.OrdinalIgnoreCase)
            ? command[(path.Length + 2)..] : command.Equals(path, StringComparison.OrdinalIgnoreCase) && !path.Contains(' ') ? "" : null;
        if (suffix is not ("" or " /background" or " --minimized" or " -silent" or " /minimized")) return null;
        string[] allowed = [@"VideoLAN\VLC\vlc.exe", @"ShareX\ShareX.exe", @"Google\Chrome\Application\chrome.exe",
            @"Mozilla Firefox\firefox.exe", @"Spotify\Spotify.exe", @"Microsoft OneDrive\OneDrive.exe",
            @"Dropbox\Client\Dropbox.exe", @"Zoom\bin\Zoom.exe", @"obs-studio\bin\64bit\obs64.exe"];
        if (!new[] { Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.ProgramFilesX86,
            Environment.SpecialFolder.ApplicationData, Environment.SpecialFolder.LocalApplicationData }
            .Select(Environment.GetFolderPath).Where(x => x.Length > 0)
            .Any(root => allowed.Any(rel => Path.Combine(root, rel).Equals(path, StringComparison.OrdinalIgnoreCase)))) return null;
        using var input = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(input));
    }
    internal static bool Verify(StartupBackup item) =>
        !string.IsNullOrWhiteSpace(item.Key) &&
        Describe(item.Key, item.Command, "Run · Usuário", true, item).Action == item;

    internal static StartupRow Describe(string key, string command, string origin, bool user, StartupBackup? backup = null)
    {
        try
        {
            var path = Target(command);
            var metadata = path == null ? null : ProcessMetadataCache.Read(path);
            var vendor = path == null ? null : FileVersionInfo.GetVersionInfo(path).CompanyName;
            var name = metadata?.DisplayName ?? key;
            var hash = user ? Fingerprint(command) : null;
            var action = hash == null || string.IsNullOrWhiteSpace(key) ? null : new StartupBackup(key, command, hash);
            if (backup != null && action != backup) action = null;
            var category = path == null ? "Não verificado" :
                ProcessSafetyService.IsWindowsExecutable(path) || ProcessSafetyService.IsGame(Path.GetFileNameWithoutExtension(path), path, 0)
                || new[] { "security", "defender", "antivirus", "anticheat", "vanguard", "vgtray", "steam", "meufps" }
                    .Any(s => (key + path).Contains(s, StringComparison.OrdinalIgnoreCase)) ? "Protegido" :
                path.Contains("OneDrive", StringComparison.OrdinalIgnoreCase) || path.Contains("Dropbox", StringComparison.OrdinalIgnoreCase)
                    ? "Requer atenção" : action != null ? "Opcional" :
                origin.Contains("Máquina") ? "Recomendado manter" : "Não verificado";
            var advice = category switch
            {
                "Opcional" => "Se preferir, abra o aplicativo manualmente após entrar no Windows.",
                "Requer atenção" => "A sincronização pode ficar pausada até você abrir o aplicativo.",
                "Protegido" => "Componente protegido. O MeuFPS não altera esta entrada.",
                "Recomendado manter" => "Entrada compartilhada entre usuários. Revise com o administrador.",
                _ => "Não foi possível confirmar uma alteração segura. Somente leitura."
            };
            return new(key, name, vendor ?? "N/D", origin, category, advice, backup == null, metadata?.Icon,
                category is "Opcional" or "Requer atenção" ? action : null);
        }
        catch { return Unknown(key, origin); }
    }
    private static StartupRow Unknown(string name, string source) =>
        new(name, name, "N/D", source, "Não verificado", "Somente leitura. Estado indisponível.", null, null);

    internal List<StartupRow> Read()
    {
        var rows = new List<StartupRow>();
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var hive in new[] { RegistryHive.CurrentUser, RegistryHive.LocalMachine })
        foreach (var view in hive == RegistryHive.LocalMachine && Environment.Is64BitOperatingSystem ?
            new[] { RegistryView.Registry64, RegistryView.Registry32 } : new[] { RegistryView.Default })
        {
            var user = hive == RegistryHive.CurrentUser;
            var origin = user ? "Run · Usuário" : $"Run · Máquina ({view})";
            try
            {
                using var root = RegistryKey.OpenBaseKey(hive, view);
                using var key = root.OpenSubKey(WindowsRun.Run);
                if (key == null) continue;
                foreach (var id in key.GetValueNames())
                {
                    if (user) names.Add(id);
                    try
                    {
                        var cmd = key.GetValue(id, null, RegistryValueOptions.DoNotExpandEnvironmentNames) as string;
                        rows.Add(cmd == null ? Unknown(id, origin) : Describe(id, cmd, origin,
                            user && id.Length > 0 && key.GetValueKind(id) == RegistryValueKind.String));
                    }
                    catch { rows.Add(Unknown(id, origin)); }
                }
            }
            catch { rows.Add(Unknown("Acesso indisponível", origin)); }
        }
        foreach (var backup in Backups().Where(b => !names.Contains(b.Key)))
            rows.Add(Describe(backup.Key, backup.Command, "Run · Usuário", true, backup));
        foreach (var folder in new[] { Environment.SpecialFolder.Startup, Environment.SpecialFolder.CommonStartup })
        {
            var origin = folder == Environment.SpecialFolder.Startup ? "Pasta · Usuário" : "Pasta · Máquina";
            try
            {
                foreach (var file in Directory.EnumerateFiles(Environment.GetFolderPath(folder)))
                {
                    if (Path.GetFileName(file).Equals("desktop.ini", StringComparison.OrdinalIgnoreCase)) continue;
                    var path = file;
                    if (file.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase))
                    {
                        dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell")!)!;
                        try
                        {
                            dynamic link = shell.CreateShortcut(file);
                            try { path = link.TargetPath; }
                            finally { System.Runtime.InteropServices.Marshal.ReleaseComObject(link); }
                        }
                        finally { System.Runtime.InteropServices.Marshal.ReleaseComObject(shell); }
                    }
                    rows.Add(Describe(Path.GetFileNameWithoutExtension(file), path, origin, false));
                }
            }
            catch { rows.Add(Unknown("Pasta inacessível", origin)); }
        }
        ReadPackages(rows);
        return rows;
    }

    private static void ReadPackages(List<StartupRow> rows)
    {
        // A manifest declares a task, not whether Windows currently permits it.
        const string source = "Pacote · StartupTask";
        const string query = """
            [Console]::OutputEncoding = [Text.Encoding]::UTF8
            Get-AppxPackage -PackageTypeFilter Main | ForEach-Object {
                $pkg = $_
                $manifest = Get-AppxPackageManifest -Package $pkg.PackageFullName -ErrorAction SilentlyContinue
                if ($manifest -and $manifest.SelectSingleNode("//*[@Category='windows.startupTask']")) {
                    [pscustomobject]@{Name=$pkg.Name; Publisher=$pkg.PublisherId} | ConvertTo-Json -Compress
                }
            }
            """;
        try
        {
            var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe"))
            {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
                StandardOutputEncoding = System.Text.Encoding.UTF8
            };
            foreach (var arg in new[] { "-NoLogo", "-NonInteractive", "-NoProfile", "-Command", query }) start.ArgumentList.Add(arg);
            using var child = Process.Start(start) ?? throw new IOException();
            var output = child.StandardOutput.ReadToEndAsync();
            var errors = child.StandardError.ReadToEndAsync();
            if (!child.WaitForExit(12000) || child.ExitCode != 0 || !output.Wait(1000)) throw new IOException();
            if (errors.IsCompletedSuccessfully && errors.Result.Length > 0)
                rows.Add(Unknown("Leitura parcial dos pacotes", source));
            using var lines = new StringReader(output.Result);
            while (lines.ReadLine() is string line)
            {
                using var item = System.Text.Json.JsonDocument.Parse(line);
                var name = item.RootElement.GetProperty("Name").GetString() ?? "Pacote";
                rows.Add(Unknown(name, source) with { Vendor = "Editor: " + item.RootElement.GetProperty("Publisher").GetString(),
                    Advice = "O pacote declara inicialização. Confira a permissão em Aplicativos de inicialização do Windows." });
            }
        }
        catch { rows.Add(Unknown("Pacotes indisponíveis", source)); }
    }
}
