using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Templates;
using Client.Avalonia.Controls.Panels;
using Xunit;

namespace Client.Application.Tests;

public sealed class MessageListPanelTests
{
    // Seen on a phone: a chat shorter than the screen opened empty and showed its messages only once the keyboard
    // changed the height of the list
    [Fact]
    public Task RowsMadeInAMeasureWithAnotherHeight_AreArranged() => TestUiThread.RunAsync(() =>
    {
        var list = new ItemsControl
        {
            Template = new FuncControlTemplate<ItemsControl>((_, scope) => new ItemsPresenter
            {
                Name = "PART_ItemsPresenter",
                ItemsPanel = new FuncTemplate<Panel?>(() => new MessageListPanel())
            }.RegisterInNameScope(scope)),
            ItemsSource = new[] { new Border { Height = 20 }, new Border { Height = 20 } }
        };
        list.Measure(new Size(300, 600));
        list.Arrange(new Rect(0, 0, 300, 600));
        var panel = Assert.IsType<MessageListPanel>(list.ItemsPanelRoot);
        Assert.True(panel.IsArrangeValid);

        panel.Measure(new Size(300, 400));

        Assert.False(panel.IsArrangeValid);
    });
}
