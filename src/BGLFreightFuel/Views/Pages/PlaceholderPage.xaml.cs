using System.Windows.Controls;

namespace BGLFreightFuel.Views.Pages;

/// <summary>Abhi non-functional menus ke liye navigation placeholder (Step 4 par sirf Dashboard functional hai).</summary>
public partial class PlaceholderPage : UserControl
{
    public string MenuName { get; }

    public PlaceholderPage(string menuName)
    {
        InitializeComponent();
        MenuName = menuName;
        DataContext = this;
    }
}
