using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Karvon.Views;
using static Karvon.Tests.UiTests;

namespace Karvon.Tests;

/// <summary>A window opening a solution says it is getting ready, over what is not yet, until it is.</summary>
public class OpeningTests
{
    [AvaloniaFact]
    public async Task A_solution_opens_behind_a_loader_that_goes_once_it_is_ready()
    {
        var dir = Directory.CreateTempSubdirectory("karvon-opening-").FullName;
        File.WriteAllText(Path.Combine(dir, "notes.txt"), "one\n");
        var vm = NewViewModel();
        var window = new MainWindow { DataContext = vm, Width = 1200, Height = 800 };
        window.Show();
        var overlay = window.FindControl<Border>("LoadingOverlay")!;
        Assert.False(overlay.IsVisible);

        // What the window showed as it began (a small folder opens at once).
        var (shown, text) = (false, "");
        vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(vm.IsLoading) && vm.IsLoading)
                (shown, text) = (overlay.IsVisible, vm.LoadingText);
        };
        await vm.OpenSolutionAsync(dir);
        Assert.True(shown);
        Assert.Equal($"Opening {Path.GetFileName(dir)}...", text);
        Assert.False(vm.IsLoading);
        Assert.False(overlay.IsVisible);
        Assert.NotNull(vm.Solution);
        window.Close();
    }
}
