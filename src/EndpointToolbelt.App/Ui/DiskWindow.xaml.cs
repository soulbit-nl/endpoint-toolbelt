using System.Windows;

namespace EndpointToolbelt.App.Ui;

/// <summary>Analyze disk space moved out of the main window, so it can be larger or sit beside it.</summary>
public partial class DiskWindow : Window
{
    internal DiskWindow(DiskAnalyzerView view)
    {
        InitializeComponent();
        view.InOwnWindow = true;
        Host.Content = view;
        SourceInitialized += (_, _) => ThemeManager.ApplyTitleBar(this);
        // An open tooltip of the view closes while this window still exists; then the view goes
        // back to the main window and leaves this window's tree first.
        Closing += (_, _) => view.CloseToolTips();
        Closed += (_, _) =>
        {
            view.CloseToolTips();
            Host.Content = null;
        };
    }
}
