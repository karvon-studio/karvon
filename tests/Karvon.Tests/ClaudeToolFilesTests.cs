using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using Karvon.ViewModels;
using Karvon.Views;
using static Karvon.Tests.UiTests;

namespace Karvon.Tests;

/// <summary>A tool call's file in the Claude panel: its name opens it in Karvon, and a picture Claude read shows under it.</summary>
public class ClaudeToolFilesTests
{
    /// <summary>A 3 × 2 PNG.</summary>
    static readonly byte[] Png = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAMAAAACCAIAAAASFvFNAAAAEElEQVR4nGM4YWMDQQxwFgBOXAeBuVbRxAAAAABJRU5ErkJggg==");

    [AvaloniaFact]
    public async Task A_picture_Claude_read_shows_under_its_call_and_its_name_or_the_picture_opens_it_in_Karvon()
    {
        var (dir, _) = FakeClaude.Workspace();
        var picture = Path.Combine(dir, "picture.png");
        File.WriteAllBytes(picture, Png);
        var vm = new ClaudeViewModel(new Karvon.Services.Settings { ClaudeSandbox = false, StrictSandbox = false }, () => dir, () => null, () => [], () => FakeClaude.Executable);
        List<string> opened = [];
        vm.OpenFileRequested += (path, _) => opened.Add(path);
        var view = new ClaudeView { DataContext = vm };
        var window = new Window { Width = 560, Height = 820, Content = view };
        window.Show();

        vm.Prompt = "look at the picture";
        vm.SendCommand.ExecuteAsync(null).GetAwaiter();
        await WaitUntil(() => !vm.IsRunning && vm.Items.OfType<ToolChatItem>().Any(t => t.IsDone), TimeSpan.FromSeconds(10));
        var read = vm.Items.OfType<ToolChatItem>().Single();
        Assert.Equal(("Read", "picture.png", "Read the image (3 × 2)"), (read.Title, read.Target, read.Summary));
        var shown = Assert.Single(read.Pictures);
        Assert.Equal(("picture.png", "image/png"), (shown.Name, shown.MediaType));
        Assert.Equal(Png, shown.Data);

        // In the panel: the name is a link, and the picture is there, both opening the file in Karvon.
        await WaitUntil(() => Controls<Button>("ToolPicture").Any(), TimeSpan.FromSeconds(5));
        var link = Controls<Button>("ToolFileLink").Single();
        Assert.Equal(picture, ToolTip.GetTip(link));
        link.Command!.Execute(link.CommandParameter);
        var image = Controls<Button>("ToolPicture").Single();
        Assert.NotNull(image.GetVisualDescendants().OfType<Image>().Single().Source);
        image.Command!.Execute(image.CommandParameter);
        Assert.Equal([picture, picture], opened);
        Snapshot(window, "claude-tool-picture");
        window.Close();

        List<T> Controls<T>(string name) where T : Control => [.. view.GetVisualDescendants().OfType<T>().Where(c => c.Name == name && c.IsEffectivelyVisible)];
    }
}
