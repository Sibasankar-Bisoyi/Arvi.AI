using System.Text.RegularExpressions;
using System.Windows.Input;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;

namespace Arvi.Desktop.Controls;

// Native text rendering deliberately leaves HTML, images and links inert.
public sealed class AssistantMarkdown : FlowDocumentScrollViewer
{
    public static readonly DependencyProperty SourceProperty = DependencyProperty.Register(
        nameof(Source), typeof(string), typeof(AssistantMarkdown),
        new PropertyMetadata("", (owner, _) => ((AssistantMarkdown)owner).Render()));
    public string Source { get => (string)GetValue(SourceProperty); set => SetValue(SourceProperty, value); }

    public static readonly DependencyProperty CopyCodeCommandProperty = DependencyProperty.Register(
        nameof(CopyCodeCommand), typeof(ICommand), typeof(AssistantMarkdown));
    public ICommand? CopyCodeCommand
    {
        get => (ICommand?)GetValue(CopyCodeCommandProperty);
        set => SetValue(CopyCodeCommandProperty, value);
    }
    public AssistantMarkdown()
    {
        IsToolBarVisible = false;
        VerticalScrollBarVisibility = ScrollBarVisibility.Disabled;
        HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled;
        SetResourceReference(ForegroundProperty, "PrimaryTextBrush");
        Background = Brushes.Transparent;
    }

    private static readonly string Fence = new((char)96, 3);

    private void Render()
    {
        var document = new FlowDocument { PagePadding = new Thickness(0), FontSize = 14 };
        var lines = (Source ?? "").Replace("\r\n", "\n").Split('\n');
        for (var index = 0; index < lines.Length; index++)
        {
            var line = lines[index];
            if (line.StartsWith("```", StringComparison.Ordinal))
            {
                var language = line[3..].Trim();
                var code = new List<string>();
                while (++index < lines.Length && lines[index].Trim() != Fence)
                    code.Add(lines[index]);
                var text = string.Join("\n", code);
                var panel = new StackPanel();
                var header = new DockPanel();
                var copy = new Button { Content = "Copy code", IsEnabled = text.Length > 0 };
                copy.Click += (_, _) =>
                {
                    if (CopyCodeCommand is { } command && command.CanExecute(text)) command.Execute(text);
                };
                DockPanel.SetDock(copy, Dock.Right);
                header.Children.Add(copy);
                var label = new TextBlock { Text = language.Length == 0 ? "Code" : language };
                label.SetResourceReference(TextBlock.ForegroundProperty, "SecondaryTextBrush");
                header.Children.Add(label);
                panel.Children.Add(header);
                var editor = new TextBox { Text = text, IsReadOnly = true, FontFamily = new FontFamily("Consolas"),
                    BorderThickness = new Thickness(0), Background = Brushes.Transparent,
                    HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, Padding = new Thickness(8) };
                editor.SetResourceReference(ForegroundProperty, "PrimaryTextBrush");
                panel.Children.Add(editor);
                var border = new Border { Child = panel, Padding = new Thickness(8), CornerRadius = new CornerRadius(7) };
                border.SetResourceReference(Border.BackgroundProperty, "SidebarBackgroundBrush");
                document.Blocks.Add(new BlockUIContainer(border));
                continue;
            }
            if (index + 1 < lines.Length && line.Contains('|') && line.Count(c => c == '|') <= 32 &&
                Regex.IsMatch(lines[index + 1], @"^\s*\|?\s*:?-+:?\s*(?:\|\s*:?-+:?\s*)+\|?\s*$", RegexOptions.NonBacktracking))
            {
                var table = new Table { CellSpacing = 2 };
                var group = new TableRowGroup();
                table.RowGroups.Add(group);
                var count = line.Trim().Trim('|').Split('|').Length;
                for (var column = 0; column < count; column++) table.Columns.Add(new TableColumn());
                AddRow(group, line, count, true);
                index++;
                while (index + 1 < lines.Length && lines[index + 1].Contains('|'))
                    AddRow(group, lines[++index], count, false);
                document.Blocks.Add(table);
                continue;
            }
            if (line.Length >= 3 && (line.All(c => c == '-') || line.All(c => c == '*')))
            {
                var rule = new Border { Height = 1, Margin = new Thickness(0, 6, 0, 6) };
                rule.SetResourceReference(Border.BackgroundProperty, "SurfaceBorderBrush");
                document.Blocks.Add(new BlockUIContainer(rule));
                continue;
            }
            var marker = ListMarker.Match(line);
            if (marker.Success)
            {
                var numbered = marker.Groups[1].Success;
                var list = new List
                {
                    MarkerStyle = numbered ? TextMarkerStyle.Decimal : TextMarkerStyle.Disc,
                    StartIndex = numbered && int.TryParse(marker.Groups[1].Value, out var start) ? Math.Max(1, start) : 1
                };
                while (true)
                {
                    var item = new Paragraph();
                    AddInlines(item, lines[index][marker.Length..]);
                    list.ListItems.Add(new ListItem(item));
                    if (index + 1 == lines.Length) break;
                    marker = ListMarker.Match(lines[index + 1]);
                    if (!marker.Success || numbered != marker.Groups[1].Success) break;
                    index++;
                }
                document.Blocks.Add(list);
                continue;
            }
            var paragraph = new Paragraph { Margin = new Thickness(0, 2, 0, 7) };
            var heading = line.TakeWhile(c => c == '#').Count();
            if (heading is > 0 and <= 6 && line.Length > heading && line[heading] == ' ')
            {
                paragraph.FontSize = 24 - heading;
                paragraph.FontWeight = FontWeights.SemiBold;
                line = line[(heading + 1)..];
            }
            if (line.StartsWith("> ")) { paragraph.Margin = new Thickness(14, 2, 0, 7); line = line[2..]; }
            if (line.StartsWith("- ") || line.StartsWith("* ")) line = "• " + line[2..];
            // Unfinished or unsupported constructs remain readable as plain source.
            AddInlines(paragraph, line);
            document.Blocks.Add(paragraph);
        }
        Document = document;
    }

    private static void AddRow(TableRowGroup group, string line, int count, bool heading)
    {
        var row = new TableRow();
        var cells = line.Trim().Trim('|').Split('|', count);
        for (var i = 0; i < count; i++)
        {
            var paragraph = new Paragraph();
            if (heading) paragraph.FontWeight = FontWeights.Bold;
            AddInlines(paragraph, i < cells.Length ? cells[i].Trim() : "");
            row.Cells.Add(new TableCell(paragraph) { Padding = new Thickness(5) });
        }
        group.Rows.Add(row);
    }

    private static readonly Regex ListMarker = new(@"^(?:(\d{1,9})[.)]|[-*+]) +", RegexOptions.NonBacktracking);
    private static readonly Regex InlineTokens = new(
        @"\x60[^\x60]+\x60|\*\*[^*]+\*\*|\*[^*]+\*|_[^_]+_|\[[^\]]+\]\([^)]+\)", RegexOptions.NonBacktracking);

    private static void AddInlines(Paragraph paragraph, string text)
    {
        var offset = 0;
        foreach (Match match in InlineTokens.Matches(text))
        {
            paragraph.Inlines.Add(new Run(text[offset..match.Index]));
            var value = match.Value;
            Inline inline = value[0] switch
            {
                (char)96 => new Run(value[1..^1]) { FontFamily = new FontFamily("Consolas") },
                '*' when value.StartsWith("**", StringComparison.Ordinal) => new Bold(new Run(value[2..^2])),
                '*' or '_' => new Italic(new Run(value[1..^1])),
                _ => new Underline(new Run(value))
            };
            paragraph.Inlines.Add(inline);
            offset = match.Index + match.Length;
        }
        paragraph.Inlines.Add(new Run(text[offset..]));
    }
}
