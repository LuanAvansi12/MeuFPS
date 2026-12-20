using Microsoft.Win32;
using System.Runtime.InteropServices;
using static MeuFPS.DiagnosticSeverity;

namespace MeuFPS;

internal static class HardwareInventory
{
    internal const string Missing = "N/D";
    internal static string Value(object? value, string suffix = "") =>
        string.IsNullOrWhiteSpace(value?.ToString()) || value.ToString() == "0" ? Missing : $"{value}{suffix}";

    internal static DiagnosticFinding Device(string name, int code) =>
        new(name, code switch { 0 => Normal, 22 => Attention, < 0 => Unknown, _ => Problem },
            code < 0 ? Missing : $"Código do Windows: {code}",
            code == 22 ? "Dispositivo desabilitado. Verifique se foi intencional." :
            "Confira o código no Gerenciador de Dispositivos. Ele não comprova defeito físico.",
            "Win32_PnPEntity") { Category = "Dispositivos" };

    internal static string Preference(string? setting) => setting?.Split(';').FirstOrDefault(x =>
        x.StartsWith("GpuPreference=", StringComparison.OrdinalIgnoreCase))?.Split('=').Last() switch
    {
        "1" => "Economia de energia", "2" => "Alto desempenho", "0" => "Windows decide", _ => Missing
    };

    private static object? Field(object row, string key)
    {
        dynamic fields = ((dynamic)row).Properties_;
        try
        {
            dynamic item = fields.Item(key, 0);
            try { return item.Value; }
            finally { Marshal.ReleaseComObject(item); }
        }
        finally { Marshal.ReleaseComObject(fields); }
    }

    // Only consume an already exposed sensor. Do not start a hardware provider.
    internal static List<(string Name, double Value)> CpuTemperatures()
    {
        var result = new List<(string, double)>();
        object? locator = null, provider = null, sensors = null;
        try
        {
            locator = Activator.CreateInstance(Type.GetTypeFromProgID("WbemScripting.SWbemLocator")!);
            provider = ((dynamic)locator!).ConnectServer(".", @"root\LibreHardwareMonitor");
            sensors = ((dynamic)provider).ExecQuery("SELECT Identifier,Name,Value FROM Sensor WHERE SensorType='Temperature'");
            foreach (object sensor in (dynamic)sensors)
            {
                try
                {
                    var id = Field(sensor, "Identifier") as string ?? "";
                    if (!id.StartsWith("/intelcpu/") && !id.StartsWith("/amdcpu/")) continue;
                    double value = Convert.ToDouble(Field(sensor, "Value"));
                    if (value is > 0 and < 150) result.Add((Value(Field(sensor, "Name")), value));
                }
                finally { Marshal.ReleaseComObject(sensor); }
            }
        }
        catch (Exception) { }
        finally
        {
            if (sensors != null) Marshal.ReleaseComObject(sensors);
            if (provider != null) Marshal.ReleaseComObject(provider);
            if (locator != null) Marshal.ReleaseComObject(locator);
        }
        return result;
    }

    internal static DiagnosticFinding[] Read(string? game, CancellationToken token)
    {
        var items = new List<DiagnosticFinding>();
        void Add(string group, string title, string data, string advice, string source, DiagnosticSeverity? level = null) =>
            items.Add(new(title, level ?? (data == Missing ? Unknown : Normal), data, advice, source) { Category = group });

        // Use the built-in WMI automation interface. Do not read startup command lines or arguments.
        object? locator = null, services = null;
        void Query(string group, string title, string table, string fields, Action<object> visit, string filter = "")
        {
            token.ThrowIfCancellationRequested();
            object? rows = null;
            try
            {
                if (services == null) throw new InvalidOperationException();
                rows = ((dynamic)services).ExecQuery($"SELECT {fields} FROM {table} {filter}", "WQL", 16);
                int count = 0;
                foreach (dynamic row in (dynamic)rows!)
                {
                    try { token.ThrowIfCancellationRequested(); visit((object)row); count++; }
                    finally { Marshal.ReleaseComObject(row); }
                }
                if (count == 0 && table == "Win32_PnPEntity")
                    Add(group, title, "Nenhum erro informado nos dispositivos presentes.", "O estado pode mudar ao conectar periféricos.", table);
                else if (count == 0)
                    Add(group, title, Missing, "A consulta não retornou registros.", table);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            { Add(group, title, Missing, "O Windows não forneceu a leitura completa.", table); }
            finally { if (rows != null) Marshal.ReleaseComObject(rows); }
        }
        try
        {
            try
            {
                locator = Activator.CreateInstance(Type.GetTypeFromProgID("WbemScripting.SWbemLocator")!);
                services = ((dynamic)locator!).ConnectServer(".", @"root\cimv2");
            }
            catch (Exception ex) when (ex is COMException or ArgumentException) { }

            var temperatures = CpuTemperatures();
            if (temperatures.Count > 0)
                Add("Processador", "Temperatura da CPU", string.Join(" · ", temperatures.Take(6).Select(t => $"{t.Name}: {t.Value:0.#} °C")),
                    "A temperatura isolada não confirma redução térmica.", "Sensor WMI existente · LibreHardwareMonitor");
            if (!items.Any(i => i.Title == "Temperatura da CPU"))
                Add("Processador", "Temperatura da CPU", Missing, "Nenhum sensor compatível de CPU disponível. Zonas ACPI não representam os núcleos.", "WMI");
            Query("Memória", "Módulos", "Win32_PhysicalMemory", "DeviceLocator,Capacity,ConfiguredClockSpeed,Speed", m =>
            {
                var size = Convert.ToDouble(Field(m, "Capacity"));
                var speed = Value(Field(m, "ConfiguredClockSpeed"), " MT/s");
                Add("Memória", $"Módulo · {Value(Field(m, "DeviceLocator"))}",
                    $"{Value(size / (1L << 30), " GB")} · taxa configurada: {speed} · nominal: {Value(Field(m, "Speed"), " MT/s")}",
                    "Dados do firmware. A quantidade de módulos não confirma o modo de canais.",
                    "Win32_PhysicalMemory", speed == Missing || size <= 0 ? Unknown : Normal);
            });
            Query("Processador", "Frequência", "Win32_Processor", "Name,CurrentClockSpeed", c =>
                Add("Processador", Value(Field(c, "Name")), Value(Field(c, "CurrentClockSpeed"), " MHz"),
                    "Valor informado pelo Windows. Pode refletir a frequência nominal e variar com a carga.", "Win32_Processor"));
            Query("Inicialização", "Aplicativos", "Win32_StartupCommand", "Name", r =>
                Add("Inicialização", Value(Field(r, "Name")), "Entrada de inicialização encontrada.",
                    "O cadastro não confirma execução nem impacto. Confira Aplicativos de inicialização no Windows.", "Win32_StartupCommand"));
            Query("Dispositivos", "Estado dos dispositivos", "Win32_PnPEntity", "Name,ConfigManagerErrorCode",
                r => items.Add(Device(Value(Field(r, "Name")), Convert.ToInt32(Field(r, "ConfigManagerErrorCode") ?? -1))),
                "WHERE Present=True AND ConfigManagerErrorCode<>0");
            var drivers = new List<(string Class, string Device, string Version)>();
            Query("Drivers", "Drivers instalados", "Win32_PnPSignedDriver", "DeviceName,DriverVersion,DriverProviderName,DeviceClass",
                r => drivers.Add((Value(Field(r, "DeviceClass")), Value(Field(r, "DeviceName")),
                    $"{Value(Field(r, "DriverProviderName"))} · {Value(Field(r, "DriverVersion"))}")),
                "WHERE DeviceName IS NOT NULL");
            foreach (var group in drivers.GroupBy(d => (d.Class, d.Device, d.Version)))
            {
                var count = group.Count();
                var driver = group.Key;
                Add("Drivers", driver.Device + (count > 1 ? $" (×{count})" : ""), driver.Version,
                    "Versão instalada. A data não determina se há atualização.", $"Win32_PnPSignedDriver · {driver.Class}",
                    driver.Version.EndsWith(Missing) ? Unknown : Normal);
            }
        }
        finally
        {
            if (services != null) Marshal.ReleaseComObject(services);
            if (locator != null) Marshal.ReleaseComObject(locator);
        }
        token.ThrowIfCancellationRequested();
        var build = Environment.OSVersion.Version.Build;
        var win11 = OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000);
        Add("Windows e gráficos", "Sistema", $"Windows {(win11 ? "11" : "10")} · build {build}",
            win11 ? "Em jogos DirectX 10 e 11 em janela, confira as otimizações em Sistema → Tela → Gráficos."
                : "Confira o suporte da sua edição e as atualizações de segurança. Algumas opções gráficas exigem Windows 11.",
            "Versão do Windows", win11 ? Normal : Attention);
        string preference = Missing, scheduling = Missing;
        try
        {
            if (game != null)
                preference = Preference(Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\DirectX\UserGpuPreferences", game, null) as string);
            scheduling = Registry.GetValue(@"HKEY_LOCAL_MACHINE\SYSTEM\CurrentControlSet\Control\GraphicsDrivers", "HwSchMode", null)
                switch { 2 => "Ativação solicitada", 1 => "Desativação solicitada", _ => Missing };
        }
        catch (Exception) { }
        Add("Windows e gráficos", "Agendamento de GPU", scheduling, "A preferência não confirma suporte nem ativação pelo driver.", "HwSchMode");
        Add("Windows e gráficos", "GPU do jogo", preference,
            game == null ? "Selecione o executável em Configurar GPU do jogo e analise novamente." :
            "Confira a preferência em Gráficos. A GPU efetivamente usada depende também do jogo.", "UserGpuPreferences");
        return items.OrderBy(i => i.Title).ToArray();
    }
}
