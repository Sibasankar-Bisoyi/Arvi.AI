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

    public AssistantMarkdown()
    {
        IsToolBarVisible = false;
        VerticalScrollBarVisibility = ScrollBarVisibility.Disabled;
        HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled;
        SetResourceReference(ForegroundProperty, "PrimaryTextBrush");
        Background = Brushes.Transparent;
    }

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
                var code = new System.Text.StringBuilder();
                while (++index < lines.Length && !lines[index].StartsWith("```", StringComparison.Ordinal))
                {
                    if (code.Length > 0) code.Append('\n');
                    code.Append(lines[index]);
                }
                var text = code.ToString();
                var panel = new StackPanel();
                var header = new DockPanel();
                var copy = new Button { Content = "Copy code", HorizontalAlignment = HorizontalAlignment.Right };
                copy.Click += (_, _) =>
                {
                    try { System.Windows.Clipboard.SetText(text); copy.Content = "Copied"; }
                    catch (System.Runtime.InteropServices.ExternalException) { copy.Content = "Clipboard unavailable"; }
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
            paragraph.Inlines.Add(new Run(line));
            document.Blocks.Add(paragraph);
        }
        Document = document;
    }
}
