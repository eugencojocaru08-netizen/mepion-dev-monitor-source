using System.Windows;
using System.Windows.Controls;

namespace DevMonitor.App.Views;

public partial class GeneralView : UserControl
{
    /// <summary>Below this width the two dashboard columns no longer fit side by side (2 × 380 + gap).</summary>
    private const double TwoColumnWidth = 800;

    private bool? _isNarrow;

    public GeneralView()
    {
        InitializeComponent();
    }

    /// <summary>
    /// Opening the side panel narrows the board; instead of clipping the right column, it moves below
    /// "Necesită intervenție", which stays first.
    /// </summary>
    private void Board_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        var narrow = Board.ActualWidth < TwoColumnWidth;
        if (narrow == _isNarrow)
        {
            return;
        }

        _isNarrow = narrow;
        var columns = Board.ColumnDefinitions;
        var rows = Board.RowDefinitions;
        columns[0].MinWidth = narrow ? 0 : 380;
        columns[1].Width = new GridLength(narrow ? 0 : 16);
        columns[2].MinWidth = narrow ? 0 : 380;
        columns[2].Width = narrow ? new GridLength(0) : new GridLength(6, GridUnitType.Star);
        rows[2].Height = narrow ? new GridLength(1, GridUnitType.Star) : new GridLength(0);
        Grid.SetRow(SideColumn, narrow ? 2 : 1);
        Grid.SetColumn(SideColumn, narrow ? 0 : 2);
        SideColumn.Margin = new Thickness(0, narrow ? 12 : 0, 0, 0);
    }
}
