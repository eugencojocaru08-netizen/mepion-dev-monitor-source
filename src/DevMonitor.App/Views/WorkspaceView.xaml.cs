using System.Windows;
using System.Windows.Input;
using DevMonitor.Presentation.ViewModels;

namespace DevMonitor.App.Views;

public partial class WorkspaceView : System.Windows.Controls.UserControl
{
    public WorkspaceView()
    {
        InitializeComponent();
    }

    private WorkspaceViewModel? ViewModel => DataContext as WorkspaceViewModel;

    private void Tile_MouseEnter(object sender, MouseEventArgs e) =>
        ViewModel?.Hover(((FrameworkElement)sender).DataContext is WorktreeTileViewModel tile ? tile.Key : null);

    private void Lane_MouseEnter(object sender, MouseEventArgs e) =>
        ViewModel?.Hover(((FrameworkElement)sender).DataContext is BranchLaneViewModel lane ? lane.Key : null);

    private void Hover_MouseLeave(object sender, MouseEventArgs e) => ViewModel?.Hover(null);
}
