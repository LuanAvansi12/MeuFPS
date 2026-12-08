using MeuFPS;
using Microsoft.Win32;

var root = Path.Combine(Path.GetTempPath(), "MeuFPS-restore-test-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(root);
try
{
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
    Assert(!detector.Read(detectionProbe).Exists, "a leitura de uma configuração inexistente retornou um valor");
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
    foreach (var kind in new[] { CleanupKind.UserTemp, CleanupKind.WindowsTemp, CleanupKind.CrashDumps, CleanupKind.WerArchive, CleanupKind.ChromeCache, CleanupKind.EdgeCache, CleanupKind.RecycleBin, CleanupKind.DeliveryOptimization, CleanupKind.DefenderHistory })
    {
        var readOnlyScan = cleanupService.Scan(kind);
        Assert(readOnlyScan.Bytes >= 0 && readOnlyScan.Files >= 0 && readOnlyScan.Skipped >= 0, $"a análise somente leitura retornou dados inválidos para {kind}");
    }

    var processMonitor = new ProcessMonitorService();
    var processSample = processMonitor.Read();
    Assert(processSample.Processes.Count > 0, "monitor de processos não retornou dados");
    Assert(processSample.Processes.Any(p => p.Pid == Environment.ProcessId), "processo do teste não foi localizado");
    Assert(processSample.TotalMemoryBytes > 0, "uso de memória dos processos não foi calculado");

    var storageDrives = new StorageDriveService().Read();
    Assert(storageDrives.Count > 0, "nenhuma unidade de armazenamento pronta foi detectada");
    Assert(storageDrives.All(drive => drive.TotalBytes > 0 && drive.FreeBytes >= 0), "capacidade de armazenamento inválida");

    var protectedProcess = ProcessSafetyService.Classify(Environment.ProcessId, "MeuFPS", Environment.ProcessPath, true, 1, false);
    Assert(!protectedProcess.CanTerminate, "o próprio MeuFPS não foi protegido contra encerramento");
    var selectableProcess = ProcessSafetyService.Classify(90001, "EditorTeste", @"C:\Apps\EditorTeste.exe", true, 1, false);
    Assert(selectableProcess.CanTerminate, "um aplicativo comum com janela não foi classificado como selecionável");
    var backgroundProcess = ProcessSafetyService.Classify(90002, "AgenteTeste", @"C:\Apps\AgenteTeste.exe", false, 1, false);
    Assert(!backgroundProcess.CanTerminate, "um processo sem janela foi liberado para encerramento automático");

    var processProfilePath = Path.Combine(root, "process-profile.json");
    var processProfile = new ProcessPreparationProfileService(processProfilePath);
    processProfile.Save(["EditorTeste", "OutroEditor", "EditorTeste"]);
    Assert(processProfile.Load().Count == 2, "a lista persistente de preparação não removeu duplicatas");
    var simulatedSnapshot = new ProcessSnapshot(90001, "EditorTeste", 1.5, 128 * 1024 * 1024, 4, "Em execução", @"C:\Apps\EditorTeste.exe", true, 1, false, selectableProcess);
    var simulatedTermination = await new ProcessTerminationService().CloseAsync(simulatedSnapshot, force: false, simulate: true);
    Assert(simulatedTermination.Success && simulatedTermination.Simulated, "o encerramento simulado não foi validado");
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

static TweakItem NewTweak(string id) => new() { Id=id, Name=id, Description="teste", Hive=RegistryHive.CurrentUser, Path=@"Software\MeuFPS\Tests", ValueName=id };
static void Assert(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
