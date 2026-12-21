using MeuFPS;
using Microsoft.Win32;
using System.Windows.Threading;
using System.Windows.Media;

var root = Path.Combine(Path.GetTempPath(), "MeuFPS-restore-test-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(root);
try
{
    Assert(HardwareInventory.Device("GPU", 22).Severity == DiagnosticSeverity.Attention &&
        HardwareInventory.Device("GPU", 43).Severity == DiagnosticSeverity.Problem, "dispositivo desativado e falha");
    Assert(HardwareInventory.Preference("GpuPreference=2;") == "Alto desempenho" &&
        HardwareInventory.Preference(null) == "N/D" && HardwareInventory.Value(0) == "N/D", "preferências e dados ausentes");
    var dedicated = new AdapterSample(1, "NVIDIA", false, 8000000000, 7900000000, 65, 2000, 85);
    var integrated = new AdapterSample(2, "AMD", true, 0, null, null, null, null);
    var warm = dedicated with { Temperature = 87, MHz = 1750 };
    var findings = DiagnosticRuleEngine.GraphicsFindings([new(0, [dedicated, integrated]),
        new(6000, [warm]), new(12000, [warm with { MHz = 1400 }])]).ToArray();
    Assert(findings.Length == 2 && findings[0].Severity == DiagnosticSeverity.Attention &&
        findings[1].Severity == DiagnosticSeverity.Unknown, "sensores separados por adaptador");
    Assert(DiagnosticRuleEngine.GraphicsFindings([new(0, [dedicated])]).Single().Severity == DiagnosticSeverity.Normal,
        "VRAM alta não comprova falha");
    Assert(DiagnosticRuleEngine.GraphicsFindings([]).Single().Evidence == "N/D", "GPU ausente");
    if (args.Contains("--inventory"))
    {
        var inventory = HardwareInventory.Read(null, CancellationToken.None);
        Console.WriteLine(string.Join(", ", inventory.GroupBy(x => x.Category).Select(g =>
            $"{g.Key}: {g.Count(x => x.Evidence != "N/D")}/{g.Count()}")));
        foreach (var a in GraphicsSensors.Read())
            Console.WriteLine($"DXCore: tipo {a.Integrated.HasValue}, capacidade {a.Capacity.HasValue}, uso {a.Resident.HasValue}, temperatura {a.Temperature.HasValue}, clock {a.MHz.HasValue}");
    }
    CheckTurbo(root);
    CheckMatches(root);
    CheckAnalysis();
    CheckDiagnosisView(root);
    var overview = MonitoringDemand.For(true, true, false, false);
    var details = MonitoringDemand.For(true, true, true, false);
    var minimized = MonitoringDemand.For(false, true, true, true);
    Assert(MonitoringDemand.Interval == TimeSpan.FromSeconds(2), "intervalo ativo");
    Assert(overview.Sensors && !overview.Processes && !overview.Metadata, "painel sem processos");
    Assert(MonitoringDemand.For(true, false, false, false) == default, "painéis ocultos");
    Assert(MonitoringDemand.For(true, false, true, false) == new MonitoringDemand(false, true, true), "somente processos");
    Assert(MonitoringDemand.For(true, true, false, true) == new MonitoringDemand(true, true, false), "seleção lateral");
    Assert(details.ChangesSince(overview) == new MonitoringDemand(false, true, true), "entrada em Processos");
    Assert(overview.ChangesSince(details) == default && details.ChangesSince(details) == default, "sem duplicação");
    Assert(minimized == default && details.ChangesSince(minimized) == details, "suspensão e retomada");
    var reads = 0;
    var sensors = new HardwareTelemetryService(() => (++reads, 55, "simulação"));
    for (var ms = 0; ms < 60000; ms += 2000)
        Assert(sensors.SampleGpu(ms).Temperature == 55, "temperatura em cache");
    Assert(reads == 10, "limite de consultas GPU em um minuto");
    var misses = 0;
    var unavailable = new HardwareTelemetryService(() => { misses++; return (null, null, "N/D"); });
    for (var ms = 0; ms < 60000; ms += 2000) unavailable.SampleGpu(ms);
    Assert(misses == 2, "repetição com sensor indisponível");
    Console.WriteLine($"GPU simulada em 60 s: {reads} consultas disponíveis, {misses} indisponíveis.");

    var tweakExisting = NewTweak("existing");
    var store = new SimulationSettingsStore(Path.Combine(root, "simulation.json"));
    store.Write(tweakExisting, 7, RegistryValueKind.DWord);
    var backup = new BackupService(Path.Combine(root, "backup.json"));
    backup.CaptureOnce(tweakExisting, store.Read(tweakExisting));
    store.Write(tweakExisting, 1, RegistryValueKind.DWord);
    Assert(backup.Restore(tweakExisting, store), "backup existente não encontrado");
    Assert(Convert.ToInt32(store.Read(tweakExisting).Value) == 7, "valor existente não foi restaurado");

    var tweakMissing = NewTweak("missing");
    backup.CaptureOnce(tweakMissing, store.Read(tweakMissing));
    store.Write(tweakMissing, 1, RegistryValueKind.DWord);
    Assert(backup.Restore(tweakMissing, store), "backup de ausência não encontrado");
    Assert(!store.Read(tweakMissing).Exists, "valor originalmente ausente não foi removido");

    var persisted = new SimulationSettingsStore(Path.Combine(root, "simulation.json"));
    Assert(persisted.Read(tweakExisting).Exists, "estado simulado não persistiu");
    Assert(!persisted.Read(tweakMissing).Exists, "ausência simulada não persistiu");

    var detector = new ReadOnlyRegistrySettingsStore();
    var detectionProbe = NewTweak("read-only-detection-" + Guid.NewGuid().ToString("N"));
    if (!args.Contains("--simulation")) Assert(!detector.Read(detectionProbe).Exists, "a leitura de uma configuração inexistente retornou um valor");
    var writeBlocked = false;
    try { detector.Write(detectionProbe, 1, RegistryValueKind.DWord); }
    catch (NotSupportedException) { writeBlocked = true; }
    Assert(writeBlocked, "o detector somente leitura aceitou uma gravação");

    var functionalPath = Path.Combine(root, "functional-store.json");
    var functionalStore = new SimulationSettingsStore(functionalPath);
    var functionalBackup = new BackupService(Path.Combine(root, "functional-backup.json"));
    var functionalTweak = NewTweak("functional-roundtrip");
    functionalBackup.CaptureOnce(functionalTweak, functionalStore.Read(functionalTweak));
    functionalStore.Write(functionalTweak, functionalTweak.EnabledValue, RegistryValueKind.DWord);
    Assert(Convert.ToInt32(functionalStore.Read(functionalTweak).Value) == 1, "o valor funcional não foi aplicado");
    functionalStore.Write(functionalTweak, functionalTweak.DisabledValue, RegistryValueKind.DWord);
    Assert(Convert.ToInt32(functionalStore.Read(functionalTweak).Value) == 0, "o valor funcional não foi desativado");
    Assert(functionalBackup.Restore(functionalTweak, functionalStore), "o backup funcional não foi localizado");
    Assert(!functionalStore.Read(functionalTweak).Exists, "a restauração funcional não preservou a ausência original");

    var logPath = Path.Combine(root, "meufps.log");
    var logs = new LogService(logPath);
    logs.Write("TESTE | registro temporário");
    Assert(logs.ReadTailLines().Length == 1, "registro de teste não foi criado");
    var oldLogContents = File.ReadAllText(logPath);
    logs.Clear();
    Assert(logs.ReadTailLines().Length == 0, "histórico não foi limpo");
    File.WriteAllText(logPath, oldLogContents);
    var reopenedLogs = new LogService(logPath);
    Assert(reopenedLogs.ReadTailLines().Length == 0, "histórico anterior reapareceu após reabrir");
    reopenedLogs.Write("TESTE | registro posterior à limpeza");
    Assert(reopenedLogs.ReadTailLines().Length == 1, "novo registro após a limpeza não foi preservado");

    var cleanupData = Path.Combine(root, "cleanup-data");
    Directory.CreateDirectory(cleanupData);
    File.WriteAllText(Path.Combine(cleanupData, "meufps.log"), "registro descartável");
    File.WriteAllText(Path.Combine(cleanupData, "meufps.log.cleared"), "marcador descartável");
    var cleanupService = new CleanupService(cleanupData);
    var cleanupScan = cleanupService.Scan(CleanupKind.MeuFpsLogs);
    Assert(cleanupScan.Files == 2 && cleanupScan.Bytes > 0, "a análise segura de limpeza não encontrou os arquivos de teste");
    var cleanupResult = cleanupService.Execute(CleanupKind.MeuFpsLogs);
    Assert(cleanupResult.DeletedFiles == 2 && cleanupResult.Failures == 0, "a limpeza isolada dos arquivos de teste falhou");
    Assert(!File.Exists(Path.Combine(cleanupData, "meufps.log")) && !File.Exists(Path.Combine(cleanupData, "meufps.log.cleared")), "a limpeza de teste deixou resíduos");
    if (!args.Contains("--simulation"))
    {
    foreach (var kind in new[] { CleanupKind.UserTemp, CleanupKind.WindowsTemp, CleanupKind.CrashDumps, CleanupKind.WerArchive, CleanupKind.ChromeCache, CleanupKind.EdgeCache, CleanupKind.RecycleBin, CleanupKind.DeliveryOptimization, CleanupKind.DefenderHistory })
    {
        var readOnlyScan = cleanupService.Scan(kind);
        Assert(readOnlyScan.Bytes >= 0 && readOnlyScan.Files >= 0 && readOnlyScan.Skipped >= 0, $"a análise somente leitura retornou dados inválidos para {kind}");
    }

    var processMonitor = new ProcessMonitorService();
    var monitorStarted = System.Diagnostics.Stopwatch.GetTimestamp();
    var processSample = processMonitor.Read();
    var monitorDuration = System.Diagnostics.Stopwatch.GetElapsedTime(monitorStarted);
    Assert(processSample.Processes.Count > 0, "monitor de processos não retornou dados");
    Assert(processSample.Processes.Any(p => p.Pid == Environment.ProcessId), "processo do teste não foi localizado");
    Assert(processSample.TotalMemoryBytes > 0, "uso de memória dos processos não foi calculado");
    Console.WriteLine($"Inventário do Windows: {processSample.Processes.Count} processos em {monitorDuration.TotalMilliseconds:0.00} ms (uma leitura em segundo plano).");

    var storageDrives = new StorageDriveService().Read();
    Assert(storageDrives.Count > 0, "nenhuma unidade de armazenamento pronta foi detectada");
    Assert(storageDrives.All(drive => drive.TotalBytes > 0 && drive.FreeBytes >= 0), "capacidade de armazenamento inválida");

    }
    var protectedProcess = ProcessSafetyService.Classify(Environment.ProcessId, "MeuFPS", Environment.ProcessPath, true, 1, false);
    Assert(!protectedProcess.CanTerminate, "o próprio MeuFPS não foi protegido contra encerramento");
    var selectableProcess = ProcessSafetyService.Classify(90001, "EditorTeste", @"C:\Apps\EditorTeste.exe", true, 1, false);
    Assert(selectableProcess.CanTerminate, "um aplicativo comum com janela não foi classificado como selecionável");
    var backgroundProcess = ProcessSafetyService.Classify(90002, "AgenteTeste", @"C:\Apps\AgenteTeste.exe", false, 1, false);
    Assert(!backgroundProcess.CanTerminate, "um processo sem janela foi liberado para encerramento automático");

    var processProfilePath = Path.Combine(root, "process-profile.json");
    var processProfile = new ProcessPreparationProfileService(processProfilePath);
    File.WriteAllText(processProfilePath, """["EditorTeste","OutroEditor","EditorTeste"]""");
    Assert(processProfile.Load().LegacyNames.Length == 2, "perfil legado não foi lido e deduplicado");
    var started = new DateTime(2026, 1, 1, 1, 0, 0, DateTimeKind.Utc);
    var simulatedSnapshot = new ProcessSnapshot(90001, "EditorTeste", 1.5, 128 * 1024 * 1024, 4, "Em execução", @"C:\Apps\EditorTeste.exe", true, 1, false, selectableProcess, started);
    var simulatedTermination = await new ProcessTerminationService().CloseAsync(simulatedSnapshot, force: false, simulate: true);
    Assert(simulatedTermination.Success && simulatedTermination.Simulated, "o encerramento simulado não foi validado");
    var incomplete = new ProcessSnapshot(90003, "", 0, 0, 0, "Informações parciais", cpuAvailable: false, memoryAvailable: false);
    Assert(!incomplete.CanTerminate && incomplete.CpuText == "N/D" && incomplete.MemoryText == "N/D", "informações ausentes devem permanecer indisponíveis e somente leitura");
    Assert(!ProcessSafetyService.Classify(90001, "EditorTeste", @"C:\Apps\EditorTeste.exe", true, 1, null).CanTerminate, "falha na consulta de criticidade liberou encerramento");
    Assert(!ProcessSafetyService.Classify(90001, "Jogo", @"C:\Steam\steamapps\common\Jogo\Jogo.exe", true, 1, false).CanTerminate, "jogo identificado pelo caminho foi liberado");
    Assert(!ProcessSafetyService.Classify(90001, "EasyAntiCheat_EOS", @"C:\Apps\EasyAntiCheat_EOS.exe", true, 1, false).CanTerminate &&
        !ProcessSafetyService.Classify(90001, "bdservicehost", @"C:\Apps\bdservicehost.exe", true, 1, false).CanTerminate,
        "um componente conhecido de proteção foi liberado");
    var reusedPid = new ProcessSnapshot(90001, "EditorTeste", 3, 0, 0, "Em execução", simulatedSnapshot.ExecutablePath, true, 1, false, selectableProcess, started.AddSeconds(1));
    Assert(ProcessTerminationService.ValidateTarget(simulatedSnapshot, reusedPid, false) is not null, "PID reutilizado passou na revalidação");
    var attentionSnapshot = new ProcessSnapshot(90001, "EditorTeste", 0, 0, 0, "Em execução", simulatedSnapshot.ExecutablePath, true, 1, false, ProcessSafetyAssessment.Attention("teste"), started);
    Assert(ProcessTerminationService.ValidateTarget(simulatedSnapshot, attentionSnapshot, false) is not null &&
        ProcessTerminationService.ValidateTarget(simulatedSnapshot, attentionSnapshot, true) is null, "a confirmação adicional não foi exigida");
    var manyProcesses = Enumerable.Range(0, 600)
        .Select(index => new ProcessSnapshot(91000 + index, "Homônimo", index % 100, index * 1024, 1, "Em execução",
            index % 3 == 0 ? @"C:\Apps\Primeiro\App.exe" : index % 3 == 1 ? @"C:\Apps\Segundo\App.exe" : null,
            true, 1, false, index % 3 != 2 ? selectableProcess : ProcessSafetyAssessment.ReadOnly("teste"), started,
            cpuAvailable: index != 599, memoryAvailable: index != 599))
        .ToArray();
    manyProcesses[0].IsSelected = true;
    Assert(ProcessTable.Filter(manyProcesses, "Homônimo", "all", "cpu").Count == 600, "a tabela filtrou a leitura geral por elegibilidade");
    Assert(ProcessTable.Filter(manyProcesses, "", "unverified", "memory").Count == 200, "filtro de não verificados incorreto");
    Assert(ProcessTable.Filter(manyProcesses, "91000", "selected", "pid").Single() == manyProcesses[0], "busca por PID ou filtro de seleção incorreto");
    Assert(ProcessTable.CategoryOf(incomplete) == ProcessCategory.Background && ProcessTable.CategoryOf(simulatedSnapshot) == ProcessCategory.Applications, "categoria da tabela incorreta");
    var systemProcess = new ProcessSnapshot(91999, "Serviço de teste", 0, 0, 0, "Em execução", sessionId: 0);
    var sections = ProcessTable.CreateSections();
    var processRows = manyProcesses.Concat([incomplete, systemProcess]).ToArray();
    var (initialRows, initialVisible) = ProcessTable.ProjectRows(processRows, sections);
    Assert(sections.Select(section => section.Category).SequenceEqual([ProcessCategory.Applications, ProcessCategory.Background, ProcessCategory.Windows]) &&
        sections.Select(section => section.IsExpanded).SequenceEqual([true, false, false]) &&
        sections.Select(section => section.Count).SequenceEqual([600, 1, 1]), "categorias, estado inicial ou contagens incorretos");
    Assert(initialRows.OfType<ProcessSection>().SequenceEqual(sections) && initialVisible.SequenceEqual(manyProcesses),
        "a lista criou subgrupos ou perdeu processos homônimos");
    sections[0].Toggle();
    sections[1].Toggle();
    var (refreshedRows, refreshedVisible) = ProcessTable.ProjectRows(ProcessTable.Filter(processRows, "", "all", "pid"), sections);
    Assert(refreshedRows.OfType<ProcessSection>().SequenceEqual(sections) && refreshedVisible.SequenceEqual([incomplete]) &&
        sections.Select(section => section.IsExpanded).SequenceEqual([false, true, false]), "a atualização modificou a expansão escolhida");
    sections[0].Toggle();
    sections[2].Toggle();
    Assert(ProcessTable.ProjectRows(processRows, sections).Visible.Count == 602, "abrir as três categorias perdeu processos");
    Assert(simulatedSnapshot.SafetyLabel == "Pode fechar" && simulatedSnapshot.CanTerminate && !incomplete.CanTerminate,
        "a nomenclatura da interface alterou as permissões");
    var legacy = ProcessProfileMatching.Review(new([], ["Homônimo", "EditorTeste"]), manyProcesses.Append(simulatedSnapshot).ToArray());
    Assert(legacy.AmbiguousNames.SequenceEqual(["Homônimo"]) && legacy.Candidates.SequenceEqual([simulatedSnapshot]), "perfil legado associou um nome ambíguo");
    processProfile.Save(new([simulatedSnapshot.ExecutablePath!, simulatedSnapshot.ExecutablePath!], ["OutroEditor"]));
    var savedProfile = processProfile.Load();
    Assert(savedProfile.ExecutablePaths.SequenceEqual([simulatedSnapshot.ExecutablePath!]) && savedProfile.LegacyNames.SequenceEqual(["OutroEditor"]), "o perfil não preservou caminhos e nomes ainda pendentes");

    var selection = new ProcessSelection();
    var visibleProcesses = new[] { manyProcesses[0], manyProcesses[2] };
    selection.Set(manyProcesses[1], true);
    selection.ToggleVisible(visibleProcesses);
    selection.Reconcile(manyProcesses);
    Assert(manyProcesses[0].IsSelected && manyProcesses[1].IsSelected && !manyProcesses[2].IsSelected, "seleção visível incluiu item bloqueado ou alterou item oculto");
    Assert(!manyProcesses[3].IsSelected, "seleção visível marcou uma instância homônima não exibida");
    selection.ToggleVisible(visibleProcesses);
    Assert(!selection.Contains(manyProcesses[0]) && selection.Contains(manyProcesses[1]), "desmarcar visíveis alterou a seleção fora da lista");
    selection.Set(simulatedSnapshot, true);
    selection.Reconcile([reusedPid]);
    Assert(!reusedPid.IsSelected && !selection.Contains(simulatedSnapshot), "a seleção sobreviveu à troca de instância do PID");
    var simulatedForce = await new ProcessTerminationService().CloseAsync(attentionSnapshot, force: true, simulate: true, attentionConfirmed: true);
    Assert(simulatedForce.Success && simulatedForce.Simulated, "forçar em simulação não resultou em operação simulada");

    var durations = new double[30];
    for (var i = 0; i < durations.Length; i++)
    {
        var start = System.Diagnostics.Stopwatch.GetTimestamp();
        var projection = ProcessTable.ProjectRows(ProcessTable.Filter(manyProcesses, "hom", "all", "cpu"), sections);
        Assert(projection.Visible.Count == 600 && projection.Rows.Count == 603, "a projeção em volume criou subgrupos ou perdeu processos");
        durations[i] = System.Diagnostics.Stopwatch.GetElapsedTime(start).TotalMilliseconds;
    }
    Array.Sort(durations);
    Console.WriteLine($"Processos: 600 simulados, filtro/ordenação/agrupamento em {durations[durations.Length / 2]:0.00} ms de mediana (30 execuções de lógica, sem WPF).");
    var iconPath = Path.GetFullPath("../../../../bin/IconCenteredV3/MeuFPS.exe", AppContext.BaseDirectory);
    var iconSample = new ProcessSnapshot(92000, "MeuFPS", 0, 0, 0, "Em execução", iconPath);
    var sameIconSample = new ProcessSnapshot(92001, "MeuFPS", 0, 0, 0, "Em execução", iconPath);
    var noMetadata = new Dictionary<string, ProcessMetadata>(StringComparer.OrdinalIgnoreCase);
    var cache = new ProcessMetadataCache();
    cache.Enrich([iconSample, sameIconSample], noMetadata);
    Assert(iconSample.AppIcon?.IsFrozen == true && ReferenceEquals(iconSample.AppIcon, sameIconSample.AppIcon), "o ícone original não foi carregado e reutilizado");
    using var testProcess = System.Diagnostics.Process.GetCurrentProcess();
    var userObjectsBefore = GetGuiResources(testProcess.Handle, 1);
    for (var i = 0; i < 24; i++) new ProcessMetadataCache().Enrich([iconSample], noMetadata);
    var userObjectsAfter = GetGuiResources(testProcess.Handle, 1);
    Assert(userObjectsAfter <= userObjectsBefore + 1, "objetos USER acumularam durante a extração de ícones");
    Console.WriteLine($"Ícones: 24 extrações, objetos USER antes/depois {userObjectsBefore}/{userObjectsAfter}.");
    var protectedSnapshot = new ProcessSnapshot(90002, "SistemaTeste", 20, 2L * 1024 * 1024 * 1024, 8, "Em execução", @"C:\Apps\SistemaTeste.exe", true, 1, true, ProcessSafetyAssessment.Protected("teste"));
    var automaticCandidates = AutomaticProcessCandidateSelector.Select([simulatedSnapshot, protectedSnapshot]);
    Assert(automaticCandidates.Count == 1 && automaticCandidates[0].Pid == simulatedSnapshot.Pid, "a seleção automática não respeitou consumo e proteção");

    var advanced = AdvancedDiagnosticService.ParsePowerShellJson("""
        {"HypervisorPresent":true,"VbsStatus":2,"ServicesConfigured":[1,2],"ServicesRunning":[1],"HypervisorBoot":"Auto","Mitigations":[{"Group":"Dep","Name":"Enable","State":"ON"},{"Group":"Aslr","Name":"HighEntropy","State":"NOTSET"},{"Group":"DynamicCode","Name":"BlockDynamicCode","State":"OFF"}],"Errors":[]}
        """);
    Assert(advanced.HypervisorRuntime == "Presente e carregado", "presença do hipervisor foi interpretada incorretamente");
    Assert(advanced.Vbs == "Ativo e em execução", "estado do VBS foi interpretado incorretamente");
    Assert(advanced.CredentialGuard == "Ativo e em execução", "Credential Guard ativo não foi detectado");
    Assert(advanced.MemoryIntegrity == "Configurado, mas não está em execução", "integridade de memória configurada foi interpretada incorretamente");
    Assert(advanced.Mitigations.Count == 3, "mitigações individuais não foram preservadas");
    Assert(advanced.Mitigations[0].State == "Ativa" && advanced.Mitigations[1].State == "Padrão do Windows" && advanced.Mitigations[2].State == "Desativada", "estados das mitigações foram interpretados incorretamente");

    var restrictedBoot = AdvancedDiagnosticService.ParsePowerShellJson("""
        {"HypervisorPresent":true,"VbsStatus":2,"ServicesConfigured":[],"ServicesRunning":[],"HypervisorBoot":"RequiresAdministrator","Mitigations":[],"Errors":[]}
        """);
    Assert(restrictedBoot.HypervisorBoot == "Requer administrador para confirmar", "leitura não elevada da inicialização não foi explicada corretamente");

    var deduplicatedLogs = new LogService(Path.Combine(root, "deduplicated.log"));
    deduplicatedLogs.WriteOnce("AVISO | Diagnóstico avançado | Teste");
    deduplicatedLogs.WriteOnce("AVISO | Diagnóstico avançado | Teste");
    Assert(deduplicatedLogs.ReadTailLines().Length == 1, "aviso idêntico foi duplicado no histórico");
    File.AppendAllText(Path.Combine(root, "deduplicated.log"), $"{DateTimeOffset.Now:O} | AVISO | Diagnóstico avançado | Inicializa��o corrompida{Environment.NewLine}");
    deduplicatedLogs.RemoveCorruptedAdvancedDiagnosticEntries();
    Assert(deduplicatedLogs.ReadTailLines().Length == 1, "entrada corrompida do diagnóstico não foi removida");
    Console.WriteLine("PASS: backup/restauração, persistência, limpeza isolada, análises somente leitura, processos e diagnóstico avançado validados.");
    return 0;
}
finally { Directory.Delete(root, true); }

[System.Runtime.InteropServices.DllImport("user32.dll")]
static extern uint GetGuiResources(IntPtr handle, uint flags);

static TweakItem NewTweak(string id) => new() { Id=id, Name=id, Description="teste", Hive=RegistryHive.CurrentUser, Path=@"Software\MeuFPS\Tests", ValueName=id };
static void CheckTurbo(string root)
{
    var plans = new TestPlans();
    var turbo = new TurboService(root, plans);
    var first = plans.Current;
    var options = new TurboOptions(true, true, true, "Discord.exe, Steam", plans.Boost);
    var favorite = new ProcessSnapshot(8512, "Discord", 90, 10, 1, "", @"C:\Apps\Discord.exe", true, 1,
        safety: ProcessSafetyAssessment.Selectable("simulado"), startedAtUtc: DateTime.UnixEpoch);
    Assert(options.Keep(favorite) && !(options with { Favorites = "" }).Keep(favorite), "favoritos");
    Assert(options.Keep(new ProcessSnapshot(60, "Sistema", 99, 1, 1, "")), "proteções");
    turbo.Activate(options, first);
    Assert(turbo.Active && turbo.Light && turbo.Pending && plans.Current == plans.Boost, "ativação");
    turbo.Restore();
    Assert(!turbo.Pending && !turbo.Light && plans.Current == first, "desativação");
    turbo.Activate(options, first);
    new TurboService(root, plans).Restore();
    Assert(plans.Current == first, "recuperação após interrupção");
    var recovered = new TurboService(root, plans);
    recovered.Activate(options, first);
    var custom = plans.Current = Guid.NewGuid();
    recovered.Restore();
    Assert(plans.Current == custom, "mudança independente");
    plans.Fail = true;
    try { recovered.Activate(options, custom); } catch (IOException) { }
    Assert(recovered.Pending && !recovered.Active, "falha parcial");
    plans.Fail = false;
    recovered.Restore();

    var run = new TestRun();
    var manager = new StartupPrograms(root, run, x => x.Hash == "simulado");
    var row = new StartupRow("App", "App", "Fornecedor", "Run", "Opcional", "", true, null, new("App", "exemplo", "simulado"));
    manager.Change(row, false);
    Assert(run.Command == "exemplo", "cancelamento");
    manager.Change(row, true);
    Assert(run.Command == null, "inicialização desabilitada");
    var restore = row with { Registered = false };
    run.Command = "outro";
    try { manager.Change(restore, true); } catch (InvalidOperationException) { }
    Assert(run.Command == "outro", "não sobrescrever nova entrada");
    run.Command = null;
    manager.Change(restore, true);
    Assert(run.Command == "exemplo", "restauração");
    Assert(!StartupPrograms.Describe("Desconhecido", "", "Run", true).Editable, "origem desconhecida");
    run.Denied = true;
    try { manager.Change(row, true); } catch (UnauthorizedAccessException) { }
    Assert(run.Command == "exemplo", "acesso negado");
    Console.WriteLine("Turbo e Inicialização: simulação aprovada.");
}

static void CheckMatches(string root)
{
    var game = new GameTarget(123, DateTime.UnixEpoch, "Jogo", "local", true);
    Assert(!game.Matches(123, DateTime.UnixEpoch.AddSeconds(1)), "PID reutilizado na captura");
    var capture = new PresentMonCapture(game, "teste");
    var open = new TaskCompletionSource();
    var end = new TaskCompletionSource();
    var wait = capture.WaitForEnd(open.Task, end.Task, open.Task);
    Assert(!wait.IsCompleted, "captura em andamento");
    capture.Stop();
    Assert(wait.Wait(1000), "cancelamento da captura");
    wait = new PresentMonCapture(game, "").WaitForEnd(open.Task, end.Task, open.Task);
    end.SetResult();
    Assert(wait.Result == end.Task, "fim do jogo");
    Assert(FrameStats.Calculate([]) == null && FrameStats.Calculate([float.NaN]) == null, "dados ausentes");
    Assert(FrameStats.Calculate([10]) is { Low1: null, Low01: null, P99: null }, "sessão curta");
    var frames = new FrameStream(123, 0);
    frames.Accept("Application,ProcessID,SwapChainAddress,msBetweenPresents,QPCTime");
    frames.Accept("app,345,A,90,1");
    frames.Accept("app,123,B,20,1");
    frames.Accept("app,123,A,NA,2");
    for (int i = 1; i <= 1000; i++)
        frames.Accept($"app,123,A,{(i == 1000 ? 100 : 10)},{i * System.Diagnostics.Stopwatch.Frequency / 100}");
    Assert(frames.Recent()[0].Fps == 100, "FPS por segundo");
    var hardware = new HardwarePoint(2, 50, 85, 70, null, 64, [new(1, "GPU", false, 8000, 4000, 64, 1700, null)]);
    var match = frames.Finish(game, DateTimeOffset.UnixEpoch, 11, [hardware], "teste")!;
    var stats = match.Stats;
    Assert(stats.Count == 1000 && stats.Stutters == 1 && stats.P95 == 10 && stats.P99 == 10 &&
        Math.Abs(stats.Low1!.Value - 1000d / 19) < .001 && stats.Low01 == 10 && stats.Minimum == 10 &&
        stats.Maximum == 100 && Math.Abs(stats.MeanMs - 10.09) < .001, "estatísticas e quedas");
    var store = new MatchStore(Path.Combine(root, "partidas"));
    store.Save(match);
    var saved = store.Load().Single();
    Assert(saved.Stats == stats && saved.Hardware.Single().Adapters.Single().Resident == 4000, "persistência");
    Assert(MetricChange.Between("FPS", 100, 110).Delta.Contains("10") &&
        MetricChange.Between("FPS", 90, 90).Trend == "Estável", "diferença percentual e estabilidade");
    var next = match with { Id = Guid.NewGuid(), Stats = stats with { Average = stats.Average * 1.1 } };
    Assert(MetricChange.Compare(match, next)[0].Trend == "Melhora" &&
        MetricChange.Compare(match, next with { GameKey = "outro" }).Length == 0 &&
        MetricChange.Between("ms", 0, 2, true).Delta.Contains("N/D"), "comparação válida");
    store.Delete(match.Id);
    Assert(store.Load().Length == 0, "exclusão de sessão simulada");
    Console.WriteLine("Partidas: CSV, estatísticas, ciclo de captura, histórico e comparação aprovados.");
}

static void CheckDiagnosisView(string root)
{
    var run = new DiagnosisRun();
    Assert(run.Request() && !run.Request() && !run.Confirm(false) && !run.Busy, "cancelamento da confirmação");
    Assert(run.Request() && run.Confirm(true) && !run.Request(), "análise única");
    Assert(DiagnosisRun.Percent(TimeSpan.FromSeconds(10)) == 40 &&
        DiagnosisRun.Percent(TimeSpan.FromSeconds(26)) == 100, "progresso observado");
    run.End();
    Assert(run.Request() && run.Confirm(true), "nova análise");
    run.End();
    Assert(DiagnosisRun.Columns(510) == 1 && DiagnosisRun.Columns(800) == 2 &&
        DiagnosisRun.Columns(1300) == 4, "grade adaptativa");

    Exception? error = null;
    var thread = new Thread(() =>
    {
        try
        {
            // Only dispatch in-memory WPF events. Never show a window.
            var app = new App();
            app.InitializeComponent();
            var plans = new TestPlans();
            var initialPlan = plans.Current;
            var view = new MainWindow(root, plans);
            var content = (System.Windows.FrameworkElement)view.Content;
            static void Click(System.Windows.Controls.Button button) =>
                button.RaiseEvent(new System.Windows.RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
            static string? VisibleLabel(System.Windows.DependencyObject node)
            {
                if (node is System.Windows.Controls.TextBlock label) return label.Text;
                for (int i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(node); i++)
                    if (VisibleLabel(System.Windows.Media.VisualTreeHelper.GetChild(node, i)) is string text) return text;
                return null;
            }
            void OpenFromButton(System.Windows.Size size)
            {
                void Layout()
                {
                    content.Measure(size);
                    content.Arrange(new System.Windows.Rect(size));
                    content.UpdateLayout();
                }
                Layout();
                var button = view.TurboCustomize;
                button.BringIntoView();
                Layout();
                var center = button.TranslatePoint(new(button.ActualWidth / 2, button.ActualHeight / 2), content);
                System.Windows.DependencyObject? hit = null;
                VisualTreeHelper.HitTest(content,
                    node => node is System.Windows.UIElement element &&
                        (element.Visibility != System.Windows.Visibility.Visible || !element.IsHitTestVisible)
                        ? HitTestFilterBehavior.ContinueSkipSelfAndChildren : HitTestFilterBehavior.Continue,
                    result => { hit = result.VisualHit; return HitTestResultBehavior.Stop; },
                    new PointHitTestParameters(center));
                Assert(button.IsEnabled && hit != null && (hit == button || button.IsAncestorOf(hit)), $"Personalizar acessível {size} {center} {hit} {button.IsEnabled}");
                var frame = new DispatcherFrame();
                var timeout = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
                timeout.Tick += (_, _) => frame.Continue = false;
                void Ready(object s, System.Windows.DependencyPropertyChangedEventArgs e)
                {
                    if (!view.MainSurface.IsEnabled) frame.Continue = false;
                }
                view.MainSurface.IsEnabledChanged += Ready;
                timeout.Start();
                try
                {
                    view.Dispatcher.Invoke(DispatcherPriority.Normal, new Action(() => Click(button)));
                    if (view.MainSurface.IsEnabled) Dispatcher.PushFrame(frame);
                }
                finally { timeout.Stop(); view.MainSurface.IsEnabledChanged -= Ready; }
                Layout();
                var overlay = view.TurboEditor;
                var panel = (System.Windows.FrameworkElement)overlay.Children[0];
                var origin = panel.TranslatePoint(new(), content);
                Assert(overlay.Visibility == System.Windows.Visibility.Visible && overlay.IsEnabled &&
                    overlay.DataContext == view && overlay.Background is SolidColorBrush { Color.A: > 0 and < 255 } &&
                    !view.MainSurface.IsEnabled && System.Windows.Controls.Panel.GetZIndex(overlay) > 0 &&
                    Math.Abs(origin.X * 2 + panel.ActualWidth - content.ActualWidth) <= 2 &&
                    Math.Abs(origin.Y * 2 + panel.ActualHeight - content.ActualHeight) <= 2, "modal centralizado e fundo bloqueado");
            }
            view.MainTabs.SelectedIndex = 0;
            OpenFromButton(new(1024, 768));
            view.TurboFavorites.Text = "Teste";
            view.TurboPlan.SelectedIndex = 1;
            Click(view.TurboSave);
            var preferences = LocalState.Load<TurboOptions>(Path.Combine(root, "turbo-options.json"));
            Assert(preferences?.Plan == plans.Boost && preferences.Favorites == "Teste" && view.TurboStatus.Text == "Desativado" &&
                plans.Current == initialPlan, "salvar sem ativar");
            Assert(view.MainTabs.Items.Count == 7, "sete abas");
            view.MainTabs.SelectedItem = view.DiagnosisTab;
            var findings = DiagnosticRuleEngine.Evaluate(new([], [], DiagnosticContext.Unknown, default, [],
                [HardwareInventory.Device("Teste", 43)]));
            Assert(DiagnosisRun.Groups(findings)[0][0].Severity == DiagnosticSeverity.Problem, "prioridade");
            view.Present(findings);
            var match = new Match(Guid.NewGuid(), "Jogo", "teste", DateTimeOffset.UnixEpoch, 15,
                FrameStats.Calculate([10,20,10])!, [new(0,100,10), new(1,50,20)], [], "teste", "");
            view.ShowMatches([match, match with { Id = Guid.NewGuid() }]);
            Assert(view.Differences.Items.Count == 7 && view.ScoreText.Text.Contains("N/D"), "histórico e comparação WPF");
            foreach (var size in new[] { new System.Windows.Size(640, 600), new System.Windows.Size(1024, 768), new System.Windows.Size(1920, 1080) })
            {
                view.MainTabs.SelectedIndex = 0;
                OpenFromButton(size);
                Assert(!view.MainSurface.IsEnabled && view.TurboFavorites.Text == "Teste" && view.TurboPlan.SelectedIndex == 1, "cancelamento preserva preferências");
                Click(view.TurboReset);
                Assert(view.TurboFavorites.Text == new TurboOptions().Favorites && view.TurboPlan.SelectedIndex == 0, "padrões");
                content.Measure(size);
                content.Arrange(new System.Windows.Rect(size));
                content.UpdateLayout();
                Assert(VisibleLabel(view.TurboPlan) == "Manter plano atual", "nome amigável do plano");
                var save = view.TurboSave.TranslatePoint(new System.Windows.Point(), content);
                Assert(view.TurboScroll.ScrollableWidth < 1 && view.TurboScroll.ActualHeight > 0 &&
                    save.X + view.TurboSave.ActualWidth <= size.Width && save.Y + view.TurboSave.ActualHeight <= size.Height, "modal responsivo");
                if (size.Width == 640) Click(view.TurboCancel);
                else if (size.Width == 1024)
                {
                    var header = (System.Windows.Controls.DockPanel)((System.Windows.Controls.Grid)
                        ((System.Windows.Controls.Border)view.TurboEditor.Children[0]).Child).Children[0];
                    Click(header.Children.OfType<System.Windows.Controls.Button>().Single());
                }
                else view.TurboFavorites.RaiseEvent(new System.Windows.Input.KeyEventArgs(
                    System.Windows.Input.Keyboard.PrimaryDevice, new TestSource(), 0, System.Windows.Input.Key.Escape)
                    { RoutedEvent = System.Windows.Input.Keyboard.KeyDownEvent });
                Assert(LocalState.Load<TurboOptions>(Path.Combine(root, "turbo-options.json")) == preferences, "descartar sem salvar");
                Assert(view.MainSurface.IsEnabled && view.TurboEditor.Visibility == System.Windows.Visibility.Collapsed, "fechar modal");
                var pair = view.QuickCards.Children.Cast<System.Windows.Controls.Border>().ToArray();
                var turbo = view.TurboAction.TranslatePoint(new System.Windows.Point(), view.QuickCards);
                var gpu = view.GameGpuAction.TranslatePoint(new System.Windows.Point(), view.QuickCards);
                Assert(view.QuickCards.Columns == (size.Width == 640 ? 1 : 2) &&
                    Math.Abs(pair[0].ActualWidth - pair[1].ActualWidth) <= 1 &&
                    Math.Abs(pair[0].ActualHeight - pair[1].ActualHeight) <= 1 &&
                    (size.Width == 640 ? gpu.Y > turbo.Y : Math.Abs(gpu.Y - turbo.Y) <= 1), "alinhamento Turbo e GPU");
                Assert(view.AdjustmentsScroll.ScrollableWidth < 1 && view.TurboAction.ActualWidth > 0 &&
                    view.TurboFavorites.ActualWidth > 0, "Turbo responsivo");
                view.MainTabs.SelectedItem = view.ProcessesTab;
                view.RunningPanel.Visibility = System.Windows.Visibility.Collapsed;
                view.StartupPanel.Visibility = System.Windows.Visibility.Visible;
                view.StartupList.ItemsSource = new[] { new StartupRow("App", "Programa de teste", "Fornecedor", "Run",
                    "Opcional", "Explicação da entrada de inicialização", true, null, new("App", "teste", "simulado")) };
                content.Measure(size);
                content.Arrange(new System.Windows.Rect(size));
                content.UpdateLayout();
                Assert(view.StartupList.ActualWidth > 0 && view.StartupList.ItemContainerGenerator.ContainerFromIndex(0) != null,
                    "lista de inicialização responsiva");
                view.RunningPanel.Visibility = System.Windows.Visibility.Visible;
                view.StartupPanel.Visibility = System.Windows.Visibility.Collapsed;
                view.MainTabs.SelectedItem = view.PerformanceTab;
                foreach (var panel in new[] { view.LivePane, view.HistoryPane, view.ComparePane })
                {
                    view.LivePane.Visibility = view.ComparePane.Visibility = view.HistoryPane.Visibility = System.Windows.Visibility.Collapsed;
                    panel.Visibility = System.Windows.Visibility.Visible;
                    content.Measure(size);
                    content.Arrange(new System.Windows.Rect(size));
                    content.UpdateLayout();
                    Assert(view.PerformanceScroll.ViewportWidth > 0 && view.PerformanceScroll.ScrollableWidth < 1 &&
                        view.NavPerformance.ActualWidth > 0, "largura do desempenho");
                }
                view.MainTabs.SelectedItem = view.DiagnosisTab;
                foreach (var page in new System.Windows.FrameworkElement[] { view.Welcome, view.Working, view.Details, view.Results })
                {
                    view.Page(page);
                    if (page == view.Details) view.AnalysisResults.ItemsSource = findings;
                    if (page == view.Working)
                    {
                        view.MainTabs.SelectedItem = view.ProcessesTab;
                        Assert(view.SelectionRail.Visibility == System.Windows.Visibility.Visible, "selecionados em Processos");
                        view.MainTabs.SelectedItem = view.DiagnosisTab;
                        Assert(view.Working.Visibility == System.Windows.Visibility.Visible, "estado após navegação");
                    }
                    content.Measure(size);
                    content.Arrange(new System.Windows.Rect(size));
                    content.UpdateLayout();
                    if (page == view.Welcome)
                    {
                        var cards = view.FeatureGrid.Children.Cast<System.Windows.Controls.Border>().ToArray();
                        Assert(cards.Length == 3 && view.FeatureGrid.Columns == (size.Width < 700 ? 1 : 3), "grade inicial");
                        Assert(cards.All(c => c.ActualWidth > 180 && Math.Abs(c.ActualWidth - cards[0].ActualWidth) <= 1 &&
                            Math.Abs(c.ActualHeight - cards[0].ActualHeight) <= 1), "proporções dos cartões");
                        Assert(view.AnalysisLight.IsChecked == false && view.AnalysisLight.Focusable &&
                            view.AnalysisLight.IsTabStop && view.SelectionRail.Visibility == System.Windows.Visibility.Collapsed,
                            "interruptor e painel do diagnóstico");
                        var titles = cards.Select(c => ((System.Windows.Controls.DockPanel)c.Child).Children[1])
                            .Select(p => p.TranslatePoint(new System.Windows.Point(), view.FeatureGrid).Y).ToArray();
                        Assert(view.FeatureGrid.Columns == 1 || titles.Max() - titles.Min() <= 1, "alinhamento de títulos");
                        Assert(view.Welcome.ActualWidth <= view.DiagnosisScroll.ViewportWidth &&
                            view.RefreshButton.ActualHeight >= 50, "limites do conteúdo e ação principal");
                        var center = view.RefreshButton.TranslatePoint(new System.Windows.Point(view.RefreshButton.ActualWidth / 2, 0), view.Welcome);
                        Assert(Math.Abs(center.X - view.Welcome.ActualWidth / 2) <= 1, "ação centralizada");
                        Console.WriteLine($"Entrada: {view.FeatureGrid.Columns} colunas, cartão {cards[0].ActualWidth} x {cards[0].ActualHeight}, altura {view.Welcome.ActualHeight}.");
                    }
                    Assert(view.DiagnosisScroll.ViewportWidth > 0 && view.DiagnosisScroll.ScrollableWidth < 1,
                        "largura do diagnóstico " + size);
                }
                Assert((int)view.Categories.Tag == (size.Width < 700 ? 1 : size.Width < 1200 ? 2 : 4), "colunas medidas");
                foreach (var cancelled in new[] { true, false })
                {
                    var saved = view.Categories.ItemsSource;
                    view.Page(view.Working);
                    view.RestoreAnalysis(view.Results, cancelled);
                    Assert(view.Results.Visibility == System.Windows.Visibility.Visible &&
                        saved == view.Categories.ItemsSource && view.AnalysisNotice.Text.Length > 0, "restauração da análise");
                }
                Console.WriteLine($"WPF sem janela: {size}, grade {view.Categories.Tag}, área {view.DiagnosisScroll.ViewportWidth}.");
            }
            Assert(view.Totals.Items.Count == 4 && view.Categories.Items.Count > 0 && !view.IsVisible, "resultado sem janela");
        }
        catch (Exception ex) { error = ex; }
    });
    thread.SetApartmentState(ApartmentState.STA);
    thread.Start();
    thread.Join();
    if (error != null) throw new Exception("Diagnóstico WPF", error);
}

static void CheckAnalysis()
{
    const long gb = 1L << 30;
    var readings = Enumerable.Range(0, 12).Select(i => new SensorPoint(i * 2000,
        new HardwareTelemetry(95, 95, 99, 60, null, "simulado", gb, 16 * gb, i > 0, 1 + i / 3),
        new MemoryReading(false, 60))).ToList();
    var processes = Enumerable.Range(0, 3).Select(i => Enumerable.Range(1, 600).Select(pid =>
        new ProcessPoint(new(pid, DateTime.UnixEpoch), $"App{pid}", pid == 20 ? 22 : 0, gb)).ToArray()).ToList();
    var sample = new DiagnosticSnapshot(readings, processes, DiagnosticContext.Game, new("Equilibrado", false),
        [new("D:", "", "", "Local", 4000 * gb, 200 * gb)], []);
    static DiagnosticSeverity Level(DiagnosticSnapshot s, string title) =>
        DiagnosticRuleEngine.Evaluate(s).Single(x => x.Title.StartsWith(title)).Severity;
    Assert(Level(sample, "Processador") == DiagnosticSeverity.Normal && Level(sample, "Placa") == DiagnosticSeverity.Normal,
        "carga em jogo não confirma gargalo");
    Assert(Level(sample, "Disco") == DiagnosticSeverity.Normal && Level(sample, "Memória") != DiagnosticSeverity.Problem,
        "espaço absoluto e RAM ocupada");
    Assert(Level(sample with { Power = new("Equilibrado", true) }, "Energia") == DiagnosticSeverity.Attention, "bateria em jogo");
    var light = sample with { Context = DiagnosticContext.Light };
    Assert(Level(light, "Processador") == DiagnosticSeverity.Attention && Level(light, "Placa") == DiagnosticSeverity.Attention &&
        Level(light, "Aplicativos") == DiagnosticSeverity.Attention, "carga sustentada em uso leve");
    processes[2][19] = processes[2][19] with { Id = new(20, DateTime.UnixEpoch.AddSeconds(5)) };
    Assert(Level(light, "Aplicativos") != DiagnosticSeverity.Attention, "PID reutilizado");
    Assert(Level(light with { Sensors = [readings[0]] }, "Processador") == DiagnosticSeverity.Unknown, "primeira leitura");
    var cached = readings.Select(x => x with { Data = x.Data with { GpuSampleAt = 1 } }).ToList();
    Assert(Level(light with { Sensors = cached }, "Placa") == DiagnosticSeverity.Unknown, "cache não é nova amostra");
    readings[^1] = readings[^1] with { Pressure = new(true, 99) };
    Assert(Level(light, "Memória") == DiagnosticSeverity.Problem, "sinal de pressão confirmado");
    var session = new ComputerAnalysisService();
    session.Add(new ProcessMonitorResult([], 0, 0, 0, true));
    Assert(session.Finish(true, default, [], []).Context == DiagnosticContext.Game, "jogo tem precedência");
    Console.WriteLine("Diagnóstico: cenários simulados com 600 processos aprovados.");
}

static void Assert(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }

sealed class TestSource : System.Windows.PresentationSource
{
    public override Visual RootVisual { get; set; } = null!;
    public override bool IsDisposed => false;
    protected override CompositionTarget GetCompositionTargetCore() => null!;
}
sealed class TestPlans : IPowerPlans
{
    public Guid Current = Guid.NewGuid(), Boost = Guid.NewGuid();
    public bool Fail;
    public Guid Active() => Current;
    public PowerPlan[] Plans() => [new(Boost, "Teste")];
    public void Apply(Guid id) { if (Fail) throw new IOException(); Current = id; }
}
sealed class TestRun : IUserRun
{
    public string? Command = "exemplo";
    public bool Denied;
    public string? Read(string key) => Denied ? throw new UnauthorizedAccessException() : Command;
    public void Change(StartupBackup entry, bool enable) => Command = enable ? entry.Command : null;
}
