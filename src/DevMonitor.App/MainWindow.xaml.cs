using System.Windows;
using System.Windows.Input;
using DevMonitor.Presentation.ViewModels;
using Wpf.Ui.Controls;

namespace DevMonitor.App;

public partial class MainWindow : FluentWindow
{
    /// <summary>Ctrl+K: moves the keyboard focus to the search box.</summary>
    public static readonly RoutedCommand FocusSearch = new(nameof(FocusSearch), typeof(MainWindow));

    public MainWindow()
    {
        InitializeComponent();
        FitToWorkArea(SystemParameters.WorkArea);
        CommandBindings.Add(new CommandBinding(FocusSearch, (_, _) =>
        {
            SearchBox.Focus();
            SearchBox.SelectAll();
        }));
    }

    private MainViewModel? ViewModel => DataContext as MainViewModel;

    private void SearchBox_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (ViewModel is not { } vm)
        {
            return;
        }

        switch (e.Key)
        {
            case Key.Down:
                vm.Search.Move(1);
                e.Handled = true;
                break;
            case Key.Up:
                vm.Search.Move(-1);
                e.Handled = true;
                break;
            case Key.Enter:
                vm.OpenSearchResultCommand.Execute(null);
                e.Handled = true;
                break;
            case Key.Escape:
                vm.Search.Close();
                e.Handled = true;
                break;
        }
    }

    private void SearchBox_LostKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        // a click inside the results list keeps the popup open long enough to pick the item
        if (ViewModel is { } vm && !SearchResults.IsKeyboardFocusWithin && !SearchResults.IsMouseOver)
        {
            vm.Search.IsOpen = false;
        }
    }

    private void SearchResults_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (ViewModel is { } vm && (e.OriginalSource as FrameworkElement)?.DataContext is SearchEntry entry)
        {
            vm.OpenSearchResultCommand.Execute(entry);
        }
    }

    /// <summary>
    /// The design size (1440×900 DIP) is taller than a 1080p work area at 125% scaling (816 DIP), so a centred window
    /// started above the screen and its title bar was cut off. Shrink to the work area and, when the design size
    /// does not fit, start maximized.
    /// </summary>
    private void FitToWorkArea(Rect area)
    {
        const double margin = 0.94;
        var fits = Width <= area.Width && Height <= area.Height;
        MinWidth = Math.Min(MinWidth, area.Width * margin);
        MinHeight = Math.Min(MinHeight, area.Height * margin);
        Width = Math.Min(Width, area.Width * margin);
        Height = Math.Min(Height, area.Height * margin);
        if (!fits)
        {
            WindowState = WindowState.Maximized;
        }
    }
}
