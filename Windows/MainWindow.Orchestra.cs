using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using VNotch.Controls;
using VNotch.Controllers;
using VNotch.Models;
using VNotch.Services;
using VNotch.Services.ClaudeCode;
using VNotch.Services.Orchestra;

namespace VNotch;

public partial class MainWindow
{
    private const double OrchestraViewWidth = 580;
    private const double OrchestraViewHeight = 400;
    private static readonly ImageSource OrchestraPillIcon = CreateOrchestraPillIcon();
    private OrchestraData? _orchestraData;
    private OrchestraGraphView? _orchestraView;
    private OrchestraGraphWindow? _orchestraWindow;
    private DispatcherTimer? _orchestraClock;
    private bool _orchestraPill;
    private string? _orchestraPillRunId;

    private bool IsOrchestraView => _transitionCoordinator?.CurrentView == NotchView.Orchestra;
    private bool IsOrchestraPillShown => _isClaudeNotificationVisible && _orchestraPill;
    private bool HasRunningOrchestraJob => _orchestraData?.Snapshot.Active.Count > 0;
    private bool IsOrchestraMenuOpen => _orchestraView?.IsMenuOpen == true;

    private void ApplyOrchestraSetting(bool enabled)
    {
        if (_cleanedUp || enabled == (_orchestraData != null)) return;
        if (!enabled)
        {
            DisposeOrchestra();
            if (IsOrchestraPillShown) AnimateClaudeNotificationOut();
            SyncCodexJobs();
            return;
        }

        var data = new OrchestraData();
        _orchestraData = data;
        var view = new OrchestraGraphView(compact: true, data)
        {
            ResolveClaudeSession = ResolveOrchestraClaudeSession
        };
        _orchestraView = view;
        view.OpenLargeRequested += OpenOrchestraFromPanel;
        OrchestraContent.Children.Add(view);
        _orchestraClock ??= CreateOrchestraClock();
        data.Changed += () => Dispatcher.BeginInvoke(DispatcherPriority.Background, () => PresentOrchestra(data));
        if (IsCodexJobPillShown) AnimateClaudeNotificationOut();
        SyncCodexJobs();
        PresentOrchestra(data);
    }

    private void DisposeOrchestra()
    {
        _orchestraClock?.Stop();
        _orchestraWindow?.Close();
        _orchestraWindow = null;
        if (_orchestraView != null)
        {
            _orchestraView.OpenLargeRequested -= OpenOrchestraFromPanel;
            OrchestraContent.Children.Remove(_orchestraView);
            _orchestraView = null;
        }
        _orchestraData?.Dispose();
        _orchestraData = null;
    }

    private DispatcherTimer CreateOrchestraClock()
    {
        var timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(1) };
        timer.Tick += (_, _) => RefreshOrchestraPill();
        return timer;
    }

    private void PresentOrchestra(OrchestraData data)
    {
        if (_cleanedUp || !ReferenceEquals(data, _orchestraData)) return;
        var snapshot = data.Snapshot;
        _orchestraView?.Update(snapshot);
        _orchestraWindow?.Update(snapshot);
        if (snapshot.Active.Count > 0)
        {
            if (_orchestraClock?.IsEnabled == false) WakeFromIdle();
            _orchestraClock?.Start();
        }
        else
        {
            _orchestraClock?.Stop();
            _idleAutoHide?.Recheck();
        }
        RefreshOrchestraPill();
    }

    private void RefreshOrchestraPill()
    {
        if (_cleanedUp || _orchestraData == null) return;
        var snapshot = _orchestraData.Snapshot;
        var lead = snapshot.Active.FirstOrDefault(run => !run.IsReview) ?? snapshot.Active.FirstOrDefault();
        if (lead == null || !CanShowClaudeAttention || _isExpanded || _isMusicExpanded || _isAnimating ||
            _isGreetingActive || _isClaudeWaiting)
        {
            if (IsOrchestraPillShown) AnimateClaudeNotificationOut();
            return;
        }
        if (!IsOrchestraPillShown && (_isClaudeNotificationVisible ||
            _compactPillArbiter.ActiveSlot != CompactPillSlot.None ||
            _claudeDone.Exists(note => note.Until > DateTime.UtcNow))) return;

        var status = FormatOrchestraPillStatus(snapshot, lead, DateTimeOffset.UtcNow);
        string title = string.IsNullOrWhiteSpace(lead.Title) ? "Orchestra" : lead.Title;
        if (!IsOrchestraPillShown || _orchestraPillRunId != lead.Id || ClaudeNotificationTitle.Text != title)
        {
            if (!ShowCompactNotification(title, status, OrchestraPillIcon, isClaude: false, tap: null,
                    doneSessionId: null, glyph: null, duration: null, accent: null, orchestraPill: true)) return;
            _orchestraPillRunId = lead.Id;
            Typography.SetNumeralAlignment(ClaudeNotificationStatus, FontNumeralAlignment.Tabular);
        }
        else if (ClaudeNotificationStatus.Text != status)
        {
            var oldLength = ClaudeNotificationStatus.Text.Length;
            ClaudeNotificationStatus.Text = status;
            if (oldLength != status.Length) FitNotchToPill();
        }
    }

    private static string FormatOrchestraPillStatus(OrchestraSnapshot snapshot, OrchestraRun run, DateTimeOffset now)
    {
        var budget = snapshot.Budget.Claude;
        var usage = new List<string>(2);
        if (budget?.FiveHour is { } fiveHour) usage.Add($"5h {fiveHour.Used:0}%");
        if (budget?.Week is { } week) usage.Add($"W {week.Used:0}%");
        string allowance = usage.Count == 0 ? "" : $"  ·  Claude {string.Join(" / ", usage)}";
        string count = snapshot.Active.Count > 1 ? $"  +{snapshot.Active.Count - 1}" : "";
        var elapsed = now > run.StartedAt ? now - run.StartedAt : TimeSpan.Zero;
        return CodexJob.FormatElapsed(elapsed) + count + allowance;
    }

    private void ClearOrchestraPill()
    {
        if (!_orchestraPill) return;
        _orchestraPill = false;
        _orchestraPillRunId = null;
        Typography.SetNumeralAlignment(ClaudeNotificationStatus, FontNumeralAlignment.Normal);
    }

    private void OrchestraIconButton_Click(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        if (_orchestraData != null && !IsOrchestraView) NavigateToNotchView(NotchView.Orchestra);
    }

    private void OpenOrchestraPillMenu(object sender, MouseButtonEventArgs e)
    {
        if (!IsOrchestraPillShown || IsSpeakerDragSwitch) return;
        e.Handled = true;
        var menu = new ContextMenu { PlacementTarget = ClaudeNotification, Placement = PlacementMode.MousePoint };
        var open = new MenuItem { Header = "Open full graph" };
        open.Click += (_, _) => OpenOrchestraWindow(fromPanel: false);
        menu.Items.Add(open);
        menu.IsOpen = true;
    }

    private void OpenOrchestraFromPanel() => OpenOrchestraWindow(fromPanel: true);

    private void OpenOrchestraWindow(bool fromPanel)
    {
        if (_orchestraData == null) return;
        if (_orchestraWindow == null)
        {
            var window = new OrchestraGraphWindow(_orchestraData)
            {
                ResolveClaudeSession = ResolveOrchestraClaudeSession
            };
            window.Closed += (_, _) => _orchestraWindow = null;
            _orchestraWindow = window;
        }
        _orchestraWindow.Update(_orchestraData.Snapshot);
        if (fromPanel && _orchestraView != null) _orchestraWindow.ShowSelectionFrom(_orchestraView);
        if (!_orchestraWindow.IsVisible) _orchestraWindow.Show();
        if (_orchestraWindow.WindowState == WindowState.Minimized) _orchestraWindow.WindowState = WindowState.Normal;
        _orchestraWindow.Activate();
    }

    private (string? Directory, string? SessionId, string? Title) ResolveOrchestraClaudeSession(OrchestraRun? run)
    {
        run ??= _orchestraData?.Snapshot.Active.FirstOrDefault() ?? _orchestraData?.Snapshot.Runs.FirstOrDefault();
        string? cwd = run?.WorkingDirectory;
        if (_claudeTracker == null) return (cwd, null, null);
        // A Claude session in a different project can be unrelated to the selected Orchestra run.
        var matches = _claudeTracker.GetSessions().Where(session =>
            run == null || (cwd != null
                ? string.Equals(Path.TrimEndingDirectorySeparator(session.Cwd), Path.TrimEndingDirectorySeparator(cwd),
                    StringComparison.OrdinalIgnoreCase)
                : string.Equals(session.Project, run.Project, StringComparison.OrdinalIgnoreCase)));
        var session = matches.OrderByDescending(item => item.Status is ClaudeSessionStatus.Working or ClaudeSessionStatus.Waiting)
            .ThenByDescending(item => item.LastEventUtc)
            .ThenByDescending(item => item.TurnStartedUtc).FirstOrDefault();
        return session != null ? (session.Cwd, session.Id, session.Title) : (cwd, null, null);
    }

    private static ImageSource CreateOrchestraPillIcon()
    {
        var image = new DrawingImage(new GeometryDrawing(CodexJobMist, null, OrchestraGlyph.Data));
        image.Freeze();
        return image;
    }
}
