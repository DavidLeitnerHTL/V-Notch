namespace VNotch.Services.Agents;

internal enum GlanceKind { Claude, Codex, Cos }

internal enum GlanceTone { Normal, Wait, Alert, Faint }

internal sealed record GlanceLimit(string Name, bool Available, int Percent, int Week, bool Alert, bool WeekAlert, string? ResetsAt);

internal sealed record GlanceRow(string Id, GlanceKind Kind, string Title, string Detail, string Time, GlanceTone TimeTone);

internal sealed record GlanceChip(string Name, string? Status, GlanceTone Tone);

internal sealed record Glance(IReadOnlyList<GlanceLimit> Limits, IReadOnlyList<GlanceRow> Rows, IReadOnlyList<GlanceChip> Chips);

/// <summary>What the Agents tab in the notch shows: limits, running agents, and quiet chips for the rest.</summary>
internal static class AgentsGlanceModel
{
    public const int MaxRows = 4;
    private static readonly TimeSpan QuietAfter = TimeSpan.FromMinutes(3);

    public static Glance From(AgentsSnapshot snapshot, DateTimeOffset now, TimeZoneInfo zone)
    {
        var limits = new[]
        {
            Limit("Claude", snapshot.Limits.Claude, zone), Limit("Codex A", snapshot.Limits.CodexA, zone),
            Limit("Codex B", snapshot.Limits.CodexB, zone)
        };

        var rows = new List<GlanceRow>();
        foreach (var session in snapshot.Claude.Where(s => s.State is "run" or "wait"))
        {
            var (time, tone) = session.State == "wait" ? ("waiting", GlanceTone.Wait) : Time(session.StartedAt, session.LastToolAt, now);
            rows.Add(new(session.Id, GlanceKind.Claude, session.Title, Join(Join(session.Model, session.Effort, " "), session.Project, " / "),
                time, tone));
        }
        var agents = Agents(snapshot.Agents);
        foreach (var (name, kind, agent) in agents)
        {
            if (agent.State != "run" || agent.Job is not { } job) continue;
            var (time, tone) = Time(job.StartedAt, job.LastToolAt, now);
            string detail = kind == GlanceKind.Cos
                ? Join(name, job.Round is { } round ? $"round {round}" : null, " / ")
                : Join(Join(job.Model, job.Effort, " "), name, " / ");
            rows.Add(new(job.Id, kind, job.Title, detail, time, tone));
        }

        var chips = new List<GlanceChip>();
        if (rows.Count > MaxRows) chips.Add(new($"+{rows.Count - MaxRows} more", null, GlanceTone.Faint));
        foreach (var (name, _, agent) in agents)
        {
            if (agent.State == "run" && agent.Job != null) continue;
            chips.Add(Chip(name, agent, now, zone));
        }
        return new(limits, rows.Take(MaxRows).ToList(), chips);
    }

    public static string Elapsed(TimeSpan span)
    {
        long seconds = Math.Max(0, (long)span.TotalSeconds);
        if (seconds < 60) return $"{seconds}s";
        if (seconds < 3600) return $"{seconds / 60}m";
        return $"{seconds / 3600}h {seconds / 60 % 60:00}m";
    }

    private static GlanceLimit Limit(string name, AgentsLimit? limit, TimeZoneInfo zone) => limit == null
        ? new(name, false, 0, 0, false, false, null)
        : new(name, true, (int)Math.Round(limit.FiveHour, MidpointRounding.AwayFromZero),
            (int)Math.Round(limit.Week, MidpointRounding.AwayFromZero), limit.FiveHour >= 90, limit.Week >= 90,
            limit.ResetsAt is { } at ? Clock(at, zone) : null);

    private static string Clock(DateTimeOffset at, TimeZoneInfo zone) =>
        TimeZoneInfo.ConvertTime(at, zone).ToString("HH:mm", System.Globalization.CultureInfo.InvariantCulture);

    private static (string, GlanceTone) Time(DateTimeOffset startedAt, DateTimeOffset? lastToolAt, DateTimeOffset now)
    {
        if (lastToolAt is { } last && now - last >= QuietAfter)
            return ($"quiet {(int)(now - last).TotalMinutes}m", GlanceTone.Wait);
        return (Elapsed(now - startedAt), GlanceTone.Normal);
    }

    private static GlanceChip Chip(string name, AgentsAgent agent, DateTimeOffset now, TimeZoneInfo zone)
    {
        switch (agent.State)
        {
            case "limited":
                return new(name, agent.LimitedUntil is { } until ? $"limited until {Clock(until, zone)}" : "limited", GlanceTone.Faint);
            case "off":
                return new(name, "off", GlanceTone.Faint);
        }
        if (agent.Last is { Outcome: "crashed" or "failed" } last &&
            TimeZoneInfo.ConvertTime(last.EndedAt, zone).Date == TimeZoneInfo.ConvertTime(now, zone).Date)
            return new(name, $"{last.Outcome} {Clock(last.EndedAt, zone)}", GlanceTone.Alert);
        return agent.State == "ready" ? new(name, "ready", GlanceTone.Normal) : new(name, "idle", GlanceTone.Faint);
    }

    private static (string Name, GlanceKind Kind, AgentsAgent Agent)[] Agents(AgentsAgents agents) =>
    [
        ("Codex A", GlanceKind.Codex, agents.CodexA), ("Codex B", GlanceKind.Codex, agents.CodexB),
        ("CoS A", GlanceKind.Cos, agents.CosA), ("CoS B", GlanceKind.Cos, agents.CosB)
    ];

    private static string Join(string? first, string? second, string separator) =>
        string.Join(separator, new[] { first, second }.Where(part => !string.IsNullOrWhiteSpace(part)));
}
