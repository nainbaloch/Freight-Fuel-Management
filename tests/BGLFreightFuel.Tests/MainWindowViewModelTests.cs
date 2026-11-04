using BGLFreightFuel.ViewModels;
using FluentAssertions;
using Xunit;

namespace BGLFreightFuel.Tests;

public class MainWindowViewModelTests
{
    private static MainWindowViewModel CreateViewModel() => new();

    [Fact]
    public void AppTitle_Should_Contain_Product_Name()
    {
        var vm = CreateViewModel();

        vm.AppTitle.Should().Contain("BGL Freight & Fuel Monitoring System");
        vm.Publisher.Should().Be("Bridgeline Global Logistics Pvt Ltd");
    }

    [Fact]
    public void Menu_Should_Contain_Exactly_Thirteen_Approved_Items()
    {
        var vm = CreateViewModel();

        vm.MenuItems.Should().HaveCount(13);
        vm.MenuItems.Select(m => m.Name).Should().BeEquivalentTo(new[]
        {
            "Dashboard", "Calculator", "Freight Rates", "Fuel / Diesel", "Freight Recommendation", "Daily Impact", "Freight Impact", "Vehicle Summary",
            "Reports", "Email", "Automation", "Settings", "Backup",
        });
    }

    [Fact]
    public void Selecting_Menu_Item_Should_Update_Status_Text()
    {
        var vm = CreateViewModel();

        vm.SelectedMenuItem = vm.MenuItems.First(m => m.Name == "Fuel / Diesel");

        vm.StatusText.Should().Contain("Fuel / Diesel").And.Contain("HSD");
    }

    [Fact]
    public void Clearing_Selection_Should_Reset_Status_To_Ready()
    {
        var vm = CreateViewModel();
        vm.SelectedMenuItem = vm.MenuItems[0];

        vm.SelectedMenuItem = null;

        vm.StatusText.Should().Be("Ready");
    }
}
