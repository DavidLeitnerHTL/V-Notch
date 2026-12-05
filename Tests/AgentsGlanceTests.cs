using VNotch.Services.Agents;
using Xunit;

namespace VNotch.Tests;

public sealed class AgentsGlanceTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 5, 17, 30, 0, TimeSpan.Zero);
    private static readonly AgentsAgent Idle = new("idle", null, null, null);

    private static AgentsClaudeSession Claude(string id, string state, DateTimeOffset? lastTool = null) =>
        new(id, "Session " + id, "V-Notch", "Opus 5.5", "xhigh", state, Now.AddMinutes(-12), lastTool ?? Now.AddSeconds(-5), null);

    private static AgentsAgent Running(string title, DateTimeOffset? lastTool = null, int? round = null) =>
        new("run", null, new AgentsJob("j-" + title, title, "3D-Models", "GPT-6.2 Sol", "high", Now.AddMinutes(-25),
            lastTool ?? Now.AddSeconds(-20), round, null), null);

    private static AgentsSnapshot Snapshot(IReadOnlyList<AgentsClaudeSession>? claude = null, AgentsAgent? a = null,
        AgentsAgent? b = null, AgentsAgent? cosA = null, AgentsAgent? cosB = null, AgentsLimits? limits = null) =>
        new(1, Now, new("u", "t"), limits ?? new(new(34, Now.AddMinutes(50), 73, null), new(38, null, 79, null), new(18, null, 78, null)),
            claude ?? [], new(a ?? Idle, b ?? Idle, cosA ?? new("ready", null, null, null), cosB ?? new("ready", null, null, null)),
            new(0, []), 0, new([], [], [], [], []), []);

    private static Glance From(AgentsSnapshot s) => AgentsGlanceModel.From(s, Now, TimeZoneInfo.Utc);

    [Fact]
    public void RowsRunningAndWaitingOnly()
    {
        var glance = From(Snapshot([Claude("1", "run"), Claude("2", "wait"), Claude("3", "idle")], b: Running("House"),
            cosA: Running("Lamp review", round: 3)));
        Assert.Equal(["Session 1", "Session 2", "House", "Lamp review"], glance.Rows.Select(r => r.Title));
        Assert.Equal("Opus 5.5 xhigh / V-Notch", glance.Rows[0].Detail);
        Assert.Equal("GPT-6.2 Sol high / Codex B", glance.Rows[2].Detail);
        Assert.Equal("CoS A / round 3", glance.Rows[3].Detail);
        Assert.Equal(("12m", GlanceTone.Normal), (glance.Rows[0].Time, glance.Rows[0].TimeTone));
        Assert.Equal(("waiting", GlanceTone.Wait), (glance.Rows[1].Time, glance.Rows[1].TimeTone));
        Assert.Equal(GlanceKind.Cos, glance.Rows[3].Kind);
        Assert.Equal("18:20", glance.Limits[0].ResetsAt);
        Assert.Null(glance.Limits[1].ResetsAt);
    }

    [Fact]
    public void GlanceCapsRowsAtFour()
    {
        var glance = From(Snapshot([Claude("1", "run"), Claude("2", "run"), Claude("3", "wait"), Claude("4", "run"), Claude("5", "run")],
            b: Running("House")));
        Assert.Equal(4, glance.Rows.Count);
        Assert.Equal("+2 more", glance.Chips[0].Name);
    }

    [Fact]
    public void ChipsForIdleCrashedReady()
    {
        var crashed = new AgentsAgent("idle", null, null, new("r", "Old", "P", Now.AddHours(-2), Now.AddHours(-1), "crashed"));
        var limited = new AgentsAgent("limited", Now.AddMinutes(52), null, null);
        var glance = From(Snapshot(a: crashed, b: Running("House"), cosA: limited, cosB: new("off", null, null, null)));
        Assert.Equal([("Codex A", "crashed 16:30", GlanceTone.Alert), ("CoS A", "limited until 18:22", GlanceTone.Faint),
            ("CoS B", "off", GlanceTone.Faint)], glance.Chips.Select(c => (c.Name, c.Status, c.Tone)));
    }

    [Fact]
    public void OldCrashIsJustIdle()
    {
        var crashed = new AgentsAgent("idle", null, null, new("r", "Old", "P", Now.AddDays(-2), Now.AddDays(-2), "crashed"));
        Assert.Equal(("idle", GlanceTone.Faint), From(Snapshot(a: crashed)).Chips.Select(c => (c.Status, c.Tone)).First());
    }

    [Fact]
    public void QuietReplacesElapsed()
    {
        var glance = From(Snapshot([Claude("1", "run", Now.AddMinutes(-4))], b: Running("House", Now.AddSeconds(-179))));
        Assert.Equal(("quiet 4m", GlanceTone.Wait), (glance.Rows[0].Time, glance.Rows[0].TimeTone));
        Assert.Equal(("25m", GlanceTone.Normal), (glance.Rows[1].Time, glance.Rows[1].TimeTone));
    }

    [Fact]
    public void LimitAlertAt90()
    {
        var glance = From(Snapshot(limits: new(new(89.6, null, 96, null), new(93, null, 50, null), null)));
        Assert.Equal([("Claude", 90, false, true), ("Codex A", 93, true, false)],
            glance.Limits.Where(l => l.Available).Select(l => (l.Name, l.Percent, l.Alert, l.WeekAlert)));
        Assert.False(glance.Limits[2].Available);
    }

    [Theory]
    [InlineData(45, "45s")]
    [InlineData(12 * 60, "12m")]
    [InlineData(65 * 60, "1h 05m")]
    public void ElapsedFormats(int seconds, string text) => Assert.Equal(text, AgentsGlanceModel.Elapsed(TimeSpan.FromSeconds(seconds)));
}
