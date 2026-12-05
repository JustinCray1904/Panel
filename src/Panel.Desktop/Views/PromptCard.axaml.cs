using Avalonia.Controls;
using Avalonia.Threading;
using PanelApp.Desktop.ViewModels;

namespace PanelApp.Desktop.Views;

public partial class PromptCard : UserControl
{
    public PromptCard()
    {
        InitializeComponent();
        AttachedToVisualTree += (_, _) => Dispatcher.UIThread.Post(() =>
        {
            if (DataContext is PromptViewModel { ShowInput: true })
            {
                InputBox.Focus();
                InputBox.SelectAll();
            }
        }, DispatcherPriority.Background);
    }
}
