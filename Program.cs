using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;

record LogRow(int Line, DateTimeOffset? Time, string Level, string Message);

class Program
{
    static readonly Regex Timestamp = new(
        @"^\s*(?<date>\d{4}-\d{2}-\d{2})(?:(?<clock>[Tt ]\d{2}:\d{2}(?::\d{2}(?:\.\d{1,7})?)?(?: ?(?:[Zz]|[+-]\d{2}:\d{2}))?)|(?![Tt]| \d{2}:))(?=\s|$)",
        RegexOptions.CultureInvariant);
    static readonly Regex LevelWord = new(@"\b(ERROR|WARNING|WARN|INFO|DEBUG|TRACE|FATAL)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    static readonly string[] CommonLevels = ["ALL", "ERROR", "WARN", "INFO", "DEBUG", "TRACE", "FATAL", "UNKNOWN"];

    static DateTimeOffset? ReadTimestamp(string value, bool wholeValue)
    {
        string trimmed = value.Trim();
        var prefix = Timestamp.Match(trimmed);
        if (!prefix.Success || wholeValue && prefix.Length != trimmed.Length)
            return null;
        return DateTimeOffset.TryParse(prefix.Value, CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal, out var parsed) ? parsed : null;
    }

    static LogRow Parse(string line, int index)
    {
        string message = line, time = "", level = "";
        if (line.TrimStart().StartsWith('{'))
        {
            try
            {
                using var document = JsonDocument.Parse(line);
                var row = document.RootElement;
                if (row.TryGetProperty("message", out var messageValue)) message = messageValue.ToString();
                if (row.TryGetProperty("timestamp", out var timeValue)) time = timeValue.ToString();
                if (row.TryGetProperty("level", out var levelValue)) level = levelValue.ToString();
            }
            catch (JsonException) { }
        }
        var date = time.Length == 0 ? ReadTimestamp(line, false) : ReadTimestamp(time, true);
        if (string.IsNullOrWhiteSpace(level)) level = LevelWord.Match(line).Value;
        level = level.Trim().ToUpperInvariant() switch { "" => "UNKNOWN", "WARNING" => "WARN", var value => value };
        return new LogRow(index, date, level, message);
    }

    static List<LogRow> Filter(IEnumerable<LogRow> rows, string level, string text, int dateFilter) => rows
        .Where(row => (level == "ALL" || row.Level == level) && row.Message.Contains(text, StringComparison.OrdinalIgnoreCase))
        .Where(row => dateFilter == 0 || row.Time.HasValue == (dateFilter == 1))
        .OrderBy(row => row.Time is null)
        .ThenBy(row => row.Time)
        .ThenBy(row => row.Line)
        .ToList();

    static int SelfTest()
    {
        var first = Parse(" 2026-12-11 03:40:01 +02:00 WARNING earlier", 1);
        var second = Parse("{\"timestamp\":\"2026-12-11T02:00:00Z\",\"level\":\"info\",\"message\":\"hello\"}", 2);
        var last = Parse("   2026-12-11T03:40:01Z FATAL later", 3);
        var undated = Parse("{\"timestamp\":\"03:40:01\",\"message\":\"missing date\"}", 4);
        LogRow[] rows = [last, first, undated, second];
        return first.Level == "WARN" && first.Time?.UtcDateTime.Hour == 1 && first.Time?.Second == 1
            && last.Time?.Hour == 3 && last.Level == "FATAL" && second.Message == "hello"
            && undated.Time is null
            && Filter(rows, "ALL", "", 0).Select(row => row.Line).SequenceEqual([1, 2, 3, 4])
            && Filter(rows, "ALL", "missing", 2).Single().Line == 4
            && Filter(rows, "FATAL", "", 1).Single().Line == 3
            ? 0 : 1;
    }

    static Window CreateWindow()
    {
        var window = new Window { Title = "Log Timeline Studio", Width = 1100, Height = 700 };
        var root = new DockPanel { Margin = new Thickness(16) };
        window.Content = root;
        var bar = new WrapPanel();
        DockPanel.SetDock(bar, Dock.Top);
        root.Children.Add(bar);
        var path = new TextBox { Width = 330, Margin = new Thickness(4) };
        var filter = new TextBox { Width = 165, Margin = new Thickness(4), ToolTip = "Search text" };
        var levels = new ComboBox { Width = 115, Margin = new Thickness(4), ItemsSource = CommonLevels, SelectedIndex = 0 };
        var dates = new ComboBox { Width = 125, Margin = new Thickness(4),
            ItemsSource = new[] { "All dates", "Dated only", "Undated only" }, SelectedIndex = 0 };
        AutomationProperties.SetName(path, "Log file path");
        AutomationProperties.SetName(filter, "Search messages");
        AutomationProperties.SetName(levels, "Severity");
        AutomationProperties.SetName(dates, "Timestamp filter");
        var count = new TextBlock { Margin = new Thickness(10) };
        var open = new Button { Content = "Load log", Padding = new Thickness(10) };
        bar.Children.Add(path);
        bar.Children.Add(filter);
        bar.Children.Add(levels);
        bar.Children.Add(dates);
        bar.Children.Add(open);
        bar.Children.Add(count);
        var grid = new DataGrid { IsReadOnly = true, AutoGenerateColumns = true };
        root.Children.Add(grid);
        var rows = new List<LogRow>();

        void Draw()
        {
            var result = Filter(rows, levels.SelectedItem as string ?? "ALL", filter.Text, Math.Max(0, dates.SelectedIndex));
            grid.ItemsSource = result;
            count.Text = $"{result.Count}/{rows.Count} rows";
        }

        open.Click += (_, _) =>
        {
            try
            {
                if (new FileInfo(path.Text).Length > 10 * 1024 * 1024)
                    throw new IOException("Limit: 10 MiB");
                var lines = File.ReadAllLines(path.Text);
                if (lines.Length > 100000) throw new IOException("Limit: 100,000 lines");
                rows = lines.Select((line, index) => Parse(line, index + 1)).ToList();
                string selected = levels.SelectedItem as string ?? "ALL";
                var choices = CommonLevels.Concat(rows.Select(row => row.Level).Order(StringComparer.Ordinal)).Distinct().ToArray();
                levels.ItemsSource = choices;
                levels.SelectedItem = choices.Contains(selected) ? selected : "ALL";
                Draw();
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException)
            {
                MessageBox.Show(window, error.Message);
            }
        };
        filter.TextChanged += (_, _) => Draw();
        levels.SelectionChanged += (_, _) => Draw();
        dates.SelectionChanged += (_, _) => Draw();
        Draw();
        return window;
    }

    [STAThread]
    static int Main(string[] args)
    {
        if (args.Contains("--self-test")) return SelfTest();
        var app = new Application();
        app.Run(CreateWindow());
        return 0;
    }
}
