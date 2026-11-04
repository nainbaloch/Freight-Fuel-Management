using System.Windows.Controls;

namespace BGLFreightFuel.Views.Pages;

/// <summary>
/// Vehicle Summary menu — aap ki apni fleet ka summary:
/// fixed rent contract (13–18 vehicles, Rs 500,000/mahina), fuel (245L/trip, 2.5 km/L),
/// route (Faisalabad ↔ MLCF Mianwali) aur vehicle capacities (cement bags).
/// </summary>
public partial class VehicleSummaryPage : UserControl
{
    public VehicleSummaryPage()
    {
        InitializeComponent();
    }
}
