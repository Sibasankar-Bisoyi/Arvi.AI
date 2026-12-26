using System.Linq;
using System.Windows.Controls;
using System.Windows.Documents;
using Arvi.Desktop.Controls;
using CommunityToolkit.Mvvm.Input;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Arvi.Chat.Tests;

[TestClass]
public sealed class AssistantMarkdownTests
{
    [STATestMethod]
    public void RendersFormattingWithoutCreatingNavigableLinks()
    {
        var view = new AssistantMarkdown
        {
            Source = "# Title\n**bold** *italic* [unsafe](file:///secret) <img src='https://example.com/x'>\nA | B\n--- | ---\n1 | 2"
        };
        Assert.IsTrue(view.Document.Blocks.OfType<Table>().Any());
        var inlines = view.Document.Blocks.OfType<Paragraph>().SelectMany(block => block.Inlines).ToArray();
        Assert.IsTrue(inlines.OfType<Bold>().Any());
        Assert.IsTrue(inlines.OfType<Italic>().Any());
        Assert.IsFalse(inlines.OfType<Hyperlink>().Any());
    }

    [STATestMethod]
    public void CopiesIncompleteFencedCodeWithIndentationAndLeadingBlankLine()
    {
        string? copied = null;
        var fence = new string((char)96, 3);
        var view = new AssistantMarkdown
        {
            CopyCodeCommand = new RelayCommand<string>(text => copied = text),
            Source = fence + "cs\n\n    first();\n  second();"
        };
        var border = (Border)view.Document.Blocks.OfType<BlockUIContainer>().Single().Child;
        var header = (DockPanel)((StackPanel)border.Child).Children[0];
        ((Button)header.Children[0]).RaiseEvent(new System.Windows.RoutedEventArgs(Button.ClickEvent));
        Assert.AreEqual("\n    first();\n  second();", copied);
    }
}
