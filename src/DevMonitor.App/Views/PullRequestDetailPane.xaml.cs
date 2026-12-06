using System.Windows;
using System.Windows.Input;

namespace DevMonitor.App.Views;

/// <summary>Detail side panel. The host supplies the close command and, optionally, a command that opens the item in its own page.</summary>
public partial class PullRequestDetailPane : System.Windows.Controls.UserControl
{
    public static readonly DependencyProperty CloseCommandProperty =
        DependencyProperty.Register(nameof(CloseCommand), typeof(ICommand), typeof(PullRequestDetailPane));

    public static readonly DependencyProperty OpenCommandProperty =
        DependencyProperty.Register(nameof(OpenCommand), typeof(ICommand), typeof(PullRequestDetailPane));

    public static readonly DependencyProperty OpenLabelProperty =
        DependencyProperty.Register(nameof(OpenLabel), typeof(string), typeof(PullRequestDetailPane), new PropertyMetadata(string.Empty));

    public PullRequestDetailPane()
    {
        InitializeComponent();
    }

    public ICommand? CloseCommand
    {
        get => (ICommand?)GetValue(CloseCommandProperty);
        set => SetValue(CloseCommandProperty, value);
    }

    public ICommand? OpenCommand
    {
        get => (ICommand?)GetValue(OpenCommandProperty);
        set => SetValue(OpenCommandProperty, value);
    }

    public string OpenLabel
    {
        get => (string)GetValue(OpenLabelProperty);
        set => SetValue(OpenLabelProperty, value);
    }
}
