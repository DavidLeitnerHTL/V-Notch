using System.Collections.Concurrent;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using VNotch.Services;
using VNotch.Services.Agents;
using VNotch.Services.ClaudeCode;
using VNotch.Services.Orchestra;

namespace VNotch;

// Publishes %LOCALAPPDATA%\V-Notch\agents.json for the Agents app while Orchestra is on.
public partial class MainWindow
{
    private static readonly string ClaudeSettingsPath =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".claude", "settings.json");
    private readonly ClaudeSpanRecorder _claudeSpans = new();
    private readonly ConcurrentDictionary<string, (long Length, DateTime Written, (string?, string?) Value)> _claudeModels = new();
    private readonly ConcurrentDictionary<string, string> _codexSessionFiles = new();
    private AgentsSnapshotWriter? _agentsWriter;
    private AgentsSnapshot? _agentsLatest;
    private DispatcherTimer? _agentsGlanceClock;
    private bool _orchestraLayoutQueued;

    internal static string AgentsToken { get; } = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16));

    private void StartAgentsSnapshot(OrchestraData data)
    {
        _agentsWriter?.Dispose();
        var writer = new AgentsSnapshotWriter(AgentsSnapshotWriter.DefaultPath, () => BuildAgentsSnapshot(data));
        _agentsWriter = writer;
        writer.Written += snapshot => Dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
        {
            if (!ReferenceEquals(writer, _agentsWriter)) return;
            _agentsLatest = snapshot;
            PresentAgentsGlance();
        });
        data.Changed += _agentsWriter.Poke;
        OrchestraContent.IsVisibleChanged -= OnOrchestraContentVisibleChanged;
        OrchestraContent.IsVisibleChanged += OnOrchestraContentVisibleChanged;
        // Claude's sand, a warmer rose and Codex's blue, faint, like the home and school tabs.
        AgentsBackdrop.Intensity = .25;
        AgentsBackdrop.SetMood(Color.FromRgb(0xE6, 0xC8, 0x8F), Color.FromRgb(0xD4, 0x9A, 0x82), Color.FromRgb(0x8F, 0xA9, 0xC4), 0);
        _agentsWriter.Poke();
        if (_claudeHookServer != null) _claudeHookServer.AgentsActions = new AgentsActionHandler(this);
    }

    private void StopAgentsSnapshot()
    {
        if (_claudeHookServer != null) _claudeHookServer.AgentsActions = null;
        OrchestraContent.IsVisibleChanged -= OnOrchestraContentVisibleChanged;
        _agentsGlanceClock?.Stop();
        _agentsLatest = null;
        _agentsWriter?.Dispose();
        _agentsWriter = null;
    }

    /// <summary>Called whenever the Claude sessions change.</summary>
    private void PokeAgentsSnapshot(IReadOnlyList<ClaudeSession> sessions)
    {
        _claudeSpans.Observe(sessions, DateTimeOffset.UtcNow);
        _agentsWriter?.Poke();
    }

    private void PresentAgentsGlance()
    {
        if (_cleanedUp || _orchestraView == null || _agentsLatest == null) return;
        _orchestraView.Show(AgentsGlanceModel.From(_agentsLatest, DateTimeOffset.UtcNow, TimeZoneInfo.Local));
    }

    // Elapsed times and "quiet" only need to move while the tab is on screen.
    private void OnOrchestraContentVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (OrchestraContent.IsVisible)
        {
            _agentsGlanceClock ??= CreateAgentsGlanceClock();
            PresentAgentsGlance();
            _agentsGlanceClock.Start();
            AgentsBackdrop.SetDrifting(true);
        }
        else
        {
            _agentsGlanceClock?.Stop();
            AgentsBackdrop.SetDrifting(false);
        }
    }

    private DispatcherTimer CreateAgentsGlanceClock()
    {
        var timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(1) };
        timer.Tick += (_, _) => PresentAgentsGlance();
        return timer;
    }

    private void OpenAgentsApp()
    {
        if (AgentsAppLauncher.Open()) return;
        MessageBox.Show($"The Agents app was not found at {AgentsAppLauncher.ExePath}.", "Agents",
            MessageBoxButton.OK, MessageBoxImage.Information);
    }

    private double MeasureOrchestraViewHeight()
    {
        if (_orchestraView == null) return _expandedHeight;
        PresentAgentsGlance();
        double width = Math.Max(0, OrchestraViewWidth - OrchestraContent.Margin.Left - OrchestraContent.Margin.Right);
        _orchestraView.Measure(new Size(width, double.PositiveInfinity));
        return Math.Ceiling(Math.Max(_expandedHeight,
            _orchestraView.DesiredSize.Height + OrchestraContent.Margin.Top + OrchestraContent.Margin.Bottom));
    }

    private void FitOrchestraView()
    {
        double height = MeasureOrchestraViewHeight();
        OrchestraContent.Width = OrchestraViewWidth - OrchestraContent.Margin.Left - OrchestraContent.Margin.Right;
        OrchestraContent.Height = Math.Max(0, height - OrchestraContent.Margin.Top - OrchestraContent.Margin.Bottom);
        ResizeHostWindowHeight(height);
        NotchBorder.BeginAnimation(HeightProperty, null);
        NotchBorder.Height = height;
    }

    private void ScheduleOrchestraLayout()
    {
        if (_orchestraLayoutQueued || _cleanedUp) return;
        _orchestraLayoutQueued = true;
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
        {
            _orchestraLayoutQueued = false;
            if (_cleanedUp || _orchestraView == null) return;
            if (!_isAnimating)
            {
                if (_isExpanded && IsOrchestraView) FitOrchestraView();
                return;
            }
            // A row came while the notch was opening (it is not "expanded" yet): fit once the shell has settled.
            var retry = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(120) };
            retry.Tick += (_, _) =>
            {
                retry.Stop();
                ScheduleOrchestraLayout();
            };
            retry.Start();
        });
    }

    private AgentsSnapshot BuildAgentsSnapshot(OrchestraData data)
    {
        var snapshot = data.Snapshot;
        var now = DateTimeOffset.UtcNow;
        string? primaryHome = data.GetCodexHome(null);
        return AgentsSnapshotBuilder.Build(new AgentsInputs
        {
            Orchestra = snapshot,
            Sessions = _claudeTracker?.GetSessions() ?? [],
            Spans = _claudeSpans.Spans(now),
            PrimarySlot = snapshot.Slots.FirstOrDefault(slot => primaryHome != null &&
                string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(slot.Home)),
                    Path.TrimEndingDirectorySeparator(Path.GetFullPath(primaryHome)), StringComparison.OrdinalIgnoreCase))?.Name,
            LastActivity = run => CodexLastActivity(data, run),
            ModelOf = ClaudeModelOf,
            Now = now,
            ActionsUrl = $"http://127.0.0.1:{_claudeHookServer?.Port ?? ClaudeHookServer.DefaultPort}{AgentsActionRouter.Path}",
            Token = AgentsToken,
        });
    }

    private DateTimeOffset? CodexLastActivity(OrchestraData data, OrchestraRun run)
    {
        if (!_codexSessionFiles.TryGetValue(run.Id, out string? file))
        {
            file = data.FindSessionAsync(run).GetAwaiter().GetResult()?.Path;
            if (file == null) return null;
            _codexSessionFiles[run.Id] = file;
        }
        try { return File.Exists(file) ? new DateTimeOffset(File.GetLastWriteTimeUtc(file), TimeSpan.Zero) : null; }
        catch (IOException) { return null; }
    }

    private (string?, string?) ClaudeModelOf(ClaudeSession session)
    {
        string? path = session.TranscriptPath;
        if (string.IsNullOrEmpty(path)) return ClaudeModelReader.Read(null, ClaudeSettingsPath);
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists) return ClaudeModelReader.Read(null, ClaudeSettingsPath);
            if (_claudeModels.TryGetValue(path, out var cached) && cached.Length == info.Length && cached.Written == info.LastWriteTimeUtc)
                return cached.Value;
            var value = ClaudeModelReader.Read(path, ClaudeSettingsPath);
            _claudeModels[path] = (info.Length, info.LastWriteTimeUtc, value);
            return value;
        }
        catch (IOException) { return (null, null); }
    }

    private sealed class AgentsActionHandler(MainWindow window) : IAgentsActions
    {
        public string Token => AgentsToken;

        public Task<AgentsActionResult> RunAsync(string kind, string id) =>
            window.Dispatcher.InvokeAsync(() => window.RunAgentsAction(kind, id)).Task;
    }

    /// <summary>Focus, transcript or stop for a Claude session or a running Orchestra worker.</summary>
    private AgentsActionResult RunAgentsAction(string kind, string id)
    {
        if (_cleanedUp) return new(404, "V-Notch is closing");
        if (_claudeTracker?.GetSessions().FirstOrDefault(session => session.Id == id) is { } session)
        {
            return kind switch
            {
                "focus" => OrchestraActions.OpenClaude(session.Cwd, session.Id, session.Title)
                    ? AgentsActionResult.Ok : new(404, "The terminal could not be opened"),
                "transcript" => OpenInEditor(session.TranscriptPath)
                    ? AgentsActionResult.Ok : new(404, "The transcript was not found"),
                _ => new(400, "Claude sessions are stopped in their terminal"),
            };
        }
        var data = _orchestraData;
        if (data?.Snapshot.Active.FirstOrDefault(run => run.Id == id) is not { } worker) return new(404, "Already finished");
        // Answer the app first: Stop asks for confirmation and opening a run can take a while, longer than the app waits.
        // These report their own problems in V-Notch.
        _ = Dispatcher.BeginInvoke(DispatcherPriority.Normal, async () =>
        {
            try
            {
                switch (kind)
                {
                    case "focus" when worker.Provider == "codex":
                        await OrchestraActions.OpenCodexApp(worker, data);
                        break;
                    case "focus" or "transcript":
                        await OrchestraActions.OpenRun(worker, data);
                        break;
                    case "stop":
                        await OrchestraActions.Stop(worker, data);
                        break;
                }
            }
            catch (Exception ex)
            {
                RuntimeLog.Warn("Agents", $"Action {kind} failed: {ex.Message}");
            }
        });
        return AgentsActionResult.Ok;
    }

    private static bool OpenInEditor(string? path)
    {
        if (string.IsNullOrEmpty(path) || !File.Exists(path)) return false;
        try
        {
            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true })?.Dispose();
        }
        catch (Win32Exception)
        {
            Process.Start(new ProcessStartInfo("notepad.exe", $"\"{path}\"") { UseShellExecute = true })?.Dispose();
        }
        return true;
    }
}
