using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using VNotch.Services;
using VNotch.Services.Agents;

namespace VNotch.Controls;

/// <summary>
/// The Agents tab in the notch: three limit bars (5 hours as the bar, the week as a hairline under it), one row per
/// running agent, quiet chips for the agents that are not running, and a button that opens the Agents app.
/// </summary>
internal sealed class AgentsGlanceView : UserControl
{
    private static readonly Brush Ink = Paint(0xFFF2F3F5);
    private static readonly Brush Ink2 = Paint(0xFF9AA0A8);
    private static readonly Brush Ink3 = Paint(0xFF61666E);
    private static readonly Brush ClaudeBrush = Paint(0xFFE6C88F);
    private static readonly Brush CodexBrush = Paint(0xFF8FA9C4);
    private static readonly Brush CosBrush = Paint(0xFFA19BD2);
    private static readonly Brush WaitBrush = Paint(0xFFD6B07E);
    private static readonly Brush AlertBrush = Paint(0xFFD2857E);
    private static readonly Brush TrackBrush = Paint(0x17FFFFFF);
    private static readonly Brush WeekTrackBrush = Paint(0x12FFFFFF);
    private static readonly Brush WeekBrush = Paint(0x52FFFFFF);
    private static readonly Brush LaneEdgeBrush = Paint(0x12FFFFFF);
    private static readonly Brush RowEdgeBrush = Paint(0x0DFFFFFF);
    private static readonly Brush SeparatorBrush = Paint(0x8061666E);
    private static readonly Brush ChipBrush = Paint(0x0DFFFFFF);
    private static readonly Brush DotBrush = Paint(0x47FFFFFF);
    private static readonly Brush ButtonRestBrush = Paint(0x0FFFFFFF);
    private static readonly Brush ButtonHoverBrush = Paint(0x1FFFFFFF);

    private static readonly Geometry ClaudeGeometry = Frozen(CreateClaudeGeometry());
    private static readonly Geometry CodexGeometry = Frozen(Geometry.Parse(
        "M8 1.8 L13.4 4.9 V11.1 L8 14.2 L2.6 11.1 V4.9 Z M6.2 6.6 L8 8 L6.2 9.4 M9 9.6 H10.6"));
    private static readonly Geometry CosGeometry = Frozen(Geometry.Parse(
        "M3 4.2 C3 3.2 3.8 2.5 4.7 2.5 H11.3 C12.3 2.5 13 3.3 13 4.2 V8.8 C13 9.8 12.2 10.5 11.3 10.5 H7.4 L4.6 13 V10.5 C3.7 10.5 3 9.7 3 8.8 Z"));
    private static readonly Geometry OpenGeometry = Frozen(Geometry.Parse(
        "M7 1.5 H10.5 V5 M10.5 1.5 L6 6 M5 2.5 H2.5 A1 1 0 0 0 1.5 3.5 V9.5 A1 1 0 0 0 2.5 10.5 H8.5 A1 1 0 0 0 9.5 9.5 V7"));

    private readonly LimitCell[] _limits = new LimitCell[3];
    private readonly StackPanel _rows = new();
    private readonly WrapPanel _chips = new() { Margin = new Thickness(0, 12, 0, 0) };
    private IReadOnlyList<GlanceRow> _shownRows = [];
    private IReadOnlyList<GlanceChip> _shownChips = [];
    private bool _first = true;

    /// <summary>The open button was clicked.</summary>
    public event Action? OpenAppRequested;

    /// <summary>Rows or chips came or went, so the notch should fit its height again.</summary>
    public event Action? ContentSizeChanged;

    public AgentsGlanceView()
    {
        TextElement.SetFontFamily(this, AppFonts.Get());
        UseLayoutRounding = false;

        var limits = new Grid { Margin = new Thickness(0, 0, 0, 14) };
        for (int i = 0; i < 3; i++)
        {
            limits.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            _limits[i] = new LimitCell(i == 0 ? ClaudeBrush : CodexBrush) { Margin = new Thickness(0, 0, 18, 0) };
            Grid.SetColumn(_limits[i].Root, i);
            limits.Children.Add(_limits[i].Root);
        }
        limits.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(28) });
        var open = OpenButton();
        Grid.SetColumn(open, 3);
        limits.Children.Add(open);

        var lanes = new Border { BorderBrush = LaneEdgeBrush, BorderThickness = new Thickness(0, 1, 0, 0), Child = _rows };
        Content = new StackPanel { Margin = new Thickness(20, 8, 20, 16), Children = { limits, lanes, _chips } };
    }

    public void Show(Glance glance)
    {
        for (int i = 0; i < _limits.Length; i++) _limits[i].Show(glance.Limits[i], animate: !_first);
        bool resized = false;
        if (!SameRows(glance.Rows))
        {
            resized = glance.Rows.Count != _shownRows.Count || _first;
            _rows.Children.Clear();
            foreach (var row in glance.Rows) _rows.Children.Add(Row(row));
            if (glance.Rows.Count == 0) _rows.Children.Add(EmptyRow());
            _shownRows = glance.Rows;
        }
        if (!_shownChips.SequenceEqual(glance.Chips))
        {
            resized |= glance.Chips.Count != _shownChips.Count;
            _chips.Children.Clear();
            foreach (var chip in glance.Chips) _chips.Children.Add(Chip(chip));
            _chips.Visibility = glance.Chips.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
            _shownChips = glance.Chips;
        }
        _first = false;
        if (!resized) return;
        // The notch measures this view on its own before it opens: a parent whose measure is still valid would answer
        // with its old size, so mark the whole chain down to the changed panels.
        for (DependencyObject? element = _rows; element is UIElement ui; element = VisualTreeHelper.GetParent(element))
        {
            ui.InvalidateMeasure();
            if (ReferenceEquals(element, this)) break;
        }
        _chips.InvalidateMeasure();
        ContentSizeChanged?.Invoke();
    }

    // Times tick every second; only a new title, detail or kind rebuilds a row, the rest is updated in place.
    private bool SameRows(IReadOnlyList<GlanceRow> rows)
    {
        if (rows.Count != _shownRows.Count) return false;
        for (int i = 0; i < rows.Count; i++)
        {
            var (now, was) = (rows[i], _shownRows[i]);
            if (now.Id != was.Id || now.Kind != was.Kind || now.Title != was.Title || now.Detail != was.Detail) return false;
            if (now.Time == was.Time && now.TimeTone == was.TimeTone) continue;
            if (_rows.Children[i] is Border { Tag: TextBlock time } lane)
            {
                time.Text = now.Time;
                time.Foreground = now.TimeTone == GlanceTone.Wait ? WaitBrush : Ink2;
                if (Glyph(lane) is Path glyph && now.Kind == GlanceKind.Claude) glyph.Stroke = GlyphBrush(now);
            }
        }
        _shownRows = rows;
        return true;
    }

    private static Path? Glyph(Border lane) => (lane.Child as Grid)?.Children.OfType<Path>().FirstOrDefault();

    private static Border Row(GlanceRow row)
    {
        var glyph = new Path
        {
            Data = row.Kind switch { GlanceKind.Claude => ClaudeGeometry, GlanceKind.Codex => CodexGeometry, _ => CosGeometry },
            Stroke = GlyphBrush(row), StrokeThickness = row.Kind == GlanceKind.Claude ? 1.6 : 1.5,
            StrokeLineJoin = PenLineJoin.Round, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round,
            Width = 16, Height = 16, VerticalAlignment = VerticalAlignment.Center
        };
        var title = Text(row.Title, 13, Ink);
        title.TextTrimming = TextTrimming.CharacterEllipsis;
        var detail = new TextBlock { FontSize = 11, Foreground = Ink3, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 1, 0, 0) };
        string[] parts = row.Detail.Split(" / ");
        for (int i = 0; i < parts.Length; i++)
        {
            if (i > 0) detail.Inlines.Add(new Run("  /  ") { Foreground = SeparatorBrush });
            detail.Inlines.Add(new Run(parts[i]) { Foreground = i == 0 ? Ink2 : Ink3 });
        }
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 10, 0), Children = { title, detail } };
        var time = Text(row.Time, 12, row.TimeTone == GlanceTone.Wait ? WaitBrush : Ink2);
        time.VerticalAlignment = VerticalAlignment.Center;
        Typography.SetNumeralAlignment(time, FontNumeralAlignment.Tabular);
        if (row.Time.StartsWith("quiet", StringComparison.Ordinal)) time.ToolTip = "No tool call for a while";

        var grid = new Grid { ColumnDefinitions = { new() { Width = new GridLength(18) }, new(), new() { Width = GridLength.Auto } } };
        Grid.SetColumn(text, 1);
        Grid.SetColumn(time, 2);
        grid.Children.Add(glyph);
        grid.Children.Add(text);
        grid.Children.Add(time);
        return new Border
        {
            Height = 46, BorderBrush = RowEdgeBrush, BorderThickness = new Thickness(0, 0, 0, 1), Child = grid, Tag = time,
            Background = Brushes.Transparent
        };
    }

    private static Brush GlyphBrush(GlanceRow row) => row.Kind switch
    {
        GlanceKind.Claude => row.TimeTone == GlanceTone.Wait && row.Time == "waiting" ? WaitBrush : ClaudeBrush,
        GlanceKind.Codex => CodexBrush,
        _ => CosBrush
    };

    private static Border EmptyRow() => new()
    {
        Height = 46, BorderBrush = RowEdgeBrush, BorderThickness = new Thickness(0, 0, 0, 1),
        Child = new TextBlock { Text = "Nothing running", FontSize = 12.5, Foreground = Ink3, VerticalAlignment = VerticalAlignment.Center }
    };

    private static Border Chip(GlanceChip chip)
    {
        var line = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        if (chip.Status != null)
            line.Children.Add(new Ellipse
            {
                Width = 6, Height = 6, Margin = new Thickness(0, 0, 7, 0), VerticalAlignment = VerticalAlignment.Center,
                Fill = chip.Tone == GlanceTone.Alert ? AlertBrush : DotBrush
            });
        line.Children.Add(Text(chip.Name, 11.5, Ink2));
        if (chip.Status != null)
            line.Children.Add(new TextBlock
            {
                Text = chip.Status, FontSize = 11.5, Margin = new Thickness(5, 0, 0, 0),
                Foreground = chip.Tone == GlanceTone.Faint ? Ink3 : Ink2
            });
        return new Border
        {
            Height = 24, CornerRadius = new CornerRadius(12), Padding = new Thickness(10, 0, 10, 0), Margin = new Thickness(0, 0, 8, 6),
            Background = ChipBrush, Child = line
        };
    }

    private Border OpenButton()
    {
        var icon = new Path
        {
            Data = OpenGeometry, Stroke = Ink2, StrokeThickness = 1.3, Width = 12, Height = 12,
            StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, StrokeLineJoin = PenLineJoin.Round,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
        };
        var button = new Border
        {
            Width = 28, Height = 28, CornerRadius = new CornerRadius(9), Background = ButtonRestBrush, Child = icon,
            VerticalAlignment = VerticalAlignment.Bottom, Cursor = Cursors.Hand, ToolTip = "Open Agents",
            Focusable = true, Margin = new Thickness(0, 0, 0, -6)
        };
        AutomationProperties.SetName(button, "Open Agents");
        ButtonFeedback.SetPressScale(button, .92);
        button.MouseEnter += (_, _) => { button.Background = ButtonHoverBrush; icon.Stroke = Ink; };
        button.MouseLeave += (_, _) => { button.Background = ButtonRestBrush; icon.Stroke = Ink2; };
        button.MouseLeftButtonUp += (_, e) =>
        {
            if (!button.IsMouseOver) return;
            e.Handled = true;
            OpenAppRequested?.Invoke();
        };
        button.MouseLeftButtonDown += (_, e) => e.Handled = true;
        button.KeyDown += (_, e) =>
        {
            if (e.Key is not (Key.Enter or Key.Space)) return;
            e.Handled = true;
            OpenAppRequested?.Invoke();
        };
        return button;
    }

    private sealed class LimitCell
    {
        private readonly Brush _color;
        private readonly TextBlock _name = Text("", 12, Ink2);
        private readonly Run _pct = new() { FontSize = 15, FontWeight = FontWeights.SemiBold, Foreground = Ink };
        private readonly Run _unit = new("%") { FontSize = 11, FontWeight = FontWeights.Medium, Foreground = Ink2 };
        private readonly Border _bar = new() { CornerRadius = new CornerRadius(2), HorizontalAlignment = HorizontalAlignment.Stretch };
        private readonly ScaleTransform _barScale = new(0, 1);
        private readonly Border _week = new() { Background = WeekBrush };
        private readonly ScaleTransform _weekScale = new(0, 1);

        public LimitCell(Brush color)
        {
            _color = color;
            var pct = new TextBlock { HorizontalAlignment = HorizontalAlignment.Right, Inlines = { _pct, _unit } };
            Typography.SetNumeralAlignment(pct, FontNumeralAlignment.Tabular);
            _name.HorizontalAlignment = HorizontalAlignment.Left;
            var top = new Grid { Children = { _name, pct } };
            _bar.RenderTransform = _barScale;
            _week.RenderTransform = _weekScale;
            var track = new Border
            {
                Height = 4, CornerRadius = new CornerRadius(2), Background = TrackBrush, Margin = new Thickness(0, 6, 0, 0),
                ClipToBounds = true, Child = _bar
            };
            var week = new Border { Height = 1, Background = WeekTrackBrush, Margin = new Thickness(0, 3, 0, 0), ClipToBounds = true, Child = _week };
            Root = new StackPanel { VerticalAlignment = VerticalAlignment.Bottom, Background = Brushes.Transparent, Children = { top, track, week } };
        }

        public StackPanel Root { get; }

        public Thickness Margin { set => Root.Margin = value; }

        public void Show(GlanceLimit limit, bool animate)
        {
            _name.Text = limit.Name;
            _pct.Text = limit.Available ? limit.Percent.ToString(System.Globalization.CultureInfo.InvariantCulture) : "–";
            _pct.Foreground = limit.Available ? Ink : Ink3;
            _unit.Text = limit.Available ? "%" : "";
            _bar.Background = limit.Alert ? AlertBrush : _color;
            _week.Background = limit.WeekAlert ? AlertBrush : WeekBrush;
            Root.ToolTip = !limit.Available ? $"{limit.Name}: no data yet"
                : limit.ResetsAt != null ? $"5-hour window resets {limit.ResetsAt}, week {limit.Week} %"
                : $"Week {limit.Week} %";
            Fill(_barScale, limit.Available ? limit.Percent / 100.0 : 0, animate);
            Fill(_weekScale, limit.Available ? limit.Week / 100.0 : 0, animate);
        }

        private static void Fill(ScaleTransform scale, double to, bool animate)
        {
            to = Math.Clamp(to, 0, 1);
            if (animate && Math.Abs(scale.ScaleX - to) > .001) Motion.To(scale, ScaleTransform.ScaleXProperty, to, Motion.Glide);
            else if (!animate) Motion.Stop(scale, ScaleTransform.ScaleXProperty, to);
        }
    }

    private static TextBlock Text(string text, double size, Brush brush) =>
        new() { Text = text, FontSize = size, Foreground = brush, FontWeight = FontWeights.Normal };

    private static Geometry CreateClaudeGeometry()
    {
        var group = new GeometryGroup();
        for (int angle = 0; angle < 180; angle += 30)
            group.Children.Add(new LineGeometry(new Point(8, 2.2), new Point(8, 13.8)) { Transform = new RotateTransform(angle, 8, 8) });
        return group;
    }

    private static Geometry Frozen(Geometry geometry)
    {
        geometry.Freeze();
        return geometry;
    }

    private static Brush Paint(uint argb)
    {
        var brush = new SolidColorBrush(Color.FromArgb((byte)(argb >> 24), (byte)(argb >> 16), (byte)(argb >> 8), (byte)argb));
        brush.Freeze();
        return brush;
    }
}
