using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;

namespace MeuFPS;

public partial class MainWindow
{
    private string? _analysisGame;
    private Task<DiagnosticFinding[]>? _inventory;
    private ComputerAnalysisService? _analysis;
    private CancellationTokenSource? _analysisCancel;
    private DiagnosticFinding[] _findings = [];

    private async void RefreshClicked(object sender, RoutedEventArgs e)
    {
        if (_analysisCancel != null) { _analysisCancel.Cancel(); return; }
        using var stop = new CancellationTokenSource();
        _analysisCancel = stop;
        try
        {
            AnalysisPanel.Visibility = Visibility.Visible;
            AnalysisBody.Visibility = Visibility.Visible;
            AnalysisChevron.Kind = "ChevronUp";
            AnalysisTitle.Text = "Identificando seu hardware…";
            AnalysisSummary.Text = "Somente leitura · nenhuma configuração será alterada.";
            AnalysisResults.ItemsSource = null;
            AnalysisMore.Visibility = Visibility.Collapsed;
            AnalysisLight.IsChecked = false;
            AnalysisLight.Visibility = Visibility.Visible;
            AdjustmentsScroll.ScrollToTop();
            await RefreshAllAsync(false);
            stop.Token.ThrowIfCancellationRequested();
            RefreshButtonText.Text = "Cancelar análise";
            RefreshButton.SetValue(AutomationProperties.NameProperty, "Cancelar análise");
            AnalysisTitle.Text = "Verificando o uso de recursos…";
            AnalysisSummary.Text = "Observação de 25 segundos. Minimizar cancela a análise.";
            var session = _analysis = new ComputerAnalysisService();
            ScheduleMonitoring();
            var delay = Task.Delay(ComputerAnalysisService.Duration, stop.Token);
            var game = _analysisGame;
            var token = stop.Token;
            if (_inventory is not { IsCompleted: false })
                _inventory = Task.Run(() => HardwareInventory.Read(game, token), token);
            var power = Task.Run(AnalysisNative.Power, stop.Token);
            if (!_refreshingStorage) _ = RefreshStorageAsync(false);
            await delay;
            _analysis = null;
            ScheduleMonitoring();
            AnalysisTitle.Text = "Analisando as informações…";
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
            _findings = await Task.Run(() => DiagnosticRuleEngine.Evaluate(snapshot), stop.Token);
            stop.Token.ThrowIfCancellationRequested();
            var context = snapshot.Context switch
            {
                DiagnosticContext.Game => "Jogo identificado",
                DiagnosticContext.Light => "Uso leve informado",
                _ => "Contexto indeterminado"
            };
            AnalysisTitle.Text = "Resultado da análise";
            var categories = _findings.GroupBy(f => f.Category).ToArray();
            var alerts = _findings.Count(f => f.Severity is DiagnosticSeverity.Problem or DiagnosticSeverity.Attention);
            var missing = _findings.Count(f => f.Severity == DiagnosticSeverity.Unknown);
            AnalysisSummary.Text = $"{context} · {DateTime.Now:HH:mm} · {categories.Length} categorias · {alerts} alertas · {missing} com dados insuficientes";
            ShowFindings(false);
            Status("Análise concluída · somente leitura");
        }
        catch (OperationCanceledException)
        {
            AnalysisTitle.Text = "Análise cancelada";
            AnalysisSummary.Text = "Inicie outra análise quando desejar.";
        }
        catch (Exception ex)
        {
            AnalysisTitle.Text = "Análise incompleta";
            AnalysisSummary.Text = "Não foi possível concluir a leitura. Tente novamente.";
            Fail("Falha na análise", ex);
        }
        finally
        {
            _analysis = null;
            _analysisCancel = null;
            stop.Cancel();
            if (_inventory?.IsCompleted == true) _inventory = null;
            AnalysisLight.Visibility = Visibility.Collapsed;
            RefreshButtonText.Text = "Analisar meu computador";
            RefreshButton.SetValue(AutomationProperties.NameProperty, RefreshButtonText.Text);
            ScheduleMonitoring();
        }
    }

    private void ShowFindings(bool all)
    {
        var alerts = _findings.Where(f => f.Severity is DiagnosticSeverity.Attention or DiagnosticSeverity.Problem).ToArray();
        AnalysisResults.ItemsSource = (all ? _findings : alerts).GroupBy(f => f.Category)
            .Select(g => new { Heading = $"{g.Key} ({g.Count()})", Rows = g.ToArray(),
                Open = !all && g.Count() <= 5 }).ToArray();
        AnalysisMore.Visibility = alerts.Length < _findings.Length ? Visibility.Visible : Visibility.Collapsed;
        AnalysisMore.Content = all ? "Mostrar só alertas" : "Ver todos os resultados";
        AnalysisMore.Tag = all;
    }

    private void ToggleFindings(object sender, RoutedEventArgs e) => ShowFindings(AnalysisMore.Tag is not true);

    private void ToggleAnalysis(object sender, RoutedEventArgs e)
    {
        var open = AnalysisBody.Visibility != Visibility.Visible;
        AnalysisBody.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
        AnalysisChevron.Kind = open ? "ChevronUp" : "ChevronDown";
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
