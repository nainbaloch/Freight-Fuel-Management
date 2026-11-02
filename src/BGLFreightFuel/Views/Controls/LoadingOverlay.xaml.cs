using System.Windows;
using System.Windows.Controls;

namespace BGLFreightFuel.Views.Controls;

/// <summary>
/// Reusable busy overlay — heavy operations ke dauran input block + progress dikhata hai
/// (Step 4: UI freeze protection). Page ka DataContext se IsBusy/BusyMessage bind hota hai.
/// </summary>
public partial class LoadingOverlay : UserControl
{
    public LoadingOverlay()
    {
        InitializeComponent();
    }

    public static readonly DependencyProperty IsBusyProperty = DependencyProperty.Register(
        nameof(IsBusy), typeof(bool), typeof(LoadingOverlay), new PropertyMetadata(false));

    public static readonly DependencyProperty MessageProperty = DependencyProperty.Register(
        nameof(Message), typeof(string), typeof(LoadingOverlay), new PropertyMetadata(string.Empty));

    public bool IsBusy
    {
        get => (bool)GetValue(IsBusyProperty);
        set => SetValue(IsBusyProperty, value);
    }

    public string Message
    {
        get => (string)GetValue(MessageProperty);
        set => SetValue(MessageProperty, value);
    }
}
