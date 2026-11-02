namespace BGLFreightFuel.ViewModels;

/// <summary>
/// Sidebar menu entry. Step 1 par sirf navigation shell hai;
/// har menu ka actual page Steps 2-6 me add hoga.
/// </summary>
public class MenuItemViewModel
{
    public required string Name { get; init; }

    public required string Icon { get; init; }

    public string Description { get; init; } = string.Empty;

    /// <summary>Step roadmap me jo module abhi pending hai wo placeholder flagged hai.</summary>
    public bool IsPlaceholder { get; init; } = true;
}
