using System.Collections.Concurrent;
using System.IO;
using System.Security.Cryptography;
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

    internal static string AgentsToken { get; } = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16));

    private void StartAgentsSnapshot(OrchestraData data)
    {
        _agentsWriter?.Dispose();
        _agentsWriter = new AgentsSnapshotWriter(AgentsSnapshotWriter.DefaultPath, () => BuildAgentsSnapshot(data));
        data.Changed += _agentsWriter.Poke;
        _agentsWriter.Poke();
    }

    private void StopAgentsSnapshot()
    {
        _agentsWriter?.Dispose();
        _agentsWriter = null;
    }

    /// <summary>Called whenever the Claude sessions change.</summary>
    private void PokeAgentsSnapshot(IReadOnlyList<ClaudeSession> sessions)
    {
        _claudeSpans.Observe(sessions, DateTimeOffset.UtcNow);
        _agentsWriter?.Poke();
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
}
