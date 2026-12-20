using System.Windows;
using System.Windows.Controls;

namespace MeuFPS;

public partial class MainWindow
{
    private string? _analysisGame;
    private Task<DiagnosticFinding[]>? _inventory;
    private ComputerAnalysisService? _analysis;
    private CancellationTokenSource? _analysisCancel;
    private readonly DiagnosisRun _run = new();
    private readonly System.Diagnostics.Stopwatch _elapsed = new();
    private TimeSpan _observationStart;
    private Task<PowerReading>? _powerRead;
    private bool _hardwareReady;

    private async void RefreshClicked(object sender, RoutedEventArgs e)
    {
        if (!_run.Request()) return;
        var previous = Results.Visibility == Visibility.Visible ? Results : (FrameworkElement)Welcome;
        using var stop = new CancellationTokenSource();
        try
        {
            var accepted = await ConfirmProcessReviewAsync("Deseja analisar seu computador?",
                "Vamos verificar o hardware, os aplicativos e as configurações do Windows. A observação leva cerca de 25 segundos. Nenhuma configuração será alterada.",
                "Confirmar análise", section: "DIAGNÓSTICO");
            if (!_run.Confirm(accepted && ActiveWindow && !_samplingPaused)) return;
            _analysisCancel = stop;
            _elapsed.Restart();
            _hardwareReady = false;
            _powerRead = null;
            AnalysisNotice.Text = "";
            Page(Working);
            AnalysisTitle.Text = "Identificando seu hardware…";
            Meter.IsIndeterminate = true;
            UpdateObservation();
            await RefreshAllAsync(false);
            stop.Token.ThrowIfCancellationRequested();
            _hardwareReady = true;
            AnalysisTitle.Text = "Observando o uso de recursos";
            var game = _analysisGame;
            var token = stop.Token;
            if (_inventory is { IsCompleted: false })
                await _inventory.ContinueWith(_ => { }, TaskScheduler.Default).WaitAsync(TimeSpan.FromSeconds(3), token);
            _inventory = Task.Run(() => HardwareInventory.Read(game, token), token);
            var power = _powerRead = Task.Run(AnalysisNative.Power, token);
            if (!_refreshingStorage) _ = RefreshStorageAsync(false);
            _observationStart = _elapsed.Elapsed;
            var session = _analysis = new ComputerAnalysisService();
            Meter.IsIndeterminate = false;
            ScheduleMonitoring();
            await Task.Delay(ComputerAnalysisService.Duration, token);
            _graphicsAvailable = session.HasGraphics;
            _processesAvailable = session.HasProcesses;
            _analysis = null;
            Meter.IsIndeterminate = true;
            ScheduleMonitoring();
            AnalysisTitle.Text = "Interpretando as leituras…";
            var local = !_storageValid
                ? [] : StorageDrives.Where(d => d.Type == "Local").ToArray();
            RefreshStates();
            var settings = Tweaks.Select(t => new DiagnosticFinding(t.Name,
                !_windowsStates.TryGetValue(t.Id, out var state) || !state.Exists ||
                !ValuesEqual(state.Value, t.EnabledValue) && !ValuesEqual(state.Value, t.DisabledValue)
                    ? DiagnosticSeverity.Unknown : DiagnosticSeverity.Normal,
                t.CurrentState, t.Id switch
                {
                    "game-mode" => "O efeito do Modo de Jogo varia conforme as tarefas em segundo plano.",
                    "game-dvr" or "game-dvr-background" => "Se você grava partidas, confira as duas opções de captura antes de fazer alterações.",
                    "fse" => "Opção experimental de compatibilidade. Não é necessária para todos os jogos.",
                    _ => t.Description
                }, t.Effect) { Category = "Ajustes do MeuFPS" }).ToArray();
            DiagnosticFinding[] inventory = _inventory.IsCompletedSuccessfully ? _inventory.Result :
                [new("Inventário", DiagnosticSeverity.Unknown, "N/D", "Consulta incompleta. Tente novamente.", "Windows")];
            settings = [.. settings, .. inventory];
            var snapshot = session.Finish(AnalysisLight.IsChecked == true,
                power.IsCompletedSuccessfully ? power.Result : default, local, settings);
            var findings = await Task.Run(() => DiagnosticRuleEngine.Evaluate(snapshot), stop.Token);
            stop.Token.ThrowIfCancellationRequested();
            var context = snapshot.Context switch
            {
                DiagnosticContext.Game => "Jogo identificado",
                DiagnosticContext.Light => "Uso leve informado",
                _ => "Contexto indeterminado"
            };
            var date = DateTime.Now.ToString("dd/MM/yyyy · HH:mm");
            Present(findings);
            AnalysisSummary.Text = $"{context} · {date}";
            LastAnalysis.Text = $"Última análise nesta sessão: {date}";
            Previous.Visibility = Visibility.Visible;
            Page(Results);
            Status("Análise concluída · somente leitura");
        }
        catch (OperationCanceledException)
        {
            RestoreAnalysis(previous, true);
        }
        catch (Exception ex)
        {
            RestoreAnalysis(previous, false);
            Fail("Falha na análise", ex);
        }
        finally
        {
            Meter.IsIndeterminate = false;
            _elapsed.Stop();
            _analysis = null;
            _analysisCancel = null;
            stop.Cancel();
            if (_inventory?.IsCompleted == true) _inventory = null;
            _powerRead = null;
            _run.End();
            ScheduleMonitoring();
        }
    }

    internal void RestoreAnalysis(FrameworkElement previous, bool cancelled)
    {
        Page(previous);
        AnalysisNotice.Text = cancelled ? "Análise cancelada. Nenhuma configuração foi alterada."
            : "Não foi possível concluir a análise. Tente novamente.";
    }

    internal void Page(FrameworkElement target)
    {
        foreach (var page in new FrameworkElement[] { Welcome, Working, Results, Details })
            page.Visibility = page == target ? Visibility.Visible : Visibility.Collapsed;
        if (target != Details) AnalysisResults.ItemsSource = null;
        Steps.Visibility = Working.Visibility;
        DiagnosisScroll.ScrollToTop();
        if (target.IsVisible && SystemParameters.ClientAreaAnimation) FadeIn(target, 160);
    }

    private void SpinChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (Spinner?.RenderTransform is not System.Windows.Media.RotateTransform rotation) return;
        rotation.BeginAnimation(System.Windows.Media.RotateTransform.AngleProperty,
            Working.IsVisible && SystemParameters.ClientAreaAnimation ?
                new System.Windows.Media.Animation.DoubleAnimation(0, 360, TimeSpan.FromSeconds(1.3))
                    { RepeatBehavior = System.Windows.Media.Animation.RepeatBehavior.Forever } : null);
    }

    private void UpdateObservation()
    {
        if (Working.Visibility != Visibility.Visible || MainTabs.SelectedItem != DiagnosisTab) return;
        var elapsed = _elapsed.Elapsed;
        var observing = _analysis != null;
        var done = _hardwareReady && !observing;
        Meter.Value = observing ? DiagnosisRun.Percent(elapsed - _observationStart) : 0;
        Elapsed.Text = $"{(int)elapsed.TotalSeconds} s decorridos" +
            (observing ? $" · {Meter.Value:0}% da observação" : "");
        string State(bool finished, bool valid) => !_hardwareReady ? "Aguardando" :
            !finished && !done ? "Analisando" : valid ? "Concluído" : "Indisponível";
        var inventory = _inventory is { IsCompletedSuccessfully: true } ? _inventory.Result : [];
        var rows = new List<(string Name, string State)>();
        foreach (var name in new[] { "Processador", "Memória", "Drivers", "Inicialização", "Windows e gráficos" })
            rows.Add((name, State(_inventory?.IsCompleted == true, inventory.Any(f => f.Category == name && f.Evidence != "N/D"))));
        rows.Add(("Energia", State(_powerRead?.IsCompleted == true, _powerRead is { IsCompletedSuccessfully: true } && _powerRead.Result.Plan != null)));
        rows.Add(("Armazenamento", State(!_refreshingStorage, _storageValid && StorageDrives.Any(d => d.Type == "Local"))));
        rows.Add(("Placas de vídeo", State(done, _graphicsAvailable)));
        rows.Add(("Processos", State(done, _processesAvailable)));
        Steps.ItemsSource = rows.Select(r => new { r.Name, r.State, Icon = DiagnosisRun.Icon(r.Name) }).ToArray();
    }

    private bool _graphicsAvailable, _processesAvailable;
    private void DiagnosisViewportChanged(object sender, SizeChangedEventArgs e)
    {
        var tall = e.NewSize.Height >= 790 && e.NewSize.Width >= 750;
        FeatureGrid.Tag = tall ? "Tall" : null;
        WelcomeTitle.FontSize = tall ? 38 : 32;
        ScanArt.Margin = tall ? new Thickness(0, 18, 0, 10) : default;
        FeatureGrid.Margin = tall ? new Thickness(-6, 18, -6, 8) : new Thickness(-6, 0, -6, 0);
        RefreshButton.Margin = new Thickness(0, tall ? 38 : 24, 0, 10);
    }

    private void DiagnosisWidthChanged(object sender, SizeChangedEventArgs e)
    {
        if (Steps == null || Categories == null || Totals == null) return;
        FeatureGrid.Columns = e.NewSize.Width < 690 ? 1 : 3;
        ScanArt.Height = FeatureGrid.Columns == 1 ? 76 : 116;
        Totals.Tag = Steps.Tag = Categories.Tag = DiagnosisRun.Columns(e.NewSize.Width);
    }

    internal void Present(DiagnosticFinding[] findings)
    {
        object Color(DiagnosticSeverity level) => FindResource(level switch
        {
            DiagnosticSeverity.Problem => "DangerBrush", DiagnosticSeverity.Attention => "WarningBrush",
            DiagnosticSeverity.Normal => "SuccessBrush", _ => "MutedBrush"
        });
        var labels = new[] { "Problemas identificados", "Atenção", "Dados indisponíveis", "Normal" };
        Totals.ItemsSource = new[] { DiagnosticSeverity.Normal, DiagnosticSeverity.Attention, DiagnosticSeverity.Problem, DiagnosticSeverity.Unknown }
            .Select(s => new { Name = labels[(int)s], Color = Color(s), Count = findings.Count(f => f.Severity == s) }).ToArray();
        Categories.ItemsSource = DiagnosisRun.Groups(findings).Select(rows =>
        {
            var lead = rows[0];
            var name = DiagnosisRun.Group(lead);
            var link = rows.FirstOrDefault(r => r.Action != null);
            var summary = name is "Drivers" or "Inicialização" ? $"{rows.Length} registros · {lead.Title}" :
                lead.Title == name ? lead.Evidence : $"{lead.Title} · {lead.Evidence}";
            return new { Name = name, Icon = DiagnosisRun.Icon(name), Lead = lead, Color = Color(lead.Severity),
                Summary = summary, Rows = rows, Link = link, LinkVisibility = link == null ? Visibility.Collapsed : Visibility.Visible };
        }).ToArray();
    }

    private void CancelAnalysis(object sender, RoutedEventArgs e) => _analysisCancel?.Cancel();
    private void ShowWelcome(object sender, RoutedEventArgs e) => Page(Welcome);
    private void ShowPrevious(object sender, RoutedEventArgs e) => Page(Results);
    private void ShowDetails(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: DiagnosticFinding[] rows }) return;
        DetailTitle.Text = DiagnosisRun.Group(rows[0]);
        AnalysisResults.ItemsSource = rows;
        Page(Details);
    }

    private void FindingAction(object sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: DiagnosticFinding { Tab: int tab } }) MainTabs.SelectedIndex = tab;
    }

    private void FindingInfo(object sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: DiagnosticFinding f })
            InfoDialog.ShowDetails(f.Title, f.Evidence, f.Source, f.Advice, analysis: true);
    }
}
