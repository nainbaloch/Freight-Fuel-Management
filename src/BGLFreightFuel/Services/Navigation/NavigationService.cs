namespace BGLFreightFuel.Services.Navigation;

/// <summary>
/// Page-to-menu navigation (web applyDraft ke navigation ka barabar): Date wise Impact ka
/// Edit Calculator menu kholta hai. MainWindow iske event par SelectedMenuItem set karta hai.
/// </summary>
public interface INavigationService
{
    event Action<string>? MenuRequested;
    void RequestMenu(string menuName);
}

public class NavigationService : INavigationService
{
    public event Action<string>? MenuRequested;
    public void RequestMenu(string menuName) => MenuRequested?.Invoke(menuName);
}

/// <summary>
/// Calculator draft (web applyDraft/consumeDraft ka barabar): Edit se values Calculator me
/// load hoti hain "for reference — change values & Save to add a fresh entry".
/// </summary>
public class CalculatorDraft
{
    public DateOnly? EffectiveDate { get; set; }
    public DateOnly? OldDate { get; set; }
    public DateOnly? NewDate { get; set; }
    public double? OldHsd { get; set; }
    public double? NewHsd { get; set; }
    public double? OldFreight { get; set; }
    public double? ActualFreight { get; set; }
    public double? ImpactPct { get; set; }
}

public interface ICalculatorDraftHolder
{
    CalculatorDraft? Consume();
    void Set(CalculatorDraft draft);
}

public class CalculatorDraftHolder : ICalculatorDraftHolder
{
    private CalculatorDraft? _draft;

    public CalculatorDraft? Consume()
    {
        var d = _draft;
        _draft = null;
        return d;
    }

    public void Set(CalculatorDraft draft) => _draft = draft;
}
