using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;

namespace MeuFPS;

public partial class MainWindow
{
    private readonly WindowsPlans _plans = new();
    private TurboService _turbo = null!;
    private TurboOptions _options = new();
    private bool _turboBusy, _startupBusy;
    private readonly Dictionary<string, string> _reopen = new(StringComparer.OrdinalIgnoreCase);
    private string OptionsFile => Path.Combine(_dataDir, "turbo-options.json");
    private List<StartupRow> _entries = [];
    private StartupPrograms StartupManager => new(_dataDir, new WindowsRun(), StartupPrograms.Verify);

    private void InitTurbo()
    {
        _turbo = new(_dataDir, _plans);
        try { _options = LocalState.Load<TurboOptions>(OptionsFile) ?? new(); }
        catch { TurboReport.Text = "Preferências indisponíveis. Revise Personalizar."; }
        if (_turbo.Pending) TurboReport.Text = "Sessão interrompida. Revise a restauração antes de ativar novamente.";
        ShowTurboState();
        Closing += (_, e) => { if (_turboBusy || _startupBusy) e.Cancel = true; };
    }

    private void ShowTurboState()
    {
        MonitorHeading.Text = _turbo.Light ? "Painel pausado · Turbo" : "Monitoramento em tempo real";
        TurboStatus.Text = _turbo.Active ? "Ativado" : _turbo.Pending ? "Restauração pendente" : "Desativado";
        TurboAction.Content = _turbo.Active ? "Desativar Modo Turbo" : _turbo.Pending ? "Recuperar sessão" : "Ativar Modo Turbo";
        TurboCustomize.IsEnabled = !_turboBusy && !_turbo.Pending;
        TurboAction.IsEnabled = !_turboBusy && TurboEditor.Visibility != Visibility.Visible;
        TurboProgress.Visibility = _turboBusy ? Visibility.Visible : Visibility.Collapsed;
        TurboStatus.Foreground = (System.Windows.Media.Brush)FindResource(_turbo.Active ? "SuccessBrush" : "MutedBrush");
    }

    private async void CustomizeTurbo(object sender, RoutedEventArgs e)
    {
        if (_turboBusy || _turbo.Pending || TurboEditor.Visibility == Visibility.Visible) return;
        TurboAction.IsEnabled = TurboCustomize.IsEnabled = false;
        try
        {
            var (plans, active) = await Task.Run(() => (_plans.Plans(), _plans.Active()));
            OpenTurboEditor(plans, active);
        }
        catch { TurboReport.Text = "Não foi possível consultar os planos de energia."; }
        finally { ShowTurboState(); }
    }

    internal void OpenTurboEditor(PowerPlan[] plans, Guid active)
    {
        TurboPlan.ItemsSource = new[] { new PowerPlan(Guid.Empty, "Manter plano atual") }.Concat(plans).ToArray();
        TurboEnergy.Text = $"Atual: {plans.FirstOrDefault(x => x.Id == active)?.Name ?? "N/D"} · Planos de desempenho podem elevar consumo e temperatura.";
        LoadTurboDraft(_options);
        MainSurface.IsEnabled = false;
        TurboEditor.Visibility = Visibility.Visible;
        TurboScroll.ScrollToTop();
        TurboLight.Focus();
        if (SystemParameters.ClientAreaAnimation)
            TurboEditor.BeginAnimation(OpacityProperty, new System.Windows.Media.Animation.DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(130)));
    }

    private void LoadTurboDraft(TurboOptions options)
    {
        TurboError.Text = "";
        TurboLight.IsChecked = options.Light;
        TurboClose.IsChecked = options.CloseApps;
        TurboReopen.IsChecked = options.Reopen;
        TurboFavorites.Text = options.Favorites;
        TurboPlan.SelectedValue = options.Plan;
        if (TurboPlan.SelectedIndex < 0) TurboPlan.SelectedIndex = 0;
    }

    private void ResetTurbo(object sender, RoutedEventArgs e) => LoadTurboDraft(new());

    private void TurboEditorKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key != System.Windows.Input.Key.Escape || TurboPlan.IsDropDownOpen) return;
        CancelTurbo(sender, e);
        e.Handled = true;
    }

    private void CancelTurbo(object sender, RoutedEventArgs e)
    {
        TurboEditor.Visibility = Visibility.Collapsed;
        MainSurface.IsEnabled = true;
        ShowTurboState();
        TurboCustomize.Focus();
    }

    private void SaveTurbo(object sender, RoutedEventArgs e)
    {
        try
        {
            var options = new TurboOptions(TurboClose.IsChecked == true, TurboLight.IsChecked == true,
                TurboReopen.IsChecked == true, TurboFavorites.Text, (TurboPlan.SelectedItem as PowerPlan)?.Id ?? Guid.Empty);
            LocalState.Save(OptionsFile, options);
            _options = options;
            CancelTurbo(sender, e);
            TurboReport.Text = "Preferências salvas. Nenhuma otimização foi aplicada.";
        }
        catch { TurboError.Text = "Não foi possível salvar. Verifique o acesso à pasta de dados e tente novamente."; }
    }

    private static string Fingerprint(string path)
    {
        using var stream = File.OpenRead(path);
        return Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(stream));
    }

    private async void ToggleTurbo(object sender, RoutedEventArgs e)
    {
        if (!_realMode || _turboBusy || _preparingProcesses) return;
        _turboBusy = true;
        TurboProgress.IsIndeterminate = true;
        ShowTurboState();
        var report = new List<string>();
        try
        {
            if (_turbo.Pending || _turbo.Active)
            {
                if (!await ConfirmProcessReviewAsync("Restaurar sessão do Turbo?",
                    "O plano original será retomado somente se o plano do Turbo continuar ativo. Alterações independentes serão preservadas.",
                    "Confirmar restauração", section: "MODO TURBO")) return;
                TurboStatus.Text = "Restaurando…";
                report.Add(await Task.Run(_turbo.Restore));
                if (_reopen.Count > 0 && await ConfirmProcessReviewAsync("Reabrir aplicativos?",
                    string.Join("\n", _reopen.Keys) + "\nDocumentos e sessões não salvos podem não voltar. As janelas podem receber foco.",
                    "Reabrir", section: "MODO TURBO"))
                {
                    foreach (var (path, hash) in _reopen)
                    {
                        try
                        {
                            using var identity = System.Security.Principal.WindowsIdentity.GetCurrent();
                            if (new System.Security.Principal.WindowsPrincipal(identity).IsInRole(System.Security.Principal.WindowsBuiltInRole.Administrator))
                            { report.Add("Reabertura ignorada para evitar elevação de privilégios."); continue; }
                            var inventory = await Task.Run(() => new ProcessMonitorService().Read());
                            if (inventory.GameDetected || inventory.Processes.Any(p => string.Equals(path, p.ExecutablePath, StringComparison.OrdinalIgnoreCase))
                                || await Task.Run(() => Fingerprint(path)) != hash)
                            { report.Add($"Reabertura ignorada: {path}"); continue; }
                            using var opened = Process.Start(new ProcessStartInfo(path) { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(path)! });
                            report.Add($"Reabertura solicitada: {path}");
                        }
                        catch (Exception ex) { report.Add($"Falha ao reabrir: {ex.Message}"); }
                    }
                }
                _reopen.Clear();
                return;
            }

            var selected = _processSnapshot.Where(_processSelection.Contains).ToArray();
            var targets = selected.Where(p => !_options.Keep(p)).ToArray();
            var current = _plans.Active();
            var plan = _options.Plan == Guid.Empty ? null : (await Task.Run(_plans.Plans)).FirstOrDefault(p => p.Id == _options.Plan);
            if (_options.Plan != Guid.Empty && plan == null) { report.Add("Plano indisponível. Revise Personalizar."); return; }
            if (!_options.Light && targets.Length == 0 && (plan == null || current == plan.Id))
            { report.Add("Nenhuma ação pendente. Personalize ou selecione aplicativos em Processos."); return; }
            var summary = "Fechamento normal: " + (targets.Length > 0 ? "\n" + FormatProcessTargets(targets) : "nenhum") +
                $"\nPreservados: todos os demais. Favoritos: {_options.Favorites}." +
                $"\nPlano: {plan?.Name ?? "manter atual"}. Consumo reduzido do MeuFPS: {(_options.Light ? "sim" : "não")}." +
                (plan == null ? "" : "\nPode elevar a temperatura e o consumo." + (AnalysisNative.Power().Battery == true ? " Atenção: computador na bateria." : "")) +
                "\nSalve seu trabalho. Não haverá fechamento forçado. A reabertura não recupera dados não salvos.";
            if (!await ConfirmProcessReviewAsync("Ativar Modo Turbo?", summary, "Confirmar ativação", section: "MODO TURBO")) return;
            var attention = targets.Where(p => p.Safety.Level == ProcessSafetyLevel.Attention).ToArray();
            if (attention.Length > 0 && !await ConfirmProcessReviewAsync("Requer atenção", FormatProcessTargets(attention),
                "Confirmar fechamento normal", true, "MODO TURBO")) return;

            if (!ActiveWindow) { report.Add("Ativação cancelada com a janela minimizada."); return; }
            TurboStatus.Text = "Ativando…";
            TurboProgress.Maximum = targets.Length + 1;
            TurboProgress.Value = 0;
            TurboProgress.IsIndeterminate = false;
            report.Add(await Task.Run(() => _turbo.Activate(_options, current)));
            TurboProgress.Value++;
            foreach (var p in selected.Except(targets)) report.Add($"{p.Name}: preservado.");
            foreach (var p in targets)
            {
                TurboStatus.Text = $"Revisando {p.Name}…";
                try
                {
                    var path = p.ExecutablePath!;
                    var hash = _options.Reopen ? await Task.Run(() => Fingerprint(path)) : null;
                    var result = await _processTerminator.CloseAsync(p, false, false, attentionConfirmed: attention.Contains(p));
                    report.Add($"{p.Name}: {result.Message}");
                    if (result.Success && result.CanReopen && hash != null) _reopen[path] = hash;
                }
                catch (Exception ex) { report.Add($"{p.Name}: ignorado · {ex.Message}"); }
                TurboProgress.Value++;
            }
        }
        catch (Exception ex) { report.Add("Falha: " + ex.Message); }
        finally
        {
            if (report.Count > 0) TurboReport.Text = string.Join("\n", report);
            _turboBusy = false;
            ShowTurboState();
            ScheduleMonitoring();
        }
    }

    private void GoProcesses(object sender, RoutedEventArgs e)
    {
        CancelTurbo(sender, e);
        RunningMode.IsChecked = true;
        MainTabs.SelectedItem = ProcessesTab;
        SwitchProcesses(sender, e);
    }

    private async void SwitchProcesses(object sender, RoutedEventArgs e)
    {
        var startup = StartupMode.IsChecked == true;
        RunningPanel.Visibility = startup ? Visibility.Collapsed : Visibility.Visible;
        StartupPanel.Visibility = startup ? Visibility.Visible : Visibility.Collapsed;
        ScheduleMonitoring();
        if (startup && !_startupBusy && _realMode) await LoadStartup();
        else if (!startup) RenderProcesses();
    }

    private async Task LoadStartup()
    {
        _startupBusy = true;
        StartupStatus.Text = "Consultando registros…";
        try
        {
            _entries = await Task.Run(StartupManager.Read);
            StartupStatus.Text = $"{_entries.Count(x => x.Registered == true)} registrados · {_entries.Count(x => x.Registered == false)} desativados pelo MeuFPS · {_entries.Count(x => x.Registered == null)} N/D";
            FilterStartup();
        }
        catch (Exception ex) { StartupStatus.Text = ex.Message; }
        finally { _startupBusy = false; }
    }

    private void FilterStartup(object? sender = null, RoutedEventArgs? e = null)
    {
        if (StartupList == null) return;
        var rows = _entries.Where(x => $"{x.Name} {x.Vendor} {x.Key}".Contains(StartupSearch.Text.Trim(), StringComparison.OrdinalIgnoreCase))
            .Where(x => StartupFilter.SelectedIndex switch
            {
                1 => x.Registered == true, 2 => x.Registered == false, 3 => x.Editable,
                > 3 => x.Category == (StartupFilter.SelectedItem as ComboBoxItem)?.Content.ToString(),
                _ => true
            });
        StartupList.ItemsSource = (StartupSort.SelectedIndex == 1 ? rows.OrderBy(x => x.Source) :
            StartupSort.SelectedIndex == 2 ? rows.OrderBy(x => x.Category) : rows.OrderBy(x => x.Name)).ToArray();
    }

    private async void ChangeStartup(object sender, RoutedEventArgs e)
    {
        if (sender is not CheckBox { DataContext: StartupRow row } toggle) return;
        toggle.SetCurrentValue(CheckBox.IsCheckedProperty, row.Enabled);
        if (!_realMode || _startupBusy || !row.Editable) return;
        _startupBusy = true;
        try
        {
            var action = row.Enabled ? "Desativar inicialização" : "Restaurar inicialização";
            if (!await ConfirmProcessReviewAsync(action + "?", $"{row.Name} · {row.Source}\n{row.Action!.Command}\n{row.Advice}\nAlteração persistente, independente do Turbo. Não encerra nem desinstala o aplicativo.",
                action, section: "INICIALIZAÇÃO")) return;
            await Task.Run(() => StartupManager.Change(row, true));
            await LoadStartup();
        }
        catch (Exception ex) { StartupStatus.Text = "Alteração não concluída: " + ex.Message; }
        finally { _startupBusy = false; }
    }
}
