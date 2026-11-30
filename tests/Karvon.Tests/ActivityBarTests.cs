using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.LogicalTree;
using Avalonia.VisualTree;
using Karvon.Modules;
using Karvon.ViewModels;
using Karvon.Views;
using static Karvon.Tests.UiTests;

namespace Karvon.Tests;

/// <summary>The side tool groups as VS Code's activity bar: an icon per tool window, a badge, folding to the bar.</summary>
public class ActivityBarTests
{
    static TabItem Tab(Window window, string id) => window.GetVisualDescendants().OfType<TabItem>().Single(t => (string?)t.Tag == id);

    static void Click(Window window, Control control)
    {
        var point = control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), window)!.Value;
        window.MouseDown(point, MouseButton.Left);
        window.MouseUp(point, MouseButton.Left);
    }

    [AvaloniaFact]
    public async Task Side_tool_windows_are_icons_that_fold_their_group_like_vs_code()
    {
        var vm = NewViewModel();
        var window = new MainWindow { DataContext = vm, Width = 1400, Height = 900 };
        window.Show();
        await WaitUntil(() => false, TimeSpan.FromMilliseconds(200));
        var columns = window.FindControl<Grid>("MainGrid")!.ColumnDefinitions;
        var rightTabs = window.FindControl<TabControl>("RightTabs")!;

        // One column of icons at the right edge, however many tool windows: the names are tooltips.
        var solution = Tab(window, ToolWindows.SolutionExplorer);
        var git = Tab(window, ToolWindows.Git);
        var docker = Tab(window, Karvon.Docker.DockerModule.ToolWindowId);
        Assert.Equal(Dock.Right, rightTabs.TabStripPlacement);
        Assert.All(rightTabs.Items.OfType<TabItem>(), t => Assert.Equal(47, t.Bounds.Width));
        Assert.Equal(solution.Bounds.X, docker.Bounds.X);
        Assert.True(docker.Bounds.Y > solution.Bounds.Y);
        Assert.Equal("ToolGit", ToolWindowTabs.IconOf(ToolWindows.GitChanges));
        Assert.True(solution.Classes.Contains("right"));

        // Git Changes counts the changes on its icon.
        vm.GitChangeCount = 3;
        await WaitUntil(() => false, TimeSpan.FromMilliseconds(100));
        var badge = git.GetVisualDescendants().OfType<Border>().Single(b => b.Name == "PART_Badge");
        Assert.True(badge.IsVisible);
        Assert.Equal("3", badge.GetVisualDescendants().OfType<TextBlock>().Single().Text);
        Snapshot(window, "activity-bar");

        // The icon in front, clicked, folds the group to its bar; another icon opens it again, at its width.
        Assert.True(solution.IsSelected);
        var width = columns[4].Width.Value;
        Click(window, solution);
        Assert.True(window.IsCollapsed(DockSide.Right));
        await WaitUntil(() => false, TimeSpan.FromMilliseconds(100));
        Assert.Equal(48, columns[4].Width.Value);
        Assert.False(window.IsToolWindowShowing(ToolWindows.SolutionExplorer));
        Snapshot(window, "activity-bar-folded");
        Click(window, git);
        Assert.False(window.IsCollapsed(DockSide.Right));
        Assert.True(git.IsSelected);
        Assert.Equal(width, columns[4].Width.Value);

        // Folded, a tool window that is asked for opens its group (View > Git Changes, Claude asking for attention).
        Click(window, git);
        Assert.True(window.IsCollapsed(DockSide.Right));
        vm.ShowToolWindow(Karvon.Claude.ClaudeModule.ToolWindowId);
        Assert.False(window.IsCollapsed(DockSide.Right));
        Assert.True(window.IsToolWindowShowing(Karvon.Claude.ClaudeModule.ToolWindowId));

        // Docked at the bottom, a tool window is a named tab again; back at a side, an icon (on the left: the bar at the left edge).
        window.MoveToolWindow(Karvon.Docker.DockerModule.ToolWindowId, DockSide.Bottom);
        Assert.Equal("VsToolTab", ThemeKey(window, docker));
        window.MoveToolWindow(Karvon.Docker.DockerModule.ToolWindowId, DockSide.Left);
        Assert.Equal("VsActivityTab", ThemeKey(window, docker));
        Assert.False(docker.Classes.Contains("right"));
        Assert.True(columns[0].Width.Value > 48);
        window.MoveToolWindow(Karvon.Database.DatabaseModule.ToolWindowId, DockSide.Left);
        await WaitUntil(() => false, TimeSpan.FromMilliseconds(150));
        Snapshot(window, "activity-bar-left");
        window.ResetWindowLayout();
        window.Close();
    }

    [AvaloniaFact]
    public async Task Reset_Window_Layout_is_only_in_the_Tools_menu()
    {
        var vm = NewViewModel();
        var window = new MainWindow { DataContext = vm, Width = 1400, Height = 900 };
        window.Show();
        await WaitUntil(() => false, TimeSpan.FromMilliseconds(200));
        var menus = window.GetLogicalDescendants().OfType<MenuItem>().Where(m => m.Parent is Menu).ToList();
        string[] holding = [.. menus.Where(m => m.GetLogicalDescendants().OfType<MenuItem>().Any(i => i.Header as string == "Reset _Window Layout")).Select(m => (string)m.Header!)];
        Assert.Equal(["_Tools"], holding);

        // A tool window's own menu docks and floats it: nothing there undoes the whole layout.
        var menu = window.ToolTabMenu(Tab(window, ToolWindows.SolutionExplorer), ToolWindows.SolutionExplorer);
        Assert.Equal(["Float", "Dock Left", "Dock Right", "Dock Bottom"], menu.ItemsSource!.OfType<MenuItem>().Select(i => (string)i.Header!));
        window.Close();
    }

    /// <summary>Drags a control (in steps, as a hand does) to a point of the window, and lets it go there.</summary>
    static void Drag(Window window, Control control, Point to)
    {
        var from = control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), window)!.Value;
        window.MouseDown(from, MouseButton.Left);
        for (var step = 1; step <= 6; step++)
            window.MouseMove(from + (to - from) * (step / 6.0), RawInputModifiers.LeftMouseButton);
        window.MouseUp(to, MouseButton.Left);
    }

    static Point At(Window window, Control control, double x, double y) => control.TranslatePoint(new Point(x, y), window)!.Value;

    static string[] Order(TabControl group) => [.. group.Items.OfType<TabItem>().Select(t => (string)t.Tag!)];

    [AvaloniaFact]
    public async Task Tool_windows_are_dragged_into_another_place_on_their_bar_or_another_strip()
    {
        var vm = NewViewModel();
        var window = new MainWindow { DataContext = vm, Width = 1400, Height = 900 };
        window.Show();
        window.ResetWindowLayout();
        await WaitUntil(() => false, TimeSpan.FromMilliseconds(200));
        var rightTabs = window.FindControl<TabControl>("RightTabs")!;
        var bottomTabs = window.FindControl<TabControl>("BottomTabs")!;
        var solution = Tab(window, ToolWindows.SolutionExplorer);
        var docker = Tab(window, Karvon.Docker.DockerModule.ToolWindowId);
        var claude = Tab(window, Karvon.Claude.ClaudeModule.ToolWindowId);
        var agents = Tab(window, Karvon.Claude.AgentsModule.ToolWindowId);
        Assert.Equal(ToolWindows.SolutionExplorer, Order(rightTabs)[0]);
        Assert.True(solution.IsSelected);

        // Docker Explorer's icon, dragged above Solution Explorer's: first on the bar; the window in front stays so.
        Drag(window, docker, At(window, solution, 22, 6));
        Assert.Equal([Karvon.Docker.DockerModule.ToolWindowId, ToolWindows.SolutionExplorer], Order(rightTabs)[..2]);
        Assert.True(solution.IsSelected);
        Assert.False(window.IsCollapsed(DockSide.Right));
        Assert.Equal(Order(rightTabs), vm.Settings.Layout.ToolOrder["Right"]);
        Assert.Equal(DockSide.Right, window.SideOf(Karvon.Docker.DockerModule.ToolWindowId));

        // While it is dragged, a line shows where it would go.
        var marker = window.FindControl<Border>("ToolDropMarker")!;
        var start = At(window, claude, 22, 22);
        window.MouseDown(start, MouseButton.Left);
        window.MouseMove(start + new Point(0, -20), RawInputModifiers.LeftMouseButton);
        window.MouseMove(At(window, docker, 22, 4), RawInputModifiers.LeftMouseButton);
        Assert.True(marker.IsVisible);
        Assert.Equal(39, marker.Width, 1);
        await WaitUntil(() => false, TimeSpan.FromMilliseconds(100));
        Snapshot(window, "activity-bar-dragging");
        window.MouseMove(At(window, claude, 22, 22), RawInputModifiers.LeftMouseButton);
        window.MouseUp(At(window, claude, 22, 22), MouseButton.Left);
        Assert.False(marker.IsVisible);
        Assert.Equal([Karvon.Claude.ClaudeModule.ToolWindowId, Karvon.Claude.AgentsModule.ToolWindowId], Order(rightTabs)[^2..]);

        // Below the last icon is the end of the bar.
        Drag(window, solution, At(window, agents, 22, agents.Bounds.Height + 60));
        Assert.Equal(ToolWindows.SolutionExplorer, Order(rightTabs)[^1]);

        // Dropped between two of the bottom tabs, a tool window goes there, a named tab in front.
        var output = Tab(window, ToolWindows.Output);
        Drag(window, docker, At(window, output, 3, output.Bounds.Height / 2));
        Assert.Equal(DockSide.Bottom, window.SideOf(Karvon.Docker.DockerModule.ToolWindowId));
        Assert.Equal(Order(bottomTabs).ToList().IndexOf(ToolWindows.Output) - 1, Order(bottomTabs).ToList().IndexOf(Karvon.Docker.DockerModule.ToolWindowId));
        Assert.True(docker.IsSelected);
        Assert.Equal("VsToolTab", ThemeKey(window, docker));
        await WaitUntil(() => false, TimeSpan.FromMilliseconds(100));
        Snapshot(window, "activity-bar-reordered");

        // Reset Window Layout: every tab back in its place, in the first order.
        window.ResetWindowLayout();
        Assert.Equal([ToolWindows.SolutionExplorer, ToolWindows.Testing, ToolWindows.Git, ToolWindows.DiagnosticTools, Karvon.Database.DatabaseModule.ToolWindowId, Karvon.Docker.DockerModule.ToolWindowId, Karvon.Servers.ServersModule.ToolWindowId, Karvon.Jira.JiraModule.ToolWindowId, Karvon.Machine.MachineModule.ToolWindowId, Karvon.Kubernetes.KubernetesModule.ToolWindowId, Karvon.Http.HttpModule.ToolWindowId, Karvon.Postman.PostmanModule.ToolWindowId, Karvon.Mcp.McpModule.ToolWindowId, Karvon.Skills.SkillsModule.ToolWindowId, Karvon.CodeMap.CodeMapModule.ToolWindowId, Karvon.Claude.ClaudeModule.ToolWindowId, Karvon.Claude.AgentsModule.ToolWindowId],
            Order(rightTabs));
        Assert.Empty(vm.Settings.Layout.ToolOrder);
        window.Close();
    }

    [AvaloniaFact]
    public async Task Git_and_Testing_are_sets_of_tool_windows_with_a_tab_each_at_their_bottom()
    {
        var vm = NewViewModel();
        var window = new MainWindow { DataContext = vm, Width = 1400, Height = 900 };
        window.Show();
        await WaitUntil(() => false, TimeSpan.FromMilliseconds(200));
        var rightTabs = window.FindControl<TabControl>("RightTabs")!;
        const string pullRequests = Karvon.PullRequests.PullRequestsModule.ToolWindowId, pipelines = Karvon.Pipelines.PipelinesModule.ToolWindowId;

        // One icon each, where the first of their tool windows was; in each, its tool windows as named tabs at the bottom.
        Assert.Equal([ToolWindows.SolutionExplorer, ToolWindows.Testing, ToolWindows.Git, ToolWindows.DiagnosticTools, Karvon.Database.DatabaseModule.ToolWindowId, Karvon.Docker.DockerModule.ToolWindowId, Karvon.Servers.ServersModule.ToolWindowId, Karvon.Jira.JiraModule.ToolWindowId, Karvon.Machine.MachineModule.ToolWindowId, Karvon.Kubernetes.KubernetesModule.ToolWindowId, Karvon.Http.HttpModule.ToolWindowId, Karvon.Postman.PostmanModule.ToolWindowId, Karvon.Mcp.McpModule.ToolWindowId, Karvon.Skills.SkillsModule.ToolWindowId, Karvon.CodeMap.CodeMapModule.ToolWindowId, Karvon.Claude.ClaudeModule.ToolWindowId, Karvon.Claude.AgentsModule.ToolWindowId],
            Order(rightTabs));
        var git = Tab(window, ToolWindows.Git);
        var gitTabs = (TabControl)git.Content!;
        Assert.Equal(Dock.Bottom, gitTabs.TabStripPlacement);
        Assert.Equal([ToolWindows.GitChanges, pullRequests, pipelines], Order(gitTabs));
        Assert.Equal([ToolWindows.TestExplorer, ToolWindows.CoverageResults], Order((TabControl)Tab(window, ToolWindows.Testing).Content!));
        Assert.All(gitTabs.Items.OfType<TabItem>(), t => Assert.Equal("VsToolTab", ThemeKey(window, t)));
        Assert.Equal("ToolGit", ToolWindowTabs.IconOf(ToolWindows.Git));
        Assert.Equal("ToolTests", ToolWindowTabs.IconOf(ToolWindows.Testing));

        // Its icon counts Git Changes' changes.
        vm.GitChangeCount = 4;
        await WaitUntil(() => false, TimeSpan.FromMilliseconds(100));
        Assert.Equal(4, ToolWindowTabs.GetBadge(git));

        // A tool window asked for: its set in front, it in front in the set; a module's view made only then.
        Assert.Empty(window.GetLogicalDescendants().OfType<Karvon.Pipelines.Views.PipelinesView>());
        vm.ShowToolWindow(pullRequests);
        Assert.True(git.IsSelected);
        Assert.True(window.IsToolWindowShowing(pullRequests));
        Assert.True(window.IsToolWindowShowing(ToolWindows.Git));
        Assert.False(window.IsToolWindowShowing(ToolWindows.GitChanges));
        // (The tab's view is the tab's and its tab control's, a logical child of each.)
        Assert.Single(window.GetLogicalDescendants().OfType<Karvon.PullRequests.Views.PullRequestsView>().Distinct());
        // A module asks whether its tool window shows (the Kubernetes window reads only then).
        Assert.True(((IWorkbench)vm).IsToolWindowShowing(pullRequests));
        Assert.False(((IWorkbench)vm).IsToolWindowShowing(Karvon.Kubernetes.KubernetesModule.ToolWindowId));
        Assert.Empty(window.GetLogicalDescendants().OfType<Karvon.Pipelines.Views.PipelinesView>());
        await WaitUntil(() => false, TimeSpan.FromMilliseconds(150));
        Snapshot(window, "tool-set-git");
        gitTabs.SelectedItem = gitTabs.Items.OfType<TabItem>().Single(t => (string?)t.Tag == pipelines);
        Assert.Single(window.GetLogicalDescendants().OfType<Karvon.Pipelines.Views.PipelinesView>().Distinct());
        vm.ShowToolWindow(ToolWindows.CoverageResults);
        Assert.True(window.IsToolWindowShowing(ToolWindows.CoverageResults));
        Assert.True(Tab(window, ToolWindows.Testing).IsSelected);
        await WaitUntil(() => false, TimeSpan.FromMilliseconds(150));
        Snapshot(window, "tool-set-testing");

        // It docks as one: moved by any of its tool windows, all of them go.
        window.MoveToolWindow(ToolWindows.TestExplorer, DockSide.Bottom);
        Assert.Equal(DockSide.Bottom, window.SideOf(ToolWindows.CoverageResults));
        Assert.Equal(DockSide.Bottom, window.SideOf(ToolWindows.Testing));
        Assert.Equal("VsToolTab", ThemeKey(window, Tab(window, ToolWindows.Testing)));

        // The tab in front of each set is remembered.
        vm.ShowToolWindow(pullRequests);
        window.Close();
        await WaitUntil(() => !window.IsVisible, TimeSpan.FromSeconds(10));
        Assert.Equal(ToolWindows.Git, vm.Settings.Layout.SelectedTools["Right"]);
        Assert.Equal(pullRequests, vm.Settings.Layout.SelectedTools[ToolWindows.Git]);
        var second = new MainWindow { DataContext = vm, Width = 1400, Height = 900 };
        second.Show();
        Assert.True(second.IsToolWindowShowing(pullRequests));
        Assert.Equal(DockSide.Bottom, second.SideOf(ToolWindows.TestExplorer));

        // Reset Window Layout: the sets back where they were, their first tabs in front.
        second.ResetWindowLayout();
        Assert.Equal(DockSide.Right, second.SideOf(ToolWindows.Testing));
        Assert.Equal(ToolWindows.Testing, Order(second.FindControl<TabControl>("RightTabs")!)[1]);
        vm.ShowToolWindow(ToolWindows.Git);
        Assert.True(second.IsToolWindowShowing(ToolWindows.GitChanges));
        second.Close();
    }

    [AvaloniaFact]
    public void A_set_with_one_of_its_tool_windows_is_not_made()
    {
        var vm = NewViewModel(s => s.DisabledModules = ["pull-requests", "pipelines"]);
        var window = new MainWindow { DataContext = vm, Width = 1400, Height = 900 };
        window.Show();
        var order = Order(window.FindControl<TabControl>("RightTabs")!);
        Assert.Contains(ToolWindows.GitChanges, order);
        Assert.DoesNotContain(ToolWindows.Git, order);
        Assert.Contains(ToolWindows.Testing, order);
        window.Close();
    }

    [AvaloniaFact]
    public async Task The_bottom_group_minimizes_to_its_tabs_and_on_Auto_Hide_shows_over_the_documents()
    {
        var vm = NewViewModel();
        // Tall enough for every tool window's icon in one column of the right bar (in a lower window they take two).
        var window = new MainWindow { DataContext = vm, Width = 1400, Height = 1000 };
        window.Show();
        await WaitUntil(() => false, TimeSpan.FromMilliseconds(200));
        var grid = window.FindControl<Grid>("LeftGrid")!;
        var rows = grid.RowDefinitions;
        var dock = window.FindControl<Border>("BottomDock")!;
        var minimize = window.FindControl<Button>("BottomMinimizeButton")!;
        var autoHide = window.FindControl<Button>("BottomAutoHideButton")!;
        var splitter = window.FindControl<GridSplitter>("BottomSplitter")!;
        async Task Layout() => await WaitUntil(() => false, TimeSpan.FromMilliseconds(100));
        vm.ShowToolWindow(ToolWindows.Output);
        await Layout();
        Assert.Equal(250, rows[2].Height.Value);
        Assert.Equal("Minimize", ToolTip.GetTip(minimize));
        // The buttons sit at the right of the tabs, on their row (in its middle).
        var output = Tab(window, ToolWindows.Output);
        Assert.InRange(minimize.TranslatePoint(new Point(0, minimize.Bounds.Height / 2), dock)!.Value.Y - output.TranslatePoint(new Point(0, output.Bounds.Height / 2), dock)!.Value.Y, -4, 4);

        // Minimized: its tabs only, the documents taller; a tab opens it again at its height.
        Click(window, minimize);
        await Layout();
        Assert.True(window.IsCollapsed(DockSide.Bottom));
        Assert.InRange(dock.Bounds.Height, 15, 40);
        Assert.False(splitter.IsVisible);
        Assert.False(window.IsToolWindowShowing(ToolWindows.Output));
        Assert.Equal("Restore", ToolTip.GetTip(minimize));
        Assert.True(vm.Settings.Layout.BottomCollapsed);
        Snapshot(window, "bottom-minimized");
        var errors = Tab(window, ToolWindows.ErrorList);
        Click(window, errors);
        await Layout();
        Assert.False(window.IsCollapsed(DockSide.Bottom));
        Assert.True(window.IsToolWindowShowing(ToolWindows.ErrorList));
        Assert.Equal(250, rows[2].Height.Value);

        // Minimized, a tool window asked for opens it; one shown beside Claude's conversation does not.
        Click(window, minimize);
        ((IWorkbench)vm).ShowToolWindowBesideClaude(ToolWindows.FindResults);
        Assert.True(window.IsCollapsed(DockSide.Bottom));
        vm.ShowToolWindow(ToolWindows.Output);
        Assert.False(window.IsCollapsed(DockSide.Bottom));
        Click(window, minimize);
        Click(window, minimize);
        Assert.False(window.IsCollapsed(DockSide.Bottom));

        // Auto Hide: it hides at once, and its pin lies on its side.
        Click(window, autoHide);
        await Layout();
        Assert.True(window.IsAutoHide(DockSide.Bottom));
        Assert.True(window.IsCollapsed(DockSide.Bottom));
        Assert.NotNull(window.FindControl<VsIcon>("BottomAutoHideIcon")!.RenderTransform);
        var documentsHeight = grid.Bounds.Height - dock.Bounds.Height;
        var tabs = dock.Bounds.Height;

        // A tab shows it over the documents, from its tabs up, at its height: the documents keep theirs.
        var terminal = Tab(window, ToolWindows.Terminal);
        Click(window, terminal);
        await Layout();
        Assert.False(window.IsCollapsed(DockSide.Bottom));
        Assert.True(window.IsToolWindowShowing(ToolWindows.Terminal));
        Assert.Equal(0, Grid.GetRow(dock));
        Assert.Equal(250, dock.Bounds.Height);
        Assert.Equal(grid.Bounds.Height, dock.Bounds.Bottom, 1);
        Assert.Equal(tabs, rows[2].ActualHeight, 1);
        Assert.Equal(documentsHeight, grid.Bounds.Height - rows[2].ActualHeight, 1);
        Snapshot(window, "bottom-auto-hide");

        // A click in it keeps it; a click outside, in the documents, hides it.
        Click(window, terminal);
        Assert.False(window.IsCollapsed(DockSide.Bottom));
        var outside = grid.TranslatePoint(new Point(grid.Bounds.Width - 20, 20), window)!.Value;
        window.MouseDown(outside, MouseButton.Left);
        window.MouseUp(outside, MouseButton.Left);
        Assert.True(window.IsCollapsed(DockSide.Bottom));
        await Layout();
        Assert.Equal(2, Grid.GetRow(dock));

        // A tool window asked for shows over the documents too, and the focus going elsewhere hides it.
        vm.ShowToolWindow(ToolWindows.Output);
        await Layout();
        Assert.True(window.IsToolWindowShowing(ToolWindows.Output));
        Assert.Equal("Hide", ToolTip.GetTip(minimize));
        var box = window.GetVisualDescendants().OfType<TextBox>().First(t => t.IsEffectivelyVisible && !dock.IsVisualAncestorOf(t));
        Assert.True(box.Focus());
        Assert.True(window.IsCollapsed(DockSide.Bottom));

        // Remembered: on Auto Hide it starts hidden, with the height it shows at.
        window.Close();
        await WaitUntil(() => !window.IsVisible, TimeSpan.FromSeconds(10));
        Assert.True(vm.Settings.Layout.BottomAutoHide);
        Assert.Equal(250, vm.Settings.Layout.BottomHeight);
        var second = new MainWindow { DataContext = vm, Width = 1400, Height = 900 };
        second.Show();
        await Layout();
        Assert.True(second.IsAutoHide(DockSide.Bottom));
        Assert.True(second.IsCollapsed(DockSide.Bottom));

        // Unpinned again, it is docked open at its height.
        Click(second, second.FindControl<Button>("BottomAutoHideButton")!);
        await Layout();
        Assert.False(second.IsAutoHide(DockSide.Bottom));
        Assert.False(second.IsCollapsed(DockSide.Bottom));
        Assert.Equal(250, second.FindControl<Grid>("LeftGrid")!.RowDefinitions[2].Height.Value);
        Assert.True(second.FindControl<GridSplitter>("BottomSplitter")!.IsVisible);
        Assert.False(vm.Settings.Layout.BottomAutoHide);

        // Reset Window Layout docks it open.
        Click(second, second.FindControl<Button>("BottomAutoHideButton")!);
        second.ResetWindowLayout();
        Assert.False(second.IsAutoHide(DockSide.Bottom));
        Assert.False(second.IsCollapsed(DockSide.Bottom));
        second.Close();
    }

    static string ThemeKey(Window window, TabItem item) =>
        ReferenceEquals(item.Theme, window.FindResource("VsActivityTab")) ? "VsActivityTab" : ReferenceEquals(item.Theme, window.FindResource("VsToolTab")) ? "VsToolTab" : "?";
}
