using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using Path = System.IO.Path;

namespace MeuFPS;

public partial class MainWindow
{
    private PresentMonCapture? _capture;
    private Match[] _matches = [];
    private bool _closingCapture, _historyLoading, _performanceLoaded;
    private MatchStore Matches => new(Path.Combine(_dataDir, "Partidas"));

    private async void OpenPerformance()
    {
        if (!_performanceLoaded)
        {
            _performanceLoaded = true;
            await RefreshHistory();
        }
        if (_capture == null && PerfMode0.IsChecked == true) await FindGames();
    }

    private void SwitchPerformance(object sender, RoutedEventArgs e)
    {
        LivePane.Visibility = PerfMode0.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        HistoryPane.Visibility = PerfMode1.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        ComparePane.Visibility = PerfMode2.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        PerformanceScroll.ScrollToTop();
    }

    private async void ScanGames(object sender, RoutedEventArgs e) => await FindGames();

    private async Task FindGames()
    {
        if (!ScanGamesButton.IsEnabled || _capture != null) return;
        ScanGamesButton.IsEnabled = RecordButton.IsEnabled = false;
        try
        {
            var selected = GamePicker.SelectedItem as GameTarget;
            var games = await Task.Run(GameTarget.Find);
            GamePicker.ItemsSource = games;
            GamePicker.SelectedItem = games.FirstOrDefault(g => g == selected) ?? games.FirstOrDefault(g => g.Detected);
            RecordState.Text = games.Any(g => g.Detected) ? "Confira o jogo antes de iniciar." : "Escolha uma janela ou atualize a lista após abrir o jogo.";
            var present = File.Exists(PresentMonCapture.ConsolePath);
            RecordButton.IsEnabled = present && games.Length > 0;
            PerformanceNotice.Text = present ? "" : $"Captura indisponível. Console oficial Intel PresentMon 2.6.1 necessário em {PresentMonCapture.ConsolePath}. Nenhum componente será instalado automaticamente.";
        }
        catch (Exception ex) { RecordState.Text = ex.Message; }
        finally { ScanGamesButton.IsEnabled = true; }
    }

    private string ObservedTweaks()
    {
        return string.Join(" · ", Tweaks.Select(t =>
        {
            try
            {
                var current = _windowsDetector.Read(t);
                var state = !current.Exists ? "padrão" : ValuesEqual(current.Value, t.EnabledValue) ? "ativo" :
                    ValuesEqual(current.Value, t.DisabledValue) ? "inativo" : "N/D";
                return $"{t.Name}: {state}";
            }
            catch { return $"{t.Name}: N/D"; }
        }));
    }

    private async void ToggleRecording(object sender, RoutedEventArgs e)
    {
        if (_capture != null)
        {
            RecordButton.IsEnabled = false;
            RecordState.Text = "Finalizando captura…";
            _capture.Stop();
            return;
        }
        if (GamePicker.SelectedItem is not GameTarget game || !_realMode)
        {
            RecordState.Text = "Selecione um jogo no modo real.";
            return;
        }
        if (!File.Exists(PresentMonCapture.ConsolePath)) { await FindGames(); return; }
        var capture = _capture = new PresentMonCapture(game, ObservedTweaks());
        RecordButton.Content = "Parar captura";
        GamePicker.IsEnabled = ScanGamesButton.IsEnabled = false;
        RecordState.Text = $"Captura ativa · {game.Label}";
        PerformanceNotice.Text = LiveHardware.Text = "";
        NavPerformance.ToolTip = RecordState.Text;
        CaptureLamp.Visibility = Visibility.Visible;
        if (!_readingSensors) _ = SampleSensorsAsync();
        ScheduleMonitoring();
        try
        {
            var match = await Task.Run(capture.RunAsync);
            RecordButton.IsEnabled = false;
            RecordState.Text = "Salvando partida…";
            await Task.Run(() => Matches.Save(match));
            if (!_closingCapture) await RefreshHistory();
            RecordState.Text = $"Partida salva · {match.Label}";
        }
        catch (Exception ex) { RecordState.Text = "Captura não salva. " + ex.Message; }
        finally
        {
            _capture = null;
            CaptureLamp.Visibility = Visibility.Collapsed;
            LiveFps.Text = LiveMs.Text = LiveTime.Text = "—";
            LiveGraph.Points = new PointCollection();
            LiveHardware.Text = "";
            NavPerformance.ToolTip = null;
            GamePicker.IsEnabled = RecordButton.IsEnabled = ScanGamesButton.IsEnabled = true;
            RecordButton.Content = "Iniciar captura";
            ScheduleMonitoring();
            if (_closingCapture) Close();
        }
    }

    private void FinishCaptureOnClose(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        if (_capture == null) return;
        e.Cancel = true;
        _closingCapture = true;
        _capture.Stop();
    }

    private void UpdateLive()
    {
        if (_capture == null || !LivePane.IsVisible) return;
        var points = _capture.Recent();
        var seconds = _capture.Seconds;
        var latest = points.LastOrDefault();
        var current = latest != null && seconds - latest.Second < 4;
        LiveFps.Text = current ? $"{latest!.Fps:N1}" : "N/D";
        LiveMs.Text = current ? $"{latest!.Ms:N2}" : "N/D";
        LiveTime.Text = TimeSpan.FromSeconds(seconds).ToString(@"hh\:mm\:ss");
        Plot(LiveGraph, points, false);
    }

    private async Task RefreshHistory()
    {
        if (_historyLoading) return;
        _historyLoading = true;
        try
        {
            ShowMatches(await Task.Run(Matches.Load));
        }
        catch (Exception ex) { PerformanceNotice.Text = $"Histórico indisponível: {ex.Message}"; }
        finally { _historyLoading = false; }
    }

    internal void ShowMatches(Match[] matches)
    {
        _matches = matches;
        HistoryPicker.ItemsSource = BasePicker.ItemsSource = matches;
        HistoryPicker.SelectedIndex = BasePicker.SelectedIndex = matches.Length > 0 ? 0 : -1;
        EmptyHistory.Visibility = matches.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (matches.Length == 0)
        {
            HistoryCard.Visibility = Visibility.Collapsed;
            CompareNote.Text = "Grave duas partidas do mesmo jogo para comparar.";
        }
    }

    private static string Metric(double? v) => v?.ToString("N2") ?? "N/D";
    private void PickHistory(object sender, SelectionChangedEventArgs e)
    {
        if (HistoryPicker.SelectedItem is not Match m) return;
        HistoryCard.Visibility = Visibility.Visible;
        MatchTitle.Text = m.Label;
        var s = m.Stats;
        ScoreText.Text = $"FPS médio {s.Average:N1} · mín. {s.Minimum:N1} · máx. {s.Maximum:N1}\n" +
            $"1% Low {Metric(s.Low1)} · 0,1% Low {Metric(s.Low01)}\n" +
            $"Quadro médio {s.MeanMs:N2} ms · P95 {Metric(s.P95)} ms · P99 {Metric(s.P99)} ms\n" +
            $"{s.Count:N0} intervalos · possíveis travamentos: {s.Stutters?.ToString() ?? "N/D"} · {Metric(s.StuttersPerMinute)}/min\n" +
            (s.Count < 1000 ? "N/D indica amostra insuficiente. " : "") + m.CaptureNote;
        ObservedSettings.Text = "Ajustes observados no início · " + m.Settings;
        Timeline.Maximum = Math.Max(0, Math.Floor(m.Seconds));
        Timeline.Value = m.Frames.FirstOrDefault()?.Second ?? 0;
        ShowMoment(m);
        Plot(FpsGraph, m.Frames, false);
        Plot(TimeGraph, m.Frames, true);
    }

    private void Scrub(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (HistoryPicker.SelectedItem is Match m) ShowMoment(m);
    }

    private static string Sensors(HardwarePoint p)
    {
        var gpu = string.Join("\n", p.Adapters.Select(a =>
            $"{a.Name} · VRAM {Metric(a.Resident / 1048576d)} MiB · {Metric(a.Temperature)} °C"));
        return $"CPU {Metric(p.Cpu)}% · GPU {Metric(p.Gpu)}% · RAM {Metric(p.Ram)}%\n" +
            $"Temperatura CPU {Metric(p.CpuTemp)} °C · GPU {Metric(p.GpuTemp)} °C" + (gpu.Length > 0 ? "\n" + gpu : "");
    }

    private void ShowMoment(Match m)
    {
        int t = (int)Timeline.Value;
        var frame = m.Frames.FirstOrDefault(f => f.Second == t);
        var point = m.Hardware.MinBy(p => Math.Abs(p.Second - t));
        var gpu = m.Hardware.Where(p => p.Adapters.Length > 0).MinBy(p => Math.Abs(p.Second - t));
        var details = point != null && Math.Abs(point.Second - t) <= 3
            ? $"Sensores em {point.Second:N1} s · " + Sensors(point) : "Sensores: N/D";
        if (point?.Adapters.Length == 0 && gpu != null && Math.Abs(gpu.Second - t) <= 5)
            details += $"\nVRAM em {gpu.Second:N1} s · " + string.Join(" · ", gpu.Adapters.Select(a => $"{a.Name}: {Metric(a.Resident / 1048576d)} MiB"));
        Moment.Text = $"{t} s · {Metric(frame?.Fps)} FPS · {Metric(frame?.Ms)} ms\n{details}";
    }

    private void GraphSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (HistoryPicker?.SelectedItem is not Match m) return;
        if (sender == FpsGraph?.Parent) Plot(FpsGraph, m.Frames, false);
        if (sender == TimeGraph?.Parent) Plot(TimeGraph, m.Frames, true);
    }

    private static void Plot(Polyline line, FramePoint[] frames, bool ms)
    {
        if (line.Parent is not Grid area || area.ActualWidth < 1) return;
        var points = new PointCollection();
        if (frames.Length > 0)
        {
            double Select(FramePoint p) => ms ? p.Ms : p.Fps;
            double max = Math.Max(.001, frames.Max(Select));
            var range = Math.Max(1, frames[^1].Second - frames[0].Second);
            var stride = (int)Math.Ceiling(frames.Length / 360d);
            for (int i = 0; i < frames.Length; i += stride)
            {
                var peak = frames[i];
                for (var j = i + 1; j < Math.Min(frames.Length, i + stride); j++)
                    if (ms ? frames[j].Ms > peak.Ms : frames[j].Fps < peak.Fps) peak = frames[j];
                points.Add(new((peak.Second - frames[0].Second) * area.ActualWidth / range,
                    4 + (1 - Select(peak) / max) * (area.ActualHeight - 8)));
            }
        }
        points.Freeze();
        line.Points = points;
    }

    private async void DeleteMatch(object sender, RoutedEventArgs e)
    {
        if (HistoryPicker.SelectedItem is not Match m) return;
        if (!await ConfirmProcessReviewAsync("Excluir esta partida?", m.Label + "\nEsta exclusão é permanente.",
            "Excluir partida", true, "DESEMPENHO")) return;
        try { await Task.Run(() => Matches.Delete(m.Id)); await RefreshHistory(); }
        catch (Exception ex) { PerformanceNotice.Text = ex.Message; }
    }

    private void PickBase(object sender, SelectionChangedEventArgs e)
    {
        OtherPicker.ItemsSource = BasePicker.SelectedItem is Match a ? _matches.Where(a.SameGame).ToArray() : null;
        OtherPicker.SelectedIndex = OtherPicker.Items.Count > 0 ? 0 : -1;
        UpdateComparison();
    }
    private void PickOther(object sender, SelectionChangedEventArgs e) => UpdateComparison();
    private void UpdateComparison()
    {
        if (BasePicker.SelectedItem is Match a && OtherPicker.SelectedItem is Match b && a.SameGame(b))
        {
            Differences.ItemsSource = MetricChange.Compare(a, b);
            CompareNote.Text = a.Conditions(b);
        }
        else
        {
            Differences.ItemsSource = null;
            CompareNote.Text = "Selecione duas partidas diferentes do mesmo jogo.";
        }
    }
}
