using Microsoft.Win32;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Animation;
using System.Windows.Media;
using System.Windows.Threading;

namespace MeuFPS;

public partial class MainWindow : Window
{
    public ObservableCollection<TweakItem> Tweaks { get; } = [];
    public ObservableCollection<LogEntryView> Logs { get; } = [];
    public ObservableCollection<object> ProcessRows { get; } = [];
    public ObservableCollection<ProcessSnapshot> SelectedProcesses { get; } = [];
    public ObservableCollection<StorageDriveSnapshot> StorageDrives { get; } = [];
    public ObservableCollection<CleanupItem> CleanupItems { get; } = [];
    public ObservableCollection<MitigationDiagnostic> Mitigations { get; } = [];
    private readonly string _dataDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MeuFPS");
    private BackupService _backups;
    private readonly BackupService _simulationBackups;
    private readonly BackupService _realBackups;
    private readonly LogService _logs;
    private readonly ProcessMonitorService _processMonitor = new();
    private readonly ProcessMetadataCache _processMetadata = new();
    private readonly ProcessSection[] _processSections = ProcessTable.CreateSections();
    private IReadOnlyList<ProcessSnapshot> _visibleProcesses = [];
    private readonly HardwareTelemetryService _hardwareTelemetry = new();
    private readonly StorageDriveService _storageDrives = new();
    private readonly CleanupService _cleanupService;
    private readonly ElevatedCleanupService _elevatedCleanup = new();
    private readonly ProcessTerminationService _processTerminator = new();
    private readonly ProcessPreparationProfileService _processProfile;
    private readonly ProcessSelection _processSelection = new();
    private readonly List<string> _reopenPaths = [];
    private readonly AdvancedDiagnosticService _advancedDiagnostics = new();
    private readonly ElevatedHypervisorBootReader _hypervisorBootReader = new();
    private readonly DispatcherTimer _monitorTimer = new() { Interval = MonitoringDemand.Interval };
    private MonitoringDemand _demand;
    private bool _monitoring, _advancedRequested, _chartPending, _samplingPaused;
    private Task _processRead = Task.CompletedTask;
    private IReadOnlyList<ProcessSnapshot> _processSnapshot = [];
    private readonly Queue<double?> _cpuHistory = new();
    private readonly Queue<double?> _gpuHistory = new();
    private readonly Queue<double?> _memoryHistory = new();
    private readonly Queue<double?> _temperatureHistory = new();
    private bool _refreshingProcesses;
    private bool _renderingProcesses;
    private bool _preparingProcesses;
    private bool _updatingSelectAll;
    private bool _refreshingStorage, _storageValid;
    private bool _readingSensors;
    private ISettingsStore _store;
    private readonly ISettingsStore _simulationStore;
    private readonly ISettingsStore _realStore = new RegistrySettingsStore();
    private readonly ISettingsStore _windowsDetector = new ReadOnlyRegistrySettingsStore();
    private readonly ISettingsStore _advancedDetector = new ReadOnlyRegistrySettingsStore();
    private readonly ElevatedRegistrySettingsService _advancedElevated = new();
    private readonly Dictionary<string, TweakItem> _advancedTweaks = new(StringComparer.OrdinalIgnoreCase)
    {
        ["vbs"] = new() { Id="vbs", Name="Segurança baseada em virtualização (VBS)", Description="Controla a configuração base do VBS.", Hive=RegistryHive.LocalMachine, Path=@"SYSTEM\CurrentControlSet\Control\DeviceGuard", ValueName="EnableVirtualizationBasedSecurity", EnabledValue=1, DisabledValue=0, RequiresRestart=true },
        ["credential-guard"] = new() { Id="credential-guard", Name="Credential Guard", Description="Controla o Credential Guard sem bloqueio UEFI.", Hive=RegistryHive.LocalMachine, Path=@"SYSTEM\CurrentControlSet\Control\Lsa", ValueName="LsaCfgFlags", EnabledValue=2, DisabledValue=0, RequiresRestart=true },
        ["memory-integrity"] = new() { Id="memory-integrity", Name="Integridade de Memória", Description="Controla a integridade de código protegida pelo hipervisor sem bloqueio UEFI.", Hive=RegistryHive.LocalMachine, Path=@"SYSTEM\CurrentControlSet\Control\DeviceGuard\Scenarios\HypervisorEnforcedCodeIntegrity", ValueName="Enabled", EnabledValue=1, DisabledValue=0, RequiresRestart=true }
    };
    private readonly Dictionary<string, SettingValue> _windowsStates = [];
    private readonly HashSet<string> _simulationTouched = [];
    private readonly HashSet<string> _advancedSimulationTouched = [];
    private readonly BackupService _advancedSimulationBackups;
    private readonly BackupService _advancedRealBackups;
    private BackupService _advancedBackups;
    private readonly Dictionary<ScrollViewer,double> _smoothScrollTargets = [];
    private static readonly DependencyProperty AnimatedVerticalOffsetProperty = DependencyProperty.RegisterAttached(
        "AnimatedVerticalOffset", typeof(double), typeof(MainWindow),
        new PropertyMetadata(0d, (target,args) => { if (target is ScrollViewer viewer) viewer.ScrollToVerticalOffset((double)args.NewValue); }));
    private bool _loading;
    private bool _loadingAdvancedControls;
    private readonly bool _realMode = true;

    public MainWindow() : this(null) { }

    internal MainWindow(string? simulationDirectory, IPowerPlans? plans = null)
    {
        _plans = plans ?? new WindowsPlans();
        if (simulationDirectory != null)
        {
            _dataDir = simulationDirectory;
            _realMode = false;
        }
        InitializeComponent(); DataContext = this;
        InitTurbo();
        LogsList.PreviewMouseWheel += SmoothScrollPreviewMouseWheel;
        _simulationBackups = new(Path.Combine(_dataDir, "backup.json"));
        _realBackups = new(Path.Combine(_dataDir, "real-backup.json"));
        _advancedSimulationBackups = new(Path.Combine(_dataDir, "advanced-simulation-backup.json"));
        _advancedRealBackups = new(Path.Combine(_dataDir, "advanced-real-backup.json"));
        _backups = _realMode ? _realBackups : _simulationBackups;
        _advancedBackups = _realMode ? _advancedRealBackups : _advancedSimulationBackups;
        _logs = new(Path.Combine(_dataDir, "meufps.log"));
        _cleanupService = new(_dataDir);
        _processProfile = new(Path.Combine(_dataDir, "process-preparation-profile.json"));
        _logs.RemoveCorruptedAdvancedDiagnosticEntries();
        _simulationStore = new SimulationSettingsStore(Path.Combine(_dataDir, "simulation.json"));
        _store = _realMode ? _realStore : _simulationStore;
        foreach (var setting in _advancedTweaks.Values)
            if (_simulationStore.Read(setting).Exists) _advancedSimulationTouched.Add(setting.Id);
        Tweaks.Add(new() { Id="game-mode", Name="Priorizar jogos com o Modo de Jogo", IconGlyph="\uE7FC", Description="Pode reduzir interrupções de tarefas em segundo plano durante o jogo.", ImpactLabel="RESULTADO VARIA", Effect="Ativa o Modo de Jogo do Windows para permitir que o sistema priorize recursos durante uma sessão de jogo. O resultado pode variar conforme o hardware e os programas em segundo plano.", Hive=RegistryHive.CurrentUser, Path=@"Software\Microsoft\GameBar", ValueName="AutoGameModeEnabled", EnabledValue=1, DisabledValue=0 });
        Tweaks.Add(new() { Id="game-dvr", Name="Desativar capturas da Xbox Game Bar", IconGlyph="\uE722", Description="Clipes, capturas e atalhos de gravação podem deixar de funcionar.", ImpactLabel="PODE AFETAR GRAVAÇÕES", Effect="Desativa os recursos de captura de jogos do Windows. Clipes, capturas, gravações e alguns atalhos da Xbox Game Bar podem deixar de funcionar enquanto este ajuste estiver ativo.", Hive=RegistryHive.CurrentUser, Path=@"Software\Microsoft\Windows\CurrentVersion\GameDVR", ValueName="AppCaptureEnabled", EnabledValue=0, DisabledValue=1 });
        Tweaks.Add(new() { Id="fse", Name="Usar o modo de tela cheia legado", IconGlyph="\uE7F4", Description="Pode ajudar com compatibilidade ou latência em jogos compatíveis.", ImpactLabel="EXPERIMENTAL · REQUER REINICIALIZAÇÃO", Effect="Solicita ao Windows o comportamento legado das otimizações de tela cheia. É um ajuste experimental que pode ajudar com compatibilidade ou latência em jogos compatíveis e não garante melhora de desempenho.", Hive=RegistryHive.CurrentUser, Path=@"System\GameConfigStore", ValueName="GameDVR_FSEBehaviorMode", EnabledValue=2, DisabledValue=0, RequiresRestart=true });
        Tweaks.Add(new() { Id="game-dvr-background", Name="Bloquear o gravador de jogos em segundo plano", IconGlyph="\uE714", Description="Pode impedir clipes e gravações em segundo plano.", ImpactLabel="DESATIVA O GAME DVR", Effect="Define o Game DVR como desativado para o usuário atual. Esse controle complementa a opção de capturas da Game Bar e pode impedir clipes e gravações em segundo plano. Não garante aumento de FPS.", Hive=RegistryHive.CurrentUser, Path=@"System\GameConfigStore", ValueName="GameDVR_Enabled", EnabledValue=0, DisabledValue=1 });
        AddCleanupItems();
        Opacity = 0;
        _monitorTimer.Tick += (_, _) => ScheduleMonitoring(periodic: true);
        StateChanged += (_, _) => { UpdateMaximizeButton(); ScheduleMonitoring(); };
        IsVisibleChanged += (_, _) => ScheduleMonitoring();
        TelemetryPanel.IsVisibleChanged += (_, _) => ScheduleMonitoring();
        if (simulationDirectory == null) Loaded += async (_, _) =>
        {
            Opacity = 1;
            _monitoring = true;
            ScheduleMonitoring();
            await RefreshAllAsync(false);
            if (_monitoring) await RefreshStorageAsync(false);
        };
        Closing += FinishCaptureOnClose;
        Closed += (_, _) => { _analysisCancel?.Cancel(); _monitoring = false; _monitorTimer.Stop(); };
    }

    private void AddCleanupItems()
    {
        CleanupItems.Add(new() { Kind=CleanupKind.UserTemp, Section="Windows e usuário", Title="Temporários do usuário", Description="Arquivos da pasta temporária do seu perfil com mais de 24 horas. Arquivos em uso são ignorados.", IconGlyph="\uE74D", RiskLabel="SEGURO · 24 HORAS", RiskAccent="#63B79A" });
        CleanupItems.Add(new() { Kind=CleanupKind.WindowsTemp, Section="Windows e usuário", Title="Temporários do Windows", Description="Arquivos antigos da pasta Temp do Windows. Exige administrador e preserva itens dos últimos sete dias.", IconGlyph="\uE770", RiskLabel="ADMIN · 7 DIAS", RiskAccent="#79AFC2", RequiresAdministrator=true });
        CleanupItems.Add(new() { Kind=CleanupKind.CrashDumps, Section="Windows e usuário", Title="Dumps de falhas antigos", Description="Relatórios locais de aplicativos que falharam há mais de sete dias. Podem ser úteis para diagnóstico.", IconGlyph="\uE7BA", RiskLabel="DIAGNÓSTICO", RiskAccent="#D8B66A" });
        CleanupItems.Add(new() { Kind=CleanupKind.WerArchive, Section="Windows e usuário", Title="Relatórios WER arquivados", Description="Relatórios de erros já arquivados pelo Windows há mais de quatorze dias. Não limpa a fila de envio recente.", IconGlyph="\uE8A5", RiskLabel="ADMIN · 14 DIAS", RiskAccent="#D8B66A", RequiresAdministrator=true });
        CleanupItems.Add(new() { Kind=CleanupKind.DeliveryOptimization, Section="Windows e usuário", Title="Cache de Otimização de Entrega", Description="Analisa o cache protegido e o remove pelo comando oficial do Windows. A leitura completa pode exigir administrador.", IconGlyph="\uE896", RiskLabel="PODE BAIXAR NOVAMENTE", RiskAccent="#D8B66A", RequiresAdministrator=true, AllowActionWhenEmpty=true, ActionLabel="Limpar cache" });
        CleanupItems.Add(new() { Kind=CleanupKind.RecycleBin, Section="Windows e usuário", Title="Lixeira", Description="Remove permanentemente os itens enviados para a Lixeira. Esta ação não pode ser restaurada pelo MeuFPS.", IconGlyph="\uE74D", RiskLabel="IRREVERSÍVEL", RiskAccent="#E28C7A", ActionLabel="Esvaziar" });
        CleanupItems.Add(new() { Kind=CleanupKind.ChromeCache, Section="Navegadores", Title="Cache do Google Chrome", Description="Limpa somente arquivos de cache, código e GPU dos perfis locais. Cookies, histórico, senhas e sessões são preservados.", IconGlyph="\uE774", RiskLabel="FECHAR O CHROME", RiskAccent="#79AFC2" });
        CleanupItems.Add(new() { Kind=CleanupKind.EdgeCache, Section="Navegadores", Title="Cache do Microsoft Edge", Description="Limpa somente caches recriáveis dos perfis locais. Não remove cookies, histórico, favoritos ou senhas.", IconGlyph="\uE774", RiskLabel="FECHAR O EDGE", RiskAccent="#79AFC2" });
        CleanupItems.Add(new() { Kind=CleanupKind.MeuFpsLogs, Section="MeuFPS", Title="Logs do MeuFPS", Description="Limpa o histórico local de atividades e marcadores antigos do aplicativo.", IconGlyph="\uE81C", RiskLabel="SOMENTE MEUFPS", RiskAccent="#63B79A" });
        CleanupItems.Add(new() { Kind=CleanupKind.WindowsStorageSettings, Section="Ferramentas oficiais", Title="Limpeza oficial do Windows", Description="Abre as recomendações de armazenamento para Windows.old, atualizações e outras categorias gerenciadas pelo sistema.", IconGlyph="\uE7F1", RiskLabel="RECOMENDADO", RiskAccent="#63B79A", IsActionOnly=true, ActionLabel="Abrir Windows" });
        CleanupItems.Add(new() { Kind=CleanupKind.DefenderHistory, Section="Ferramentas oficiais", Title="Histórico do Microsoft Defender", Description="Consulta a disponibilidade do histórico protegido e abre a tela oficial. O MeuFPS não apaga registros de segurança nem itens da quarentena.", IconGlyph="\uE72E", RiskLabel="SOMENTE CONSULTA", RiskAccent="#79AFC2", AllowActionWhenEmpty=true, ActionLabel="Abrir Defender" });
    }

    private async Task RefreshAllAsync(bool showFeedback = true)
    {
        try
        {
            RefreshButton.IsEnabled=false; Status("Lendo CPU, GPU, RAM e Windows…");
            var started=DateTime.UtcNow; var d=await Task.Run(()=>new DiagnosticService().Read());
            if(showFeedback){var remaining=TimeSpan.FromMilliseconds(650)-(DateTime.UtcNow-started);if(remaining>TimeSpan.Zero)await Task.Delay(remaining);}
            CpuText.Text=d.Cpu; GpuText.Text=d.Gpu; RamText.Text=d.Ram; WindowsText.Text=d.Windows; RefreshStates();
            Status($"Diagnóstico atualizado às {DateTime.Now:HH:mm:ss} • somente leitura");
        }
        catch(Exception ex){Fail("Falha no diagnóstico",ex);}
        finally{RefreshButton.IsEnabled=true;}
    }

    private async Task RefreshAdvancedAsync(bool showFeedback = true)
    {
        try
        {
            AdvancedRefreshButton.IsEnabled = false;
            RefreshAdvancedControlStates();
            AdvancedRefreshButtonText.Text = "Lendo…";
            AdvancedUpdatedText.Text = "Consultando fontes nativas do Windows…";
            var result = await _advancedDiagnostics.ReadAsync();
            HypervisorRuntimeText.Text = result.HypervisorRuntime;
            HypervisorBootText.Text = $"Inicialização: {result.HypervisorBoot}";
            UpdateHypervisorRuntimeBadge(result.HypervisorRuntime);
            VbsStateText.Text = result.Vbs;
            CredentialGuardStateText.Text = result.CredentialGuard;
            MemoryIntegrityStateText.Text = result.MemoryIntegrity;
            RefreshAdvancedControlStates();
            Mitigations.Clear();
            foreach (var mitigation in result.Mitigations) Mitigations.Add(mitigation);
            AdvancedUpdatedText.Text = result.Warnings.Count == 0
                ? $"Atualizado às {DateTime.Now:HH:mm:ss} • somente leitura"
                : $"Atualizado com {result.Warnings.Count} leitura(s) restrita(s) • consulte o histórico";
            foreach (var warning in result.Warnings) _logs.WriteOnce($"AVISO | Diagnóstico avançado | {warning}");
            if (showFeedback) Status("Diagnóstico avançado atualizado; nenhuma configuração foi alterada.");
            RefreshLogs();
        }
        catch (Exception ex)
        {
            AdvancedUpdatedText.Text = "Não foi possível concluir a leitura avançada.";
            Fail("Falha no diagnóstico avançado", ex);
        }
        finally
        {
            AdvancedRefreshButtonText.Text = "Atualizar diagnóstico avançado";
            AdvancedRefreshButton.IsEnabled = true;
        }
    }

    private async void RefreshAdvancedClicked(object sender, RoutedEventArgs e) => await RefreshAdvancedAsync();

    private void UpdateHypervisorRuntimeBadge(string runtime)
    {
        var active = runtime.Contains("Presente", StringComparison.OrdinalIgnoreCase) || runtime.Contains("carregado", StringComparison.OrdinalIgnoreCase);
        var unknown = runtime.Contains("Não foi possível", StringComparison.OrdinalIgnoreCase);
        HypervisorRuntimeBadgeText.Text = active ? "ATIVO AGORA" : unknown ? "NÃO CONFIRMADO" : "NÃO CARREGADO";
        var color = active ? Color.FromRgb(200, 217, 194) : unknown ? Color.FromRgb(240, 195, 107) : Color.FromRgb(226, 140, 122);
        var brush = new SolidColorBrush(color);
        HypervisorRuntimeBadge.BorderBrush = brush;
        HypervisorRuntimeDot.Fill = brush;
        HypervisorRuntimeBadge.Background = new SolidColorBrush(Color.FromArgb(82, color.R, color.G, color.B));
    }

    private async void RefreshHypervisorBootElevatedClicked(object sender, RoutedEventArgs e)
    {
        try
        {
            HypervisorBootRefreshButton.IsEnabled = false;
            HypervisorBootText.Text = "Inicialização: aguardando autorização…";
            var state = await Task.Run(_hypervisorBootReader.Read);
            HypervisorBootText.Text = $"Inicialização: {state}";
            _logs.Write($"LEITURA | Inicialização do hipervisor | {state}");
            Status("Inicialização do hipervisor confirmada em modo somente leitura.");
            RefreshLogs();
        }
        catch (OperationCanceledException)
        {
            HypervisorBootText.Text = "Inicialização: consulta cancelada";
            Status("Consulta administrativa cancelada; nenhuma configuração foi alterada.");
        }
        catch (Exception ex)
        {
            HypervisorBootText.Text = "Inicialização: não foi possível confirmar";
            Fail("Falha ao consultar a inicialização do hipervisor", ex);
        }
        finally { HypervisorBootRefreshButton.IsEnabled = true; }
    }

    private void RefreshAdvancedControlStates()
    {
        _loadingAdvancedControls = true;
        try
        {
            foreach (var pair in _advancedTweaks)
            {
                var id = pair.Key;
                var setting = pair.Value;
                var real = _advancedDetector.Read(setting);
                var simulated = !_realMode && _advancedSimulationTouched.Contains(id);
                var shown = simulated ? _simulationStore.Read(setting) : real;
                var enabled = shown.Exists && ValuesEqual(shown.Value, setting.EnabledValue);
                var toggle = AdvancedToggle(id);
                var configText = AdvancedConfigText(id);
                var restoreButton = AdvancedRestoreButton(id);
                var blocked = IsAdvancedControlBlocked(id, out var blockReason);
                toggle.IsChecked = enabled;
                toggle.IsEnabled = !blocked;
                toggle.ToolTip = blocked ? blockReason : "Alteração individual; requer confirmação e reinicialização.";
                configText.Text = simulated
                    ? $"Simulação: {(enabled ? "habilitado" : "desabilitado")}"
                    : blocked
                        ? blockReason
                        : !real.Exists ? "Configuração: padrão do Windows" : $"Configuração: {(enabled ? "habilitada" : "desabilitada")}";
                var hasBackup = _advancedBackups.Load().Entries.ContainsKey(id);
                restoreButton.IsEnabled = hasBackup && (!blocked || !_realMode);
                restoreButton.ToolTip = hasBackup ? "Restaurar exatamente o valor original" : "Nenhum backup original foi criado ainda";
            }
        }
        catch (Exception ex) { _logs.Write($"ERRO | Controles avançados | {ex.Message}"); }
        finally { _loadingAdvancedControls = false; }
    }

    private async void AdvancedToggleClicked(object sender, RoutedEventArgs e)
    {
        if (_loadingAdvancedControls || sender is not CheckBox { Tag: string id } toggle || !_advancedTweaks.TryGetValue(id, out var setting)) return;
        var enable = toggle.IsChecked == true;
        if (IsAdvancedControlBlocked(id, out var blockReason)) { Status(blockReason); RefreshAdvancedControlStates(); return; }
        try
        {
            var original = _advancedDetector.Read(setting);
            if (original.Exists && original.Kind != RegistryValueKind.DWord)
                throw new NotSupportedException("O valor atual não é DWORD; a alteração foi bloqueada para garantir restauração exata.");
            if (!_realMode)
            {
                _advancedBackups.CaptureOnce(setting, original);
                _advancedSimulationTouched.Add(id);
                _simulationStore.Write(setting, enable ? setting.EnabledValue : setting.DisabledValue, RegistryValueKind.DWord);
                _logs.Write($"SIMULAÇÃO | Controle avançado {(enable ? "habilitado" : "desabilitado")} | {setting.Name}");
                ShowRestartPanel();
                RefreshAdvancedControlStates();
                Status("Alteração avançada simulada; o Windows não foi modificado.");
                return;
            }
            var dependency = id is "credential-guard" or "memory-integrity" ? "\n\nEste recurso depende do VBS e do hipervisor." : "\n\nDesativar o VBS pode afetar recursos de segurança e virtualização dependentes.";
            if (!ConfirmRealChange($"{(enable ? "Habilitar" : "Desabilitar")} '{setting.Name}'?{dependency}\n\nSerá solicitado acesso de administrador e a alteração só será concluída após reiniciar.")) { RefreshAdvancedControlStates(); return; }
            _advancedBackups.CaptureOnce(setting, original);
            toggle.IsEnabled = false;
            await Task.Run(() => _advancedElevated.WriteDword(setting, enable ? setting.EnabledValue : setting.DisabledValue));
            _logs.Write($"WINDOWS | Controle avançado {(enable ? "habilitado" : "desabilitado")} | {setting.Name}");
            ShowRestartPanel();
            await RefreshAdvancedAsync(false);
            Status("Configuração avançada gravada; reinicie para que o estado de execução seja atualizado.");
        }
        catch (OperationCanceledException) { Status("Operação cancelada; nenhuma alteração avançada foi aplicada."); RefreshAdvancedControlStates(); }
        catch (Exception ex) { Fail($"Falha ao alterar {setting.Name}", ex); RefreshAdvancedControlStates(); }
    }

    private async void AdvancedRestoreClicked(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string id } || !_advancedTweaks.TryGetValue(id, out var setting)) return;
        var backup = _advancedBackups.Load();
        if (!backup.Entries.TryGetValue(id, out var entry)) { Status("Ainda não existe backup original para esse controle avançado."); return; }
        if (_realMode && IsAdvancedControlBlocked(id, out var blockReason)) { Status(blockReason); return; }
        try
        {
            if (!_realMode)
            {
                _advancedBackups.Restore(setting, _simulationStore);
                _advancedSimulationTouched.Remove(id);
                _logs.Write($"SIMULAÇÃO | Restauração avançada | {setting.Name}");
                RefreshAdvancedControlStates();
                Status("Simulação removida; o estado real voltou a ser exibido.");
                return;
            }
            if (!ConfirmRealChange($"Restaurar exatamente o valor original de '{setting.Name}'?\n\nSerá solicitado acesso de administrador e a reinicialização será necessária.")) return;
            await Task.Run(() => _advancedElevated.Restore(setting, entry));
            _logs.Write($"WINDOWS | Restauração avançada concluída | {setting.Name}");
            ShowRestartPanel();
            await RefreshAdvancedAsync(false);
            Status("Valor avançado original restaurado; reinicie para concluir.");
        }
        catch (OperationCanceledException) { Status("Restauração cancelada; o Windows não foi alterado."); }
        catch (Exception ex) { Fail($"Falha ao restaurar {setting.Name}", ex); }
    }

    private CheckBox AdvancedToggle(string id) => id switch { "vbs" => VbsControlToggle, "credential-guard" => CredentialGuardControlToggle, _ => MemoryIntegrityControlToggle };
    private TextBlock AdvancedConfigText(string id) => id switch { "vbs" => VbsConfigText, "credential-guard" => CredentialGuardConfigText, _ => MemoryIntegrityConfigText };
    private Button AdvancedRestoreButton(string id) => id switch { "vbs" => VbsRestoreButton, "credential-guard" => CredentialGuardRestoreButton, _ => MemoryIntegrityRestoreButton };

    private static bool IsAdvancedControlBlocked(string id, out string reason)
    {
        try
        {
            static object? Read(string path, string name)
            {
                using var key = Registry.LocalMachine.OpenSubKey(path, false);
                return key?.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
            }
            if (id == "vbs")
            {
                if (Read(@"SOFTWARE\Policies\Microsoft\Windows\DeviceGuard", "EnableVirtualizationBasedSecurity") is not null) { reason = "Gerenciado por política do Windows"; return true; }
                if (Convert.ToInt32(Read(@"SYSTEM\CurrentControlSet\Control\DeviceGuard", "Locked") ?? 0) == 1) { reason = "Protegido por bloqueio UEFI"; return true; }
            }
            else if (id == "credential-guard")
            {
                if (Read(@"SOFTWARE\Policies\Microsoft\Windows\DeviceGuard", "LsaCfgFlags") is not null) { reason = "Gerenciado por política do Windows"; return true; }
                if (Convert.ToInt32(Read(@"SYSTEM\CurrentControlSet\Control\Lsa", "LsaCfgFlags") ?? 0) == 1) { reason = "Credential Guard protegido por bloqueio UEFI"; return true; }
            }
            else
            {
                if (Read(@"SOFTWARE\Policies\Microsoft\Windows\DeviceGuard", "HypervisorEnforcedCodeIntegrity") is not null) { reason = "Gerenciado por política do Windows"; return true; }
                if (Convert.ToInt32(Read(@"SYSTEM\CurrentControlSet\Control\DeviceGuard\Scenarios\HypervisorEnforcedCodeIntegrity", "Locked") ?? 0) == 1) { reason = "Integridade de Memória protegida por bloqueio UEFI"; return true; }
            }
        }
        catch (Exception ex) { reason = $"Não foi possível validar bloqueios: {ex.Message}"; return true; }
        reason = "";
        return false;
    }

    private void MainTabsSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!ReferenceEquals(e.OriginalSource, sender) || sender is not TabControl tabs) return;
        SyncNavigation(tabs.SelectedIndex);
        WorkspaceScroll?.ScrollToTop();
        if (tabs.SelectedIndex == 2) RenderProcesses();
        if (tabs.SelectedIndex == 6 && IsLoaded) OpenPerformance();
        ScheduleMonitoring();
        if (!IsLoaded || !SystemParameters.ClientAreaAnimation) return;
        Dispatcher.BeginInvoke(() =>
        {
            if (tabs.Template.FindName("SelectedContentHost", tabs) is not ContentPresenter host) return;
            var fade = new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(240))
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
                FillBehavior = FillBehavior.Stop
            };
            fade.Completed += (_, _) => { host.BeginAnimation(OpacityProperty, null); host.Opacity = 1; };
            host.BeginAnimation(OpacityProperty, fade, HandoffBehavior.SnapshotAndReplace);
            if (host.RenderTransform is TranslateTransform translate)
            {
                var movement = new DoubleAnimation(12, 0, TimeSpan.FromMilliseconds(280))
                {
                    EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
                    FillBehavior = FillBehavior.Stop
                };
                movement.Completed += (_, _) => { translate.BeginAnimation(TranslateTransform.YProperty, null); translate.Y = 0; };
                translate.BeginAnimation(TranslateTransform.YProperty, movement, HandoffBehavior.SnapshotAndReplace);
            }
        }, DispatcherPriority.Loaded);
    }

    private void NavigateTabClicked(object sender, RoutedEventArgs e)
    {
        if (sender is RadioButton { Tag: string tag } && int.TryParse(tag, out var index))
            MainTabs.SelectedIndex = index;
    }

    private void MainNavigationPreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.OriginalSource is not RadioButton current) return;

        RadioButton[] buttons = [NavAdjustments, NavDiagnosis, NavPerformance, NavAdvanced, NavProcesses, NavCleanup, NavActivities];
        var index = Array.IndexOf(buttons, current);
        var target = e.Key switch
        {
            System.Windows.Input.Key.Left or System.Windows.Input.Key.Up => (index + buttons.Length - 1) % buttons.Length,
            System.Windows.Input.Key.Right or System.Windows.Input.Key.Down => (index + 1) % buttons.Length,
            System.Windows.Input.Key.Home => 0,
            System.Windows.Input.Key.End => buttons.Length - 1,
            System.Windows.Input.Key.Enter => index,
            _ => -1
        };
        if (target < 0) return;

        MainTabs.SelectedIndex = int.Parse((string)buttons[target].Tag);
        buttons[target].Focus();
        e.Handled = true;
    }

    private void WorkspaceScrollSizeChanged(object sender, SizeChangedEventArgs e)
    {
        MainNavigation.Columns = e.NewSize.Width < 1000 ? 4 : 7;
        var monitorWidth = Math.Clamp(e.NewSize.Width * 0.26, 320, 445);
        var stacked = e.NewSize.Width < 1050;
        MonitorColumn.Width = new GridLength(stacked ? 0 : monitorWidth);
        Grid.SetRow(MonitorRail, stacked ? 1 : 0);
        Grid.SetColumn(MonitorRail, stacked ? 0 : 1);
        MonitorRail.Margin = stacked ? new Thickness(0, 12, 0, 0) : new Thickness(8, 0, 0, 0);

        Workspace.Height = Math.Max(680, e.NewSize.Height - 20);
        MonitorRail.MaxHeight = stacked ? double.PositiveInfinity : Workspace.Height;
        var workspaceWidth = e.NewSize.Width - (stacked ? 0 : monitorWidth);
        CleanupItemsList.Tag = workspaceWidth >= 950 ? 2 : 1;
    }

    private void ProcessesListLoaded(object sender, RoutedEventArgs e)
    {
        if (sender is ListView list && FindVisualChild<ScrollContentPresenter>(list) is { } viewport)
            ProcessColumnHeader.SetBinding(WidthProperty, new System.Windows.Data.Binding(nameof(ActualWidth)) { Source = viewport });
    }

    private void ReviewHeaderChanged(object sender, SizeChangedEventArgs e)
    {
        if (!e.WidthChanged) return;
        var inline = e.NewSize.Width >= 1120;
        ActionsColumn.Width = inline ? new GridLength(1.55, GridUnitType.Star) : new GridLength(0);
        Grid.SetRow(ReviewActions, inline ? 0 : 1);
        Grid.SetColumn(ReviewActions, inline ? 1 : 0);
        Grid.SetColumnSpan(ReviewActions, inline ? 1 : 2);
        ReviewActions.Margin = new Thickness(0, inline ? 0 : 10, 0, 0);
    }

    private void QuickCardsSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (e.WidthChanged && sender is System.Windows.Controls.Primitives.UniformGrid cards)
            cards.Columns = e.NewSize.Width >= 840 ? 2 : 1;
    }

    private void TweaksGridSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (!e.WidthChanged || sender is not ListView list) return;

        const double minimumCellWidth = 275;
        // Keep complete rows for the four adjustments at each width.
        list.Tag = e.NewSize.Width >= 4 * minimumCellWidth ? 4
            : e.NewSize.Width >= 2 * minimumCellWidth ? 2 : 1;
    }

    private void SyncNavigation(int selectedIndex)
    {
        if (NavAdjustments is null) return;
        NavAdjustments.IsChecked = selectedIndex == 0;
        NavAdvanced.IsChecked = selectedIndex == 1;
        NavProcesses.IsChecked = selectedIndex == 2;
        NavCleanup.IsChecked = selectedIndex == 3;
        NavActivities.IsChecked = selectedIndex == 4;
        NavDiagnosis.IsChecked = selectedIndex == 5;
        NavPerformance.IsChecked = selectedIndex == 6;
        if (HeaderSectionText is not null)
        {
            var sections = new[] { "Ajustes principais", "Controles avançados", "Processos", "Limpeza", "Atividades", "Diagnóstico", "Desempenho" };
            HeaderSectionText.Text = selectedIndex >= 0 && selectedIndex < sections.Length ? sections[selectedIndex] : "Central de desempenho";
            if (IsLoaded) FadeIn(HeaderSectionText, 160);
        }
    }

    private void RefreshStates()
    {
        _loading=true;
        foreach(var t in Tweaks)
        {
            SettingValue windowsValue;
            try{windowsValue=_windowsDetector.Read(t);_windowsStates[t.Id]=windowsValue;}
            catch(Exception ex){windowsValue=new(false,null,RegistryValueKind.None);_windowsStates[t.Id]=windowsValue;_logs.Write($"ERRO | Falha ao ler estado do Windows | {t.Name} | {ex.Message}");}

            var simulated=!_realMode&&_simulationTouched.Contains(t.Id);
            var displayed=simulated?_store.Read(t):windowsValue;
            t.IsEnabled=displayed.Exists&&ValuesEqual(displayed.Value,t.EnabledValue);
            t.CurrentState=simulated
                ? (t.IsEnabled?"Ativo somente na simulação":"Desativado somente na simulação")
                : windowsValue.Exists
                    ? (t.IsEnabled?"Ativo no Windows":ValuesEqual(windowsValue.Value,t.DisabledValue)?"Desativado no Windows":$"Windows: valor {windowsValue.Value}")
                    : "Não configurado no Windows";
        }
        _loading=false;
        UpdateOptimizationActiveBadge();
        UpdateApplyAllButton();
        RefreshLogs();
    }
    private void UpdateOptimizationActiveBadge()
    {
        var implemented=Tweaks.Where(t=>t.IsImplemented).ToList();
        var allActive=implemented.Count>0&&implemented.All(t=>t.IsEnabled);
        OptimizationActiveBadge.ToolTip=_realMode?"Todas as melhorias estão ativas no Windows.":"Todas as melhorias estão ativas na simulação.";
        if(allActive&&OptimizationActiveBadge.Visibility!=Visibility.Visible)
        {
            OptimizationActiveBadge.Opacity=0;
            OptimizationActiveBadge.Visibility=Visibility.Visible;
            FadeIn(OptimizationActiveBadge,220);
        }
        else if(!allActive)
        {
            OptimizationActiveBadge.BeginAnimation(OpacityProperty,null);
            OptimizationActiveBadge.Opacity=1;
            OptimizationActiveBadge.Visibility=Visibility.Collapsed;
        }
    }
    private void UpdateApplyAllButton()
    {
        var pending = Tweaks.Count(t => t.IsImplemented && !t.IsEnabled);
        ApplyAllButton.IsEnabled = pending > 0;

        if (pending == 0)
        {
            ApplyAllButtonTitle.Text = "Todas as melhorias ativas";
            ApplyAllButtonSubtitle.Text = "Nenhum ajuste pendente";
            ApplyAllButton.ToolTip = "Todas as melhorias implementadas já estão ativas.";
            return;
        }

        ApplyAllButtonTitle.Text = "Ativar todas as melhorias";
        ApplyAllButtonSubtitle.Text = pending == 1
            ? "Aplicar 1 ajuste pendente"
            : $"Aplicar os {pending} ajustes pendentes";
        ApplyAllButton.ToolTip = pending == 1
            ? "Ativar o ajuste pendente"
            : $"Ativar os {pending} ajustes pendentes";
    }
    private static bool ValuesEqual(object? a,object b)=>Convert.ToString(a,System.Globalization.CultureInfo.InvariantCulture)==Convert.ToString(b,System.Globalization.CultureInfo.InvariantCulture);

    private void TweakClicked(object sender,RoutedEventArgs e)
    {
        if(_loading||sender is not CheckBox{Tag:TweakItem t})return;
        if(_realMode&&!ConfirmRealChange($"{(t.IsEnabled?"Aplicar":"Desativar")} '{t.Name}' no Windows?")){RefreshStates();return;}
        try
        {
            var original=_windowsStates.TryGetValue(t.Id,out var value)?value:_windowsDetector.Read(t);
            _backups.CaptureOnce(t,original);
            if(_realMode)_store.Write(t,t.IsEnabled?t.EnabledValue:t.DisabledValue,RegistryValueKind.DWord);
            else{_simulationTouched.Add(t.Id);if(t.IsEnabled)_store.Write(t,t.EnabledValue,RegistryValueKind.DWord);else _store.Delete(t);}
            _logs.Write($"{(_realMode?"WINDOWS":"SIMULAÇÃO")} | {(t.IsEnabled?"Ativado":"Desativado")} | {t.Name}");
            if(t.RequiresRestart)ShowRestartPanel();
            RefreshStates();
            Status(_realMode?"Alteração aplicada ao Windows; o valor original está preservado.":"Operação simulada concluída; o Windows não foi alterado.");
        }
        catch(Exception ex){Fail($"Falha em {t.Name}",ex);RefreshStates();}
    }
    private void RestoreSelectedClicked(object sender,RoutedEventArgs e){if(TweaksList.SelectedItem is TweakItem t)Restore(t);else Status("Selecione um ajuste para restaurar.");}
    private void ApplyAllClicked(object sender,RoutedEventArgs e)
    {
        if(_realMode&&!ConfirmRealChange("Aplicar todas as melhorias implementadas ao Windows?\n\nOs valores atuais serão salvos antes de qualquer alteração."))return;
        var failures=0;var restartChanged=false;
        foreach(var t in Tweaks.Where(t=>t.IsImplemented)){try{var original=_windowsStates.TryGetValue(t.Id,out var value)?value:_windowsDetector.Read(t);_backups.CaptureOnce(t,original);if(!_realMode)_simulationTouched.Add(t.Id);_store.Write(t,t.EnabledValue,RegistryValueKind.DWord);restartChanged|=t.RequiresRestart;_logs.Write($"{(_realMode?"WINDOWS":"SIMULAÇÃO")} | Aplicado em lote | {t.Name}");}catch(Exception ex){failures++;_logs.Write($"ERRO | Falha ao aplicar em lote | {t.Name} | {ex.Message}");}}
        RefreshStates();if(restartChanged)ShowRestartPanel();Status(failures==0?(_realMode?"Melhorias aplicadas ao Windows; não há garantia de ganho de FPS.":"Todas as melhorias foram ativadas na simulação."):$"Operação concluída com {failures} falha(s).");
    }
    private void RestoreAllClicked(object sender,RoutedEventArgs e)
    {
        if(_realMode&&!ConfirmRealChange("Restaurar no Windows todos os valores originais preservados pelo MeuFPS?"))return;
        var restartChanged=false;foreach(var t in Tweaks)restartChanged|=Restore(t,false)&&t.RequiresRestart;
        RefreshStates();if(restartChanged)ShowRestartPanel();Status(_realMode?"Valores originais restaurados no Windows.":"Configurações originais restauradas na simulação.");
    }
    private bool Restore(TweakItem t,bool refresh=true)
    {
        try
        {
            if(_realMode&&refresh&&!ConfirmRealChange($"Restaurar o valor original de '{t.Name}' no Windows?"))return false;
            var ok=_backups.Restore(t,_store);if(!_realMode)_simulationTouched.Remove(t.Id);
            _logs.Write($"{(_realMode?"WINDOWS":"SIMULAÇÃO")} | Restauração {(ok?"concluída":"sem backup")} | {t.Name}");
            if(refresh){RefreshStates();if(ok&&t.RequiresRestart)ShowRestartPanel();Status(ok?(_realMode?"Valor original restaurado no Windows.":"Exibindo novamente o estado real do Windows."):"Não existe backup para este ajuste.");}
            return ok;
        }
        catch(Exception ex){Fail($"Falha ao restaurar {t.Name}",ex);RefreshStates();return false;}
    }

    private void TweakInfoClicked(object sender,RoutedEventArgs e)
    {
        if(sender is not Button{Tag:TweakItem t})return;
        ShowInfo(t.Name,t.Effect,$"Registro: {t.Hive}\\{t.Path}\nValor: {t.ValueName} = {t.EnabledValue} ({RegistryValueKind.DWord})",t.RequiresRestart?"Requer reinicialização do Windows.":"Normalmente não requer reinicialização do Windows.");
    }
    private void AdvancedInfoClicked(object sender,RoutedEventArgs e)
    {
        if(sender is not Button{Tag:string id})return;
        if(id=="hypervisor")ShowInfo("Inicialização do hipervisor","O selo mostra o estado real desta sessão. Hyper-V, WSL2, Sandbox, VBS e outros recursos podem depender do hipervisor.","Fontes somente leitura: Win32_ComputerSystem e configuração BCD do Windows.\nUse o botão com escudo para consultar o próximo boot como administrador. A consulta não modifica o BCD.","A alteração do BCD permanece bloqueada nesta etapa por segurança.");
        else if(id=="vbs")ShowInfo("Segurança baseada em virtualização (VBS)","O VBS cria um ambiente isolado por hardware usado por recursos como Credential Guard e Integridade de Memória. Desabilitá-lo pode reduzir proteções e afetar recursos de virtualização.","Registro: LocalMachine\\SYSTEM\\CurrentControlSet\\Control\\DeviceGuard\nValor: EnableVirtualizationBasedSecurity = 1 ou 0 (DWord)\nPolíticas e bloqueio UEFI são respeitados.","Requer reinicialização. O estado original é preservado antes da primeira alteração.");
        else if(id=="credential-guard")ShowInfo("Credential Guard","Protege credenciais do Windows usando isolamento baseado em virtualização. Pode estar habilitado por padrão ou por política corporativa.","Registro: LocalMachine\\SYSTEM\\CurrentControlSet\\Control\\Lsa\nValor: LsaCfgFlags = 2 sem bloqueio UEFI; 0 desabilitado\nEstados com UEFI lock ou política ficam bloqueados no MeuFPS.","Requer VBS, Secure Boot compatível e reinicialização. Reduzir essa proteção não garante mais FPS.");
        else if(id=="memory-integrity")ShowInfo("Integridade de Memória","Também chamada HVCI, protege o código executado no kernel usando o hipervisor. Alguns drivers incompatíveis podem impedir sua ativação.","Registro: LocalMachine\\SYSTEM\\CurrentControlSet\\Control\\DeviceGuard\\Scenarios\\HypervisorEnforcedCodeIntegrity\nValor: Enabled = 1 ou 0 (DWord)\nEstados com UEFI lock ou política ficam bloqueados no MeuFPS.","Requer reinicialização. Desabilitar reduz proteção do kernel e não garante aumento de FPS.");
        else ShowInfo("Mitigações de segurança","A lista mostra cada política global retornada pelo Windows. 'Padrão do Windows' significa que não existe uma substituição global; o estado efetivo ainda pode variar por aplicativo.","Fonte somente leitura: Get-ProcessMitigation -System.\nNenhuma mitigação pode ser alterada por esta tela.","O MeuFPS não oferece um botão para desligar todas as mitigações.");
    }
    private void ShowInfo(string title,string description,string technical,string restart)=>InfoDialog.ShowDetails(title,description,technical,restart);

    private void OpenDeveloperProfileClicked(object sender, RoutedEventArgs e)=>DeveloperDialog.Open();
    private void DeveloperCopyFailed(string message)=>Status($"Não foi possível copiar: {message}");

    private void RefreshLogsClicked(object sender,RoutedEventArgs e){RefreshLogs();Status("Histórico de atividades atualizado.");}
    private void OpenClearLogsClicked(object sender,RoutedEventArgs e)=>ClearLogsDialog.Open(
        "Limpar histórico",
        "Confirmar limpeza?",
        "Todos os registros de atividade serão removidos desta máquina. Essa ação não altera ajustes do Windows, mas não pode ser desfeita.",
        "Limpar histórico");
    private void ConfirmClearLogsClicked(object? sender,EventArgs e)
    {
        try{_logs.Clear();Logs.Clear();Status("Histórico de atividades limpo.");}
        catch(Exception ex){Fail("Falha ao limpar o histórico",ex);}
    }
    private void RefreshLogs()
    {
        Logs.Clear();
        foreach(var line in _logs.ReadTailLines())
        {
            var parts=line.Split('|',StringSplitOptions.TrimEntries);var time="--:--:--";var category="INFO";var message=line;
            if(parts.Length>0&&DateTimeOffset.TryParse(parts[0],out var timestamp))time=timestamp.ToLocalTime().ToString("HH:mm:ss");
            if(parts.Length>1)category=parts[1];if(parts.Length>2)message=string.Join(" • ",parts.Skip(2));
            var accent=category.Contains("ERRO",StringComparison.OrdinalIgnoreCase)?"#E28C7A":category.Contains("SIMULAÇÃO",StringComparison.OrdinalIgnoreCase)?"#63B79A":"#79AFC2";
            Logs.Add(new(time,category,message,accent));
        }
        if(IsLoaded)FadeIn(LogsList,180);
    }

    private async void ScanAllCleanupClicked(object sender, RoutedEventArgs e)
    {
        ScanAllCleanupButton.IsEnabled = false;
        try
        {
            foreach (var item in CleanupItems.Where(item => !item.IsActionOnly))
                await ScanCleanupItemAsync(item);
            CleanupUpdatedText.Text = $"Análise concluída às {DateTime.Now:HH:mm:ss} • nenhuma exclusão realizada";
            Status("Análise de limpeza concluída; revise cada categoria antes de executar.");
        }
        finally { ScanAllCleanupButton.IsEnabled = true; }
    }

    private async void ScanCleanupClicked(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: CleanupItem item }) await ScanCleanupItemAsync(item);
    }

    private async Task ScanCleanupItemAsync(CleanupItem item)
    {
        if (item.IsBusy || item.IsActionOnly) return;
        item.IsBusy = true;
        item.State = "Analisando…";
        try
        {
            var result = CleanupService.RequiresElevationForScan(item.Kind)
                ? await _elevatedCleanup.ScanAsync(item.Kind)
                : await Task.Run(() => _cleanupService.Scan(item.Kind));
            item.ScannedBytes = result.Bytes;
            item.ScannedFiles = result.Files;
            item.SizeText = result.DisplayText ?? (result.Files == 0 ? "Nada encontrado" : $"{FormatBytes(result.Bytes)} • {result.Files:N0} arquivo(s)");
            item.State = result.Detail + (result.Skipped > 0 ? $" {result.Skipped:N0} item(ns) inacessível(is)." : "");
            item.HasScan = true;
        }
        catch (OperationCanceledException)
        {
            item.State = "Análise cancelada; nenhuma alteração foi realizada.";
            item.SizeText = "Cancelado";
        }
        catch (Exception ex)
        {
            item.State = $"Falha na análise: {ex.Message}";
            item.SizeText = "Falha";
        }
        finally { item.IsBusy = false; }
    }

    private async void RunCleanupClicked(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: CleanupItem item } || item.IsBusy) return;
        if (item.Kind is CleanupKind.WindowsStorageSettings or CleanupKind.DefenderHistory)
        {
            OpenCleanupSystemTool(item.Kind);
            return;
        }
        if (!item.IsActionOnly && !item.HasScan) await ScanCleanupItemAsync(item);
        var scope = item.IsActionOnly ? item.Description : $"{item.SizeText}\n\n{item.Description}";
        if (MessageBox.Show(
            $"Executar '{item.Title}'?\n\n{scope}\n\nArquivos removidos não poderão ser restaurados pelo MeuFPS.",
            "MeuFPS — Confirmar limpeza",
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning) != MessageBoxResult.Yes) return;

        item.IsBusy = true;
        item.State = item.RequiresAdministrator ? "Aguardando autorização de administrador…" : "Limpando…";
        try
        {
            CleanupExecutionResult result;
            if (item.Kind == CleanupKind.MeuFpsLogs)
            {
                _logs.Clear();
                Logs.Clear();
                result = new(item.ScannedBytes, item.ScannedFiles, 0, 0, "Histórico local do MeuFPS limpo.");
            }
            else if (item.RequiresAdministrator)
                result = await _elevatedCleanup.ExecuteAsync(item.Kind);
            else
                result = await Task.Run(() => _cleanupService.Execute(item.Kind));

            item.State = $"{result.Message} {result.DeletedFiles:N0} removido(s), {result.Skipped:N0} ignorado(s).";
            item.SizeText = result.FreedBytes > 0 ? $"{FormatBytes(result.FreedBytes)} liberados" : result.Message;
            _logs.Write($"LIMPEZA | {item.Title} | {result.Message} • {result.DeletedFiles} removido(s) • {result.Skipped} ignorado(s) • {result.Failures} falha(s)");
            RefreshLogs();
            Status(result.Failures == 0 ? $"{item.Title}: operação concluída." : $"{item.Title}: concluído com {result.Failures} falha(s).");
            item.HasScan = false;
        }
        catch (OperationCanceledException) { item.State = "Operação cancelada; nenhuma nova ação foi executada."; Status("Limpeza cancelada."); }
        catch (Exception ex) { item.State = $"Falha: {ex.Message}"; Fail($"Falha na limpeza de {item.Title}", ex); }
        finally { item.IsBusy = false; }
    }

    private void ChooseGameGpuExecutableClicked(object sender, RoutedEventArgs e)
    {
        var picker = new OpenFileDialog
        {
            Title = "Selecionar o executável do jogo",
            Filter = "Executáveis (*.exe)|*.exe",
            CheckFileExists = true,
            ValidateNames = true
        };
        if (picker.ShowDialog(this) != true) return;

        if (!string.Equals(Path.GetExtension(picker.FileName), ".exe", StringComparison.OrdinalIgnoreCase))
        {
            GameGpuFeedback.Text = "Selecione um arquivo com extensão .exe.";
            GameGpuFeedback.Visibility = Visibility.Visible;
            return;
        }

        _analysisGame = picker.FileName;
        GameGpuExecutableText.Text = $"Executável selecionado: {picker.FileName}";
        GameGpuExecutableText.Visibility = Visibility.Visible;
        GameGpuInstructions.Visibility = Visibility.Visible;
        OpenGameGraphicsButton.Visibility = Visibility.Visible;
        GameGpuFeedback.Visibility = Visibility.Collapsed;
        OpenGameGraphicsButton.Focus();
    }

    private void OpenGameGraphicsClicked(object sender, RoutedEventArgs e)
    {
        try
        {
            using var settings = Process.Start(new ProcessStartInfo("ms-settings:display-advancedgraphics") { UseShellExecute = true });
            GameGpuFeedback.Visibility = Visibility.Collapsed;
            Status("Solicitada a abertura de Gráficos. A preferência é salva por você no Windows.");
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or NotSupportedException)
        {
            GameGpuFeedback.Text = "Não foi possível abrir Gráficos. Siga o caminho manual acima nas Configurações do Windows.";
            GameGpuFeedback.Visibility = Visibility.Visible;
            GameGpuFeedback.BringIntoView();
        }
    }

    private void OpenCleanupSystemTool(CleanupKind kind)
    {
        try
        {
            var uri = kind == CleanupKind.WindowsStorageSettings ? "ms-settings:storagesense" : "windowsdefender:";
            Process.Start(new ProcessStartInfo(uri) { UseShellExecute = true });
            Status(kind == CleanupKind.WindowsStorageSettings ? "Configurações de armazenamento abertas." : "Segurança do Windows aberta.");
        }
        catch (Exception ex) { Fail("Não foi possível abrir a ferramenta do Windows", ex); }
    }

    private async Task RefreshStorageAsync(bool showFeedback = true)
    {
        if (_refreshingStorage) return;
        _refreshingStorage = true;
        _storageValid = false;
        if (RefreshStorageButton is not null) RefreshStorageButton.IsEnabled = false;
        try
        {
            var drives = await Task.Run(_storageDrives.Read);
            _storageValid = true;
            StorageDrives.Clear();
            foreach (var drive in drives) StorageDrives.Add(drive);
            var total = drives.Sum(drive => drive.TotalBytes);
            var free = drives.Sum(drive => drive.FreeBytes);
            StorageSummaryText.Text = drives.Count == 0
                ? "Nenhuma unidade pronta foi encontrada."
                : $"{drives.Count} unidade(s) • {FormatBytes(free)} livres de {FormatBytes(total)}";
            StorageUpdatedText.Text = $"Atualizado às {DateTime.Now:HH:mm:ss}";
            if (showFeedback) Status("Capacidade das unidades atualizada • somente leitura");
        }
        catch (Exception ex)
        {
            StorageSummaryText.Text = "Não foi possível consultar as unidades.";
            if (showFeedback) Status($"Falha ao atualizar armazenamento: {ex.Message}");
        }
        finally
        {
            _refreshingStorage = false;
            if (RefreshStorageButton is not null) RefreshStorageButton.IsEnabled = true;
        }
    }

    private void MonitoringAccordionClicked(object sender, RoutedEventArgs e) => SetRightRailSection(showStorage: false);
    private async void StorageAccordionClicked(object sender, RoutedEventArgs e)
    {
        SetRightRailSection(showStorage: true);
        await RefreshStorageAsync(false);
    }
    private async void RefreshStorageClicked(object sender, RoutedEventArgs e) => await RefreshStorageAsync();

    private void SetRightRailSection(bool showStorage)
    {
        TelemetryPanel.Visibility = showStorage ? Visibility.Collapsed : Visibility.Visible;
        StoragePanel.Visibility = showStorage ? Visibility.Visible : Visibility.Collapsed;
        MonitoringAccordionButton.Opacity = showStorage ? 0.9 : 1;
        StorageAccordionButton.Opacity = showStorage ? 1 : 0.9;
        MonitoringAccordionChevron.Kind = showStorage ? "ChevronDown" : "ChevronUp";
        StorageAccordionChevron.Kind = showStorage ? "ChevronUp" : "ChevronDown";
        FadeIn(showStorage ? StoragePanel : TelemetryPanel, 220);
    }

    private bool ActiveWindow => _monitoring && IsVisible && WindowState != WindowState.Minimized;

    private void ScheduleMonitoring(bool periodic = false)
    {
        if (!_monitoring) return;
        if (ActiveWindow && MainTabs.SelectedIndex == 1 && !_advancedRequested)
        {
            _advancedRequested = true;
            _ = RefreshAdvancedAsync(false);
        }

        if (!ActiveWindow || _samplingPaused) _analysisCancel?.Cancel();
        if (_analysisCancel != null) UpdateObservation();
        var next = MonitoringDemand.For(ActiveWindow && !_samplingPaused, (TelemetryPanel.IsVisible && !_turbo.Light) || _analysis != null,
            MainTabs.SelectedItem == ProcessesTab && RunningPanel.IsVisible, SelectedProcessesList.IsVisible && SelectedProcesses.Count > 0);
        var due = periodic ? next : next.ChangesSince(_demand);
        _demand = next;
        _monitorTimer.IsEnabled = next.Sensors || next.Processes || _capture != null;
        if (_capture != null && ActiveWindow && PerformanceTab.IsSelected) UpdateLive();
        if ((due.Sensors || periodic && _capture != null) && !_readingSensors) _ = SampleSensorsAsync();
        if ((due.Processes || ActiveWindow && !_samplingPaused && _analysis?.NeedsProcesses == true) && !_refreshingProcesses) _processRead = RefreshProcessesAsync();
    }

    private async Task SampleSensorsAsync()
    {
        _readingSensors = true;
        try
        {
            var analysis = _analysis;
            var capture = _capture;
            var at = capture?.Seconds ?? 0;
            var collectGraphics = analysis?.NeedsGraphics == true || capture?.NeedsGraphics == true;
            var (sample, pressure, adapters) = await Task.Run(() =>
            {
                var telemetry = _hardwareTelemetry.Read();
                if (capture != null && telemetry.CpuTemperatureCelsius == null)
                    telemetry = telemetry with { CpuTemperatureCelsius = capture.ReadTemperature() };
                return (telemetry, analysis == null ? default : AnalysisNative.Memory(),
                    collectGraphics ? GraphicsSensors.Read() : null);
            });
            if (capture != null && capture == _capture)
            {
                var point = capture.Sample(at, sample, adapters);
                if (ActiveWindow && LivePane.IsVisible) LiveHardware.Text = Sensors(point);
            }
            if (analysis != null && analysis == _analysis)
            {
                analysis.Add(sample, pressure);
                if (adapters != null) analysis.AddGraphics(adapters);
            }
            if (ActiveWindow && TelemetryPanel.IsVisible) UpdateTelemetry(sample);
        }
        catch (Exception ex) { Fail("Falha na leitura de sensores", ex); }
        finally { _readingSensors = false; }
    }

    private async Task RefreshProcessesAsync(bool showFeedback = false)
    {
        if (_refreshingProcesses) return;
        _refreshingProcesses = true;
        try
        {
            var analysis = _analysis;
            var showMetadata = MainTabs?.SelectedIndex == 2 && RunningPanel.IsVisible;
            var liveMetadata = showMetadata
                ? _processSnapshot.Where(process => process.ExecutablePath is not null && process.Metadata is not null)
                    .GroupBy(process => process.ExecutablePath!, StringComparer.OrdinalIgnoreCase)
                    .ToDictionary(group => group.Key, group => group.First().Metadata!, StringComparer.OrdinalIgnoreCase)
                : null;
            var result = await Task.Run(() =>
            {
                var processes = _processMonitor.Read();
                if (liveMetadata is not null)
                    _processMetadata.Enrich(processes.Processes.OrderByDescending(process => process.HasMainWindow), liveMetadata);
                return processes;
            });
            if (!ActiveWindow && !_samplingPaused) return;
            if (analysis != null && analysis == _analysis)
            {
                analysis.Add(result);
                if (!_demand.Processes && !showFeedback && !_samplingPaused) return;
            }
            var previous = _processSnapshot.ToDictionary(process => process.Identity);
            _processSnapshot = result.Processes.Select(sample =>
                previous.TryGetValue(sample.Identity, out var existing) && existing.UpdateFrom(sample) ? existing : sample).ToArray();
            ProcessesCountText.Text = result.Processes.Count.ToString("N0");
            ProcessesCpuText.Text = $"{result.TotalCpuPercent:0.0}%";
            ProcessesMemoryText.Text = FormatBytes(result.TotalMemoryBytes);
            ProcessesUpdatedText.Text = $"{DateTime.Now:HH:mm:ss} • ao vivo";
            RenderProcesses();
            if (showFeedback) Status("Lista de processos atualizada • somente leitura");
        }
        catch (Exception ex)
        {
            ProcessesUpdatedText.Text = "Falha na leitura";
            if (showFeedback) Status($"Falha ao atualizar processos: {ex.Message}");
        }
        finally { _refreshingProcesses = false; }
    }

    private void UpdateTelemetry(HardwareTelemetry telemetry)
    {
        AddSample(_cpuHistory, telemetry.CpuPercent);
        AddSample(_gpuHistory, telemetry.GpuPercent);
        AddSample(_memoryHistory, telemetry.MemoryPercent);
        AddSample(_temperatureHistory, telemetry.GpuTemperatureCelsius);

        CpuUsageValueText.Text = $"{telemetry.CpuPercent:0}%";
        GpuUsageValueText.Text = telemetry.GpuPercent is double gpu ? $"{gpu:0}%" : "N/D";
        MemoryUsageValueText.Text = $"{telemetry.MemoryPercent:0}%";
        TemperatureValueText.Text = telemetry.GpuTemperatureCelsius is double temperature ? $"{temperature:0} °C" : "N/D";
        CpuTemperatureHintText.Text = telemetry.CpuTemperatureCelsius is double cpuTemperature
            ? $"CPU: {cpuTemperature:0} °C"
            : "CPU: sensor não disponível";

        QueueChartRedraw();
    }

    private void TelemetryChartSizeChanged(object sender, SizeChangedEventArgs e) =>
        QueueChartRedraw();

    private void QueueChartRedraw()
    {
        if (_chartPending || !ActiveWindow || !TelemetryPanel.IsVisible) return;
        _chartPending = true;
        Dispatcher.BeginInvoke(RedrawTelemetryCharts, DispatcherPriority.Loaded);
    }

    private void RedrawTelemetryCharts()
    {
        _chartPending = false;
        if (!ActiveWindow || !TelemetryPanel.IsVisible) return;
        DrawChart(CpuUsageChart, _cpuHistory, 100);
        DrawChart(GpuUsageChart, _gpuHistory, 100);
        DrawChart(MemoryUsageChart, _memoryHistory, 100);
        DrawChart(TemperatureChart, _temperatureHistory, 100);
    }

    private static void AddSample(Queue<double?> history, double? value)
    {
        history.Enqueue(value);
        while (history.Count > 60) history.Dequeue();
    }

    private static void DrawChart(System.Windows.Shapes.Polyline chart, IEnumerable<double?> values, double maximum)
    {
        var data = values.ToArray();
        chart.Points.Clear();
        if (data.Length == 0 || chart.Parent is not FrameworkElement surface) return;
        var width = Math.Max(1, surface.ActualWidth - 2);
        var height = Math.Max(1, surface.ActualHeight - 2);
        for (var index = 0; index < data.Length; index++)
        {
            if (data[index] is not double value) continue;
            var x = data.Length == 1 ? width : index * width / (data.Length - 1);
            var y = height - Math.Clamp(value / maximum, 0, 1) * height;
            chart.Points.Add(new Point(x + 1, y + 1));
        }
    }

    private void RenderProcesses()
    {
        if (ProcessTableCountsText is null || ProcessesList is null) return;
        _renderingProcesses = true;
        try
        {
            _processSelection.Reconcile(_processSnapshot);
            if (MainTabs?.SelectedItem != ProcessesTab || StartupMode.IsChecked == true)
            {
                UpdateProcessSelectionUi();
                return;
            }

            var search = ProcessSearchBox.Text.Trim();
            var filter = (ProcessFilterCombo.SelectedItem as ComboBoxItem)?.Tag as string ?? "all";
            var sort = (ProcessSortCombo.SelectedItem as ComboBoxItem)?.Tag as string ?? "cpu";
            var matches = ProcessTable.Filter(_processSnapshot, search, filter, sort);
            var eligible = _processSnapshot.Count(process => process.CanTerminate);
            ProcessTableCountsText.Text = $"{_processSnapshot.Count:N0} no total · {eligible:N0} podem fechar após revisão · {_processSnapshot.Count - eligible:N0} somente leitura" +
                (matches.Count == _processSnapshot.Count ? "" : $" · {matches.Count:N0} no filtro");
            ProcessesEmptyText.Visibility = matches.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

            var (rows, visible) = ProcessTable.ProjectRows(matches, _processSections);
            _visibleProcesses = visible;
            UpdateProcessRows(rows);
            UpdateProcessSelectionUi();
        }
        finally { _renderingProcesses = false; }
    }

    private void UpdateProcessRows(IReadOnlyList<object> rows)
    {
        var viewport = FindVisualChild<ScrollContentPresenter>(ProcessesList);
        var viewer = FindVisualChild<ScrollViewer>(ProcessesList);
        object? anchor = null;
        var anchorY = 0d;
        var anchorIndex = -1;
        if (viewer?.VerticalOffset > 0 && viewport?.InputHitTest(new Point(12, 1)) is DependencyObject hit &&
            ItemsControl.ContainerFromElement(ProcessesList, hit) is ListViewItem item)
        {
            anchor = item.DataContext;
            anchorIndex = ProcessRows.IndexOf(anchor);
            anchorY = item.TranslatePoint(new Point(), viewport).Y;
        }

        var wanted = rows.ToHashSet();
        for (var i = ProcessRows.Count - 1; i >= 0; i--)
            if (!wanted.Contains(ProcessRows[i])) ProcessRows.RemoveAt(i);
        for (var i = 0; i < rows.Count; i++)
        {
            if (i < ProcessRows.Count && ReferenceEquals(ProcessRows[i], rows[i])) continue;
            var oldIndex = ProcessRows.IndexOf(rows[i]);
            if (oldIndex < 0) ProcessRows.Insert(i, rows[i]);
            else ProcessRows.Move(oldIndex, i);
        }

        if (anchor is not null && wanted.Contains(anchor) && anchorIndex != ProcessRows.IndexOf(anchor) && viewport is not null && viewer is not null)
            Dispatcher.BeginInvoke(() =>
            {
                if (!ProcessesList.IsVisible || !ProcessRows.Contains(anchor)) return;
                ProcessesList.ScrollIntoView(anchor);
                ProcessesList.UpdateLayout();
                if (ProcessesList.ItemContainerGenerator.ContainerFromItem(anchor) is ListViewItem row)
                    viewer.ScrollToVerticalOffset(viewer.VerticalOffset + row.TranslatePoint(new Point(), viewport).Y - anchorY);
            }, DispatcherPriority.Loaded);
    }

    private void ProcessesListSizeChanged(object sender, SizeChangedEventArgs e)
    {
        var compact = e.NewSize.Width < 590;
        ProcessesList.Tag = compact ? "Compact" : "Wide";
        ProcessStatusColumn.Width = compact ? new GridLength(0) : (GridLength)ProcessesList.FindResource("ProcessStatusWidth");
        ProcessStatusHeader.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
    }

    private void ProcessSectionClicked(object sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: ProcessSection section })
        {
            section.Toggle();
            RenderProcesses();
        }
    }

    private void ProcessReasonClicked(object sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: ProcessSnapshot process })
            ShowInfo(process.DisplayName, process.SafetyReason, $"{process.PidText} · {process.SafetyLabel}", "");
    }

    private static string FormatBytes(long bytes) => bytes >= 1024L * 1024 * 1024
        ? $"{bytes / 1024d / 1024 / 1024:0.00} GB"
        : $"{bytes / 1024d / 1024:0.0} MB";

    private void ProcessSearchChanged(object sender, TextChangedEventArgs e) => RenderProcesses();
    private void ProcessSortChanged(object sender, SelectionChangedEventArgs e) => RenderProcesses();
    private async void RefreshProcessesClicked(object sender, RoutedEventArgs e)
    {
        if (_samplingPaused || _refreshingProcesses) return;
        _processRead = RefreshProcessesAsync(true);
        await _processRead;
    }
    private void ProcessSelectionChanged(object sender, RoutedEventArgs e)
    {
        if (_renderingProcesses || _preparingProcesses || sender is not CheckBox { DataContext: ProcessSnapshot process } checkBox)
            return;
        _processSelection.Set(process, checkBox.IsChecked == true);
        RenderProcesses();
    }

    private void SelectAllProcessesChanged(object sender, RoutedEventArgs e)
    {
        if (_updatingSelectAll || _preparingProcesses) return;
        _processSelection.ToggleVisible(_visibleProcesses);
        RenderProcesses();
    }

    private void UpdateProcessSelectionUi()
    {
        if (SelectionCountText is null || PrepareProcessesButton is null || SaveProcessProfileButton is null) return;
        var selected = _processSnapshot.Where(_processSelection.Contains).ToArray();
        var visibleSelected = _visibleProcesses.Count(_processSelection.Contains);
        var eligibleVisible = _visibleProcesses.Count(process => process.CanTerminate);
        var missingCpu = selected.Any(process => !process.CpuAvailable);
        var missingRam = selected.Any(process => !process.MemoryAvailable);
        var cpu = selected.Any(process => process.CpuAvailable)
            ? $"{selected.Sum(process => process.CpuPercent):0.0}%{(missingCpu ? " (parcial)" : "")}" : "N/D";
        var ram = selected.Any(process => process.MemoryAvailable)
            ? $"{FormatBytes(selected.Sum(process => process.MemoryBytes))}{(missingRam ? " (parcial)" : "")}" : "N/D";

        SelectionCountText.Text = selected.Length == 0 ? "Nenhum processo selecionado"
            : $"{selected.Length:N0} selecionado(s) · CPU atual {cpu} · RAM atual {ram}" +
              (selected.Length > visibleSelected ? $" · {selected.Length - visibleSelected:N0} fora da lista visível" : "");
        PrepareProcessesButton.IsEnabled = selected.Length > 0 && !_preparingProcesses;
        SaveProcessProfileButton.IsEnabled = !_preparingProcesses;
        _updatingSelectAll = true;
        SelectAllProcessesToggle.IsEnabled = eligibleVisible > 0 && !_preparingProcesses;
        SelectAllProcessesToggle.IsChecked = visibleSelected == 0 ? false : visibleSelected == eligibleVisible ? true : null;
        _updatingSelectAll = false;

        var current = selected.ToHashSet();
        for (var i = SelectedProcesses.Count - 1; i >= 0; i--)
            if (!current.Contains(SelectedProcesses[i])) SelectedProcesses.RemoveAt(i);
        foreach (var process in selected)
            if (!SelectedProcesses.Contains(process)) SelectedProcesses.Add(process);
        SelectedProcessesEmptyText.Visibility = selected.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        RightProcessesSubtitleText.Text = selected.Length == 0 ? "nenhum selecionado" : $"{selected.Length:N0} selecionado(s)";
    }

    private async void SuggestProcessesClicked(object sender, RoutedEventArgs e)
    {
        if (_preparingProcesses || _turboBusy) return;
        var candidates = AutomaticProcessCandidateSelector.Select(_processSnapshot);
        if (candidates.Count == 0)
        {
            PreparationReportText.Text = "Nenhum candidato elegível com consumo relevante foi encontrado.";
            return;
        }
        if (await ConfirmProcessReviewAsync("Revisar sugestões", "O consumo atual serve apenas para ordenar sugestões.\n\n" +
            FormatProcessTargets(candidates), "Adicionar à seleção"))
            AddReviewedProcesses(candidates);
    }

    private async void ReviewProcessProfileClicked(object sender, RoutedEventArgs e)
    {
        if (_preparingProcesses || _turboBusy) return;
        var review = ProcessProfileMatching.Review(_processProfile.Load(), _processSnapshot);
        var ambiguous = review.AmbiguousNames.Count == 0 ? "" :
            "\nSelecione manualmente os executáveis destes nomes ambíguos e salve o perfil:\n" + string.Join(", ", review.AmbiguousNames) + "\n";
        if (review.Candidates.Count == 0)
        {
            ShowInfo("Perfil de preparação", "Nenhum processo elegível corresponde ao perfil nesta sessão." + ambiguous, "", "");
            return;
        }
        if (await ConfirmProcessReviewAsync("Revisar perfil", FormatProcessTargets(review.Candidates) + "\n" + ambiguous, "Adicionar à seleção"))
            AddReviewedProcesses(review.Candidates);
    }

    private async void SaveProcessProfileClicked(object sender, RoutedEventArgs e)
    {
        if (_preparingProcesses || _turboBusy) return;
        var selected = _processSnapshot.Where(_processSelection.Contains).ToArray();
        var names = selected.Select(process => process.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var paths = selected.Select(process => process.ExecutablePath).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        var message = paths.Length == 0 ? "Limpar os caminhos gravados no perfil de preparação?"
            : "Substituir os caminhos gravados no perfil pela seleção atual?\n\n" + string.Join("\n", paths);
        if (!await ConfirmProcessReviewAsync("Salvar perfil", message, "Salvar perfil")) return;
        try
        {
            var previous = _processProfile.Load();
            _processProfile.Save(new(paths, previous.LegacyNames.Where(name => !names.Contains(name)).ToArray()));
            PreparationReportText.Text = "Perfil salvo. Revise o perfil quando quiser recuperar a seleção.";
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            Fail("Falha ao salvar o perfil de processos", error);
        }
    }

    private void AddReviewedProcesses(IEnumerable<ProcessSnapshot> reviewed)
    {
        var snapshots = reviewed.ToDictionary(process => process.Identity);
        foreach (var process in _processSnapshot)
            if (snapshots.TryGetValue(process.Identity, out var original) &&
                ProcessTerminationService.ValidateTarget(original, process, attentionConfirmed: true) is null)
                _processSelection.Set(process, true);
        RenderProcesses();
    }

    private static string FormatProcessTargets(IEnumerable<ProcessSnapshot> processes) =>
        string.Join("\n", processes.Select(process => $"{process.DisplayName} ({process.PidText}) · {process.ExecutablePath}"));

    private async Task<bool> ConfirmProcessReviewAsync(string title, string message, string action, bool dangerous = false, string section = "PROCESSOS")
    {
        if (ProcessReviewDialog.IsVisible) return false;
        var focus = System.Windows.Input.Keyboard.FocusedElement;
        var result = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        void Confirm(object? sender, EventArgs e) => result.TrySetResult(true);
        void Cancel(object? sender, EventArgs e) => result.TrySetResult(false);
        ProcessReviewDialog.Confirmed += Confirm;
        ProcessReviewDialog.Cancelled += Cancel;
        try
        {
            ProcessReviewDialog.Open(section, title, message, action, scrollMessage: true, dangerous: dangerous);
            return await result.Task;
        }
        finally
        {
            ProcessReviewDialog.Confirmed -= Confirm;
            ProcessReviewDialog.Cancelled -= Cancel;
            if (focus is not null) System.Windows.Input.Keyboard.Focus(focus);
        }
    }

    private async void PrepareForGamingClicked(object sender, RoutedEventArgs e)
    {
        if (_preparingProcesses || _turboBusy) return;
        var selected = _processSnapshot.Where(_processSelection.Contains).ToArray();
        if (selected.Length == 0) return;

        _preparingProcesses = true;
        UpdateProcessSelectionUi();
        try
        {
            var mode = _realMode ? "Salve o trabalho aberto. O MeuFPS tentará o fechamento normal primeiro."
                : "Simulação. As ações desta revisão não serão executadas no Windows.";
            if (!await ConfirmProcessReviewAsync("Revisar encerramento", $"{mode}\n\n{FormatProcessTargets(selected)}",
                _realMode ? "Solicitar fechamento" : "Simular fechamento", dangerous: _realMode))
                return;

            var attention = selected.Where(process => process.Safety.Level == ProcessSafetyLevel.Attention).ToArray();
            if (attention.Length > 0 &&
                !await ConfirmProcessReviewAsync("Confirmação adicional",
                    string.Join("\n\n", attention.Select(process =>
                        $"{process.DisplayName} ({process.PidText}) · {process.ExecutablePath}\n{process.SafetyReason}")),
                    "Confirmar estes processos", dangerous: _realMode))
                return;
            var attentionConfirmed = attention.Select(process => process.Identity).ToHashSet();

            _samplingPaused = true;
            ScheduleMonitoring();
            await _processRead;
            PrepareProcessesButtonText.Text = _realMode ? "Fechando…" : "Simulando…";
            long? beforeTelemetry = _realMode ? HardwareTelemetryService.ReadAvailableMemory() : null;
            var beforeCount = _processSnapshot.Count;
            var results = new List<ProcessTerminationResult>();
            foreach (var process in selected)
                results.Add(await _processTerminator.CloseAsync(process, force: false, simulate: !_realMode,
                    attentionConfirmed: attentionConfirmed.Contains(process.Identity)));

            var pendingForce = results.Where(result => result.RequiresForce).Select(result => result.Pid).ToHashSet();
            if (_realMode && pendingForce.Count > 0)
            {
                var pending = selected.Where(process => pendingForce.Contains(process.Pid)).ToArray();
                if (await ConfirmProcessReviewAsync("Encerramento forçado",
                    "Os aplicativos abaixo não fecharam normalmente. Forçar o encerramento pode causar perda de dados.\n\n" +
                    FormatProcessTargets(pending), "Forçar encerramento", dangerous: true))
                {
                    foreach (var snapshot in pending)
                    {
                        results.RemoveAll(result => result.Pid == snapshot.Pid);
                        results.Add(await _processTerminator.CloseAsync(snapshot, force: true, simulate: false,
                            attentionConfirmed: attentionConfirmed.Contains(snapshot.Identity)));
                    }
                }
            }

            foreach (var result in results)
            {
                _logs.Write($"{(_realMode ? "PROCESSO" : "SIMULAÇÃO")} | {(result.Success ? "Concluído" : "Não encerrado")} | {result.Name} (PID {result.Pid}) • {result.Message}");
                if (_realMode && result.Success && result.CanReopen && !string.IsNullOrWhiteSpace(result.ExecutablePath))
                    _reopenPaths.Add(result.ExecutablePath);
            }

            var completed = results.Count(result => result.Success);
            if (_realMode && beforeTelemetry is not null)
            {
                await Task.Delay(1200);
                await RefreshProcessesAsync();
                var afterTelemetry = HardwareTelemetryService.ReadAvailableMemory();
                var memoryDelta = afterTelemetry - beforeTelemetry.Value;
                PreparationReportText.Text = $"{completed}/{selected.Length} encerrado(s) · variação observada na memória disponível {FormatSignedBytes(memoryDelta)} · processos {beforeCount:N0} → {_processSnapshot.Count:N0}.";
                Status(completed > 0 ? "Preparação concluída." : "Nenhum aplicativo foi encerrado.");
            }
            else
            {
                PreparationReportText.Text = $"Simulação concluída para {completed}/{selected.Length} processo(s). Nenhum processo do Windows foi encerrado.";
                Status(PreparationReportText.Text);
            }
            ReopenAppsButton.IsEnabled = _reopenPaths.Count > 0;
            RefreshLogs();
        }
        catch (Exception ex) { Fail("Falha ao preparar o computador para jogar", ex); }
        finally
        {
            _samplingPaused = false;
            _preparingProcesses = false;
            PrepareProcessesButtonText.Text = "Preparar para jogar";
            UpdateProcessSelectionUi();
            ScheduleMonitoring();
        }
    }

    private void ReopenAppsClicked(object sender, RoutedEventArgs e)
    {
        var paths = _reopenPaths.Where(File.Exists).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        if (paths.Length == 0) { Status("Não existem aplicativos encerrados pelo MeuFPS para reabrir."); return; }
        if (!_realMode) { Status("Ative o modo real para reabrir aplicativos."); return; }
        if (MessageBox.Show($"Reabrir {paths.Length} aplicativo(s) encerrado(s) pelo MeuFPS?", "MeuFPS — Reabrir aplicativos", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        var failures = 0;
        foreach (var path in paths)
        {
            try { Process.Start(new ProcessStartInfo(path) { UseShellExecute = true }); _reopenPaths.RemoveAll(saved => saved.Equals(path, StringComparison.OrdinalIgnoreCase)); }
            catch (Exception ex) { failures++; _logs.Write($"ERRO | Falha ao reabrir aplicativo | {Path.GetFileName(path)} • {ex.Message}"); }
        }
        ReopenAppsButton.IsEnabled = _reopenPaths.Count > 0;
        Status(failures == 0 ? "Aplicativos reabertos." : $"Reabertura concluída com {failures} falha(s).");
        RefreshLogs();
    }

    private static string FormatSignedBytes(long bytes)
    {
        var sign = bytes > 0 ? "+" : bytes < 0 ? "−" : "";
        return $"{sign}{FormatBytes(Math.Abs(bytes))}";
    }
    private void WindowPreviewMouseDown(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (!ProcessSearchBox.IsKeyboardFocusWithin) return;
        if (e.OriginalSource is DependencyObject source && (ReferenceEquals(source, ProcessSearchBox) || ProcessSearchBox.IsAncestorOf(source))) return;
        System.Windows.Input.Keyboard.ClearFocus();
    }

    private void WindowPreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == System.Windows.Input.Key.Escape && DeveloperDialog.Visibility == Visibility.Visible)
        {
            DeveloperDialog.Close();
            e.Handled = true;
        }
    }

    private void SmoothScrollPreviewMouseWheel(object sender,System.Windows.Input.MouseWheelEventArgs e)
    {
        if(sender is not DependencyObject root||FindVisualChild<ScrollViewer>(root) is not { } viewer||viewer.ScrollableHeight<=0)return;
        var current=viewer.VerticalOffset;
        var previous=_smoothScrollTargets.TryGetValue(viewer,out var stored)&&Math.Abs(stored-current)<240?stored:current;
        var target=Math.Clamp(previous-(e.Delta/120d*105d),0,viewer.ScrollableHeight);
        if (target == current && target == previous && WorkspaceScroll.ScrollableHeight > 0)
        {
            WorkspaceScroll.ScrollToVerticalOffset(WorkspaceScroll.VerticalOffset - e.Delta / 120d * 105d);
            e.Handled = true;
            return;
        }
        _smoothScrollTargets[viewer]=target;
        if(!SystemParameters.ClientAreaAnimation){viewer.ScrollToVerticalOffset(target);e.Handled=true;return;}
        viewer.BeginAnimation(AnimatedVerticalOffsetProperty,new DoubleAnimation(current,target,TimeSpan.FromMilliseconds(280)){EasingFunction=new CubicEase{EasingMode=EasingMode.EaseOut}},HandoffBehavior.SnapshotAndReplace);
        e.Handled=true;
    }
    private static T? FindVisualChild<T>(DependencyObject parent) where T:DependencyObject
    {
        for(var i=0;i<VisualTreeHelper.GetChildrenCount(parent);i++){var child=VisualTreeHelper.GetChild(parent,i);if(child is T match)return match;var nested=FindVisualChild<T>(child);if(nested is not null)return nested;}
        return null;
    }

    private bool ConfirmRealChange(string message)=>MessageBox.Show(message+"\n\nO MeuFPS não promete aumento de FPS sem medição.","MeuFPS — Confirmar alteração real",MessageBoxButton.YesNo,MessageBoxImage.Warning)==MessageBoxResult.Yes;
    private void ShowRestartPanel()
    {
        RestartPanel.Visibility=Visibility.Visible;
        RestartTitle.Text=_realMode?"Reinicialização recomendada":"Reinicialização simulada";
        RestartDescription.Text=_realMode?"Salve seu trabalho antes de reiniciar o Windows.":"Demonstração visual: o computador não será reiniciado.";
        PendingText.Text=_realMode?"● Reinicialização pendente":"● Reinicialização simulada pendente";
    }
    private void RestartLaterClicked(object sender,RoutedEventArgs e){RestartPanel.Visibility=Visibility.Collapsed;Status("Reinicialização adiada. Você pode fechar o aplicativo.");}
    private void RestartNowClicked(object sender,RoutedEventArgs e)
    {
        if(!_realMode){MessageBox.Show("Modo de simulação ativo: o computador não será reiniciado e nenhuma configuração real foi alterada.","MeuFPS — Simulação",MessageBoxButton.OK,MessageBoxImage.Information);RestartPanel.Visibility=Visibility.Collapsed;PendingText.Text="";Status("Reinicialização apenas simulada.");return;}
        if(MessageBox.Show("Reiniciar o Windows agora?\n\nSalve qualquer trabalho aberto antes de continuar.","MeuFPS — Reiniciar Windows",MessageBoxButton.YesNo,MessageBoxImage.Warning)!=MessageBoxResult.Yes)return;
        try{_logs.Write("WINDOWS | Reinicialização confirmada pelo usuário");Process.Start(new ProcessStartInfo("shutdown.exe","/r /t 0"){UseShellExecute=true});}
        catch(Exception ex){Fail("Não foi possível reiniciar o Windows",ex);}
    }
    private void TitleBarMouseLeftButtonDown(object sender,System.Windows.Input.MouseButtonEventArgs e)
    {
        var source = e.OriginalSource as DependencyObject;
        while (source is not null)
        {
            if (source is Button) return;
            source = VisualTreeHelper.GetParent(source);
        }
        if(e.ClickCount==2)WindowState=WindowState==WindowState.Maximized?WindowState.Normal:WindowState.Maximized;else DragMove();
    }
    private void MinimizeClicked(object sender,RoutedEventArgs e)=>WindowState=WindowState.Minimized;
    private void MaximizeClicked(object sender,RoutedEventArgs e)=>WindowState=WindowState==WindowState.Maximized?WindowState.Normal:WindowState.Maximized;
    private void UpdateMaximizeButton(){if(MaximizeButtonIcon is null)return;var maximized=WindowState==WindowState.Maximized;MaximizeButtonIcon.Kind=maximized?"Restore":"Maximize";MaximizeButton.ToolTip=maximized?"Restaurar":"Maximizar";}
    private void CloseClicked(object sender,RoutedEventArgs e)=>Close();
    private void Status(string message){StatusText.Text=message;FadeIn(StatusText,180);}
    private static void FadeIn(UIElement element,int milliseconds)
    {
        if(!SystemParameters.ClientAreaAnimation){element.BeginAnimation(OpacityProperty,null);element.Opacity=1;return;}
        element.BeginAnimation(OpacityProperty,null);
        element.Opacity=0;
        var animation=new DoubleAnimation(0,1,TimeSpan.FromMilliseconds(milliseconds))
        {
            EasingFunction=new QuadraticEase{EasingMode=EasingMode.EaseOut},
            FillBehavior=FillBehavior.Stop
        };
        animation.Completed+=(_,_)=>{element.BeginAnimation(OpacityProperty,null);element.Opacity=1;};
        element.BeginAnimation(OpacityProperty,animation,HandoffBehavior.SnapshotAndReplace);
    }
    private void Fail(string context,Exception ex){_logs.Write($"ERRO | {context} | {ex.Message}");Status($"{context}: {ex.Message}");RefreshLogs();}
}
