using System.Collections.Concurrent;
using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Media;

namespace Karvon.Views;

/// <summary>
/// 16x16 vector icons in the style of Visual Studio 2022's dark theme (drawn for Karvon, not copied).
/// Monochrome glyphs take the inherited Foreground; colored ones use VS's icon palette.
/// Disabled controls render their icons dimmed, like VS toolbars.
/// </summary>
public sealed class VsIcon : Control
{
    public static readonly StyledProperty<string?> KindProperty = AvaloniaProperty.Register<VsIcon, string?>(nameof(Kind));

    public static readonly StyledProperty<IBrush?> ForegroundProperty = TextElement.ForegroundProperty.AddOwner<VsIcon>();

    /// <summary>A secret's reveal toggle's icon: the eye crossed out while it is hidden, open while it shows.</summary>
    public static readonly Avalonia.Data.Converters.IValueConverter EyeKind =
        new Avalonia.Data.Converters.FuncValueConverter<bool?, string>(shown => shown == true ? "Eye" : "EyeOff");

    static VsIcon()
    {
        AffectsRender<VsIcon>(KindProperty, ForegroundProperty, IsEffectivelyEnabledProperty);
        WidthProperty.OverrideDefaultValue<VsIcon>(16);
        HeightProperty.OverrideDefaultValue<VsIcon>(16);
        VerticalAlignmentProperty.OverrideDefaultValue<VsIcon>(Avalonia.Layout.VerticalAlignment.Center);
    }

    /// <summary>Every icon kind, for the gallery test.</summary>
    public static IReadOnlyList<string> AllKinds { get; } =
    [
        "Open", "Save", "SaveAll", "Undo", "Redo", "Build", "Chevron", "Start", "StartNoDebug", "Stop", "Pause", "Restart",
        "StepInto", "StepOver", "StepOut", "RunAll", "DebugTests", "RunFailed", "Breakpoint", "Sync", "Refresh", "CollapseAll", "Search",
        "Close", "Pin", "Plus", "Minus", "Trash", "Discard", "Fetch", "Pull", "Push", "GitSync", "Branch", "Pencil",
        "Method", "Field", "Local", "Property", "Class", "Struct", "Interface", "Enum", "EnumMember", "Event", "Namespace",
        "Keyword", "Snippet", "Constant", "TypeParameter", "Operator", "ClearAll",
        "Error", "Warning", "Info", "Ok", "Pending", "Running", "Solution", "Folder", "FolderOpen", "PropertiesFolder", "WebFolder", "Project",
        "Dependencies", "Package", "Framework", "cs", "razor", "css", "js", "json", "xml", "html", "sql", "md", "proto",
        "yaml", "image", "binary", "file", "CloneRepository", "OpenProject", "NewProject", "FsProject", "VbProject", "ArrowRight",
        "Claude", "History", "Send", "Copy", "Eye", "EyeOff", "Attach", "Hand", "CodeBrackets", "PlanDoc", "Bolt", "Gauge", "Plug", "Check", "Settings",
        "Sparkle", "FileCode", "ChevronUp", "GitCommit", "Repo", "Globe", "User", "ShieldOff", "Remote", "Telegram", "HotReload",
        "Docker", "DockerContainer", "DockerStack", "DockerImage", "DockerVolume", "DockerNetwork", "DockerPlay", "DockerStop", "DockerRestart",
        "DockerPause", "DockerDelete", "DockerMore", "DockerLink", "DockerBack", "DockerTerminal", "DockerLogs", "DockerStats", "DockerInspect",
        "ToolExplorer", "ToolTests", "ToolGit", "ToolDatabase", "ToolErrors", "ToolOutput", "ToolFind", "ToolLocals", "ToolCallStack", "ToolImmediate", "ToolCoverage", "ToolTerminal",
        "ToolServers", "ToolMcp", "ToolSkills", "ToolJira", "ToolPorts", "ToolMachine", "Processes", "Activity", "Disk", "FileImage", "FileVideo", "FileAudio", "MiniPlayer", "Expand", "ToolPipelines", "ToolPullRequests", "ToolKubernetes", "ToolEndpoints", "ToolPostman",
        "PullRequest", "PullRequestDraft", "PullRequestMerged", "PullRequestClosed", "Comment",
        "Download", "AddBox", "FolderLine", "FolderOpenLine", "More", "ErrorLine", "WarningLine", "CheckCircle", "Table", "Diagram", "AgentMap", "PageFirst", "PagePrevious", "PageNext", "PageLast",
        "Key", "Chip", "InlineCompletions", "OpenExternal", "InfoLine", "Phone", "Moon", "ArrowLeft", "Filter",
        "WindowMinimize", "WindowMaximize", "WindowRestore", "WindowClose",
    ];

    public string? Kind
    {
        get => GetValue(KindProperty);
        set => SetValue(KindProperty, value);
    }

    public IBrush? Foreground
    {
        get => GetValue(ForegroundProperty);
        set => SetValue(ForegroundProperty, value);
    }

    // VS 2022 dark icon palette.
    static readonly Color Blue = Color.Parse("#75BEFF");
    static readonly Color Green = Color.Parse("#89D185");
    static readonly Color Red = Color.Parse("#F48771");
    static readonly Color ErrorRed = Color.Parse("#F14C4C");
    static readonly Color Yellow = Color.Parse("#CCA700");
    static readonly Color Folder = Color.Parse("#DCB67A");
    static readonly Color FolderDark = Color.Parse("#B8935A");
    static readonly Color Purple = Color.Parse("#B180D7");
    static readonly Color Gray = Color.Parse("#C5C5C5");
    static readonly Color Page = Color.Parse("#C5C5C5");

    const string PullRequestPath = "M6 3a3 3 0 1 0 0 6a3 3 0 1 0 0-6z M18 15a3 3 0 1 0 0 6a3 3 0 1 0 0-6z M13 6h3a2 2 0 0 1 2 2v7 M6 9v12";

    static readonly ConcurrentDictionary<string, Geometry> Geometries = new();

    static Geometry G(string data) => Geometries.GetOrAdd(data, Geometry.Parse);

    public override void Render(DrawingContext dc)
    {
        if (Kind is not { } kind || Bounds.Width <= 0)
            return;
        var scale = Math.Min(Bounds.Width, Bounds.Height) / 16;
        var offset = new Point((Bounds.Width - 16 * scale) / 2, (Bounds.Height - 16 * scale) / 2);
        using var transform = dc.PushTransform(Matrix.CreateScale(scale, scale) * Matrix.CreateTranslation(offset.X, offset.Y));
        using var opacity = IsEffectivelyEnabled ? default(DrawingContext.PushedState?) : dc.PushOpacity(0.4);
        var fg = (Foreground as ISolidColorBrush)?.Color ?? Gray;
        Draw(dc, kind, fg);
    }

    static void Fill(DrawingContext dc, string data, Color color) => dc.DrawGeometry(new SolidColorBrush(color), null, G(data));

    static void Stroke(DrawingContext dc, string data, Color color, double width = 1.3, PenLineCap cap = PenLineCap.Round) =>
        dc.DrawGeometry(null, new Pen(new SolidColorBrush(color), width, lineCap: cap, lineJoin: PenLineJoin.Round), G(data));

    /// <summary>A colored rounded label with 1-3 letters, as on VS file and project icons.</summary>
    /// <summary>A Lucide-style outline drawn on its 24-unit grid, scaled to the icon's 16.</summary>
    static void Line(DrawingContext dc, string data, Color color, double width)
    {
        using var scale = dc.PushTransform(Matrix.CreateScale(16 / 24.0, 16 / 24.0));
        dc.DrawGeometry(null, new Pen(new SolidColorBrush(color), width, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round), G(data));
    }

    static void Label(DrawingContext dc, string text, Color background, Rect rect)
    {
        dc.DrawRectangle(new SolidColorBrush(background), null, rect, 1.5, 1.5);
        // As large as the badge allows, so "C#" stays readable at 16 px (about 7.5 px on screen).
        var size = text.Length > 2 ? 5.8 : text.Length == 2 ? 7.6 : 9.5;
        var ft = new FormattedText(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
            new Typeface("Inter", FontStyle.Normal, FontWeight.Bold), size, Brushes.White);
        dc.DrawText(ft, new Point(rect.X + (rect.Width - ft.Width) / 2, rect.Y + (rect.Height - ft.Height) / 2));
    }

    /// <summary>A page with a folded corner and a colored label, like VS's file icons.</summary>
    static void FileIcon(DrawingContext dc, string? text, Color color)
    {
        Fill(dc, "M3,0.5 L9.5,0.5 L13.5,4.5 L13.5,15.5 L3,15.5 Z M4,1.5 L4,14.5 L12.5,14.5 L12.5,5.5 L8.5,5.5 L8.5,1.5 Z", Page);
        Fill(dc, "M9.5,1.9 L12.1,4.5 L9.5,4.5 Z", Page);
        if (text is not null)
            Label(dc, text, color, new Rect(0, 6, 13, 10));
    }

    static void FolderIcon(DrawingContext dc, bool open)
    {
        if (open)
        {
            Fill(dc, "M0.5,2.5 L5.5,2.5 L7,4 L13.5,4 L13.5,6.5 L3.5,6.5 L0.5,13 Z", FolderDark);
            Fill(dc, "M3.5,7 L15.5,7 L12.5,13.5 L0.5,13.5 Z", Folder);
        }
        else
        {
            Fill(dc, "M0.5,2.5 L5.5,2.5 L7,4 L15.5,4 L15.5,13.5 L0.5,13.5 Z", Folder);
            Fill(dc, "M0.5,5.5 L15.5,5.5 L15.5,6.3 L0.5,6.3 Z", FolderDark);
        }
    }

    static void Floppy(DrawingContext dc, Color color, double x, double y, double s)
    {
        using var t = dc.PushTransform(Matrix.CreateScale(s, s) * Matrix.CreateTranslation(x, y));
        Fill(dc, "M1.5,1.5 L12,1.5 L14.5,4 L14.5,14.5 L1.5,14.5 Z M4.5,2.5 L10.5,2.5 L10.5,5.5 L4.5,5.5 Z M3.5,8.5 L12.5,8.5 L12.5,13.5 L3.5,13.5 Z", color);
        Fill(dc, "M4.5,9.5 L11.5,9.5 L11.5,12.5 L4.5,12.5 Z", Color.Parse("#E8E8E8"));
    }

    /// <summary>VS's isometric cube (methods purple, fields blue).</summary>
    static void Cube(DrawingContext dc, Color front, Color side, Color top)
    {
        Fill(dc, "M1.5,4.8 L8,8.2 L8,15 L1.5,11.6 Z", front);
        Fill(dc, "M8,8.2 L14.5,4.8 L14.5,11.6 L8,15 Z", side);
        Fill(dc, "M1.5,4.8 L8,1.4 L14.5,4.8 L8,8.2 Z", top);
    }

    static void Draw(DrawingContext dc, string kind, Color fg)
    {
        switch (kind)
        {
            // ---- Standard toolbar --------------------------------------------------------------------------
            case "Open":
                FolderIcon(dc, open: true);
                break;
            case "Save":
                Floppy(dc, Blue, 0, 0, 1);
                break;
            case "SaveAll":
                Floppy(dc, Color.Parse("#4A86C5"), 4, 0, 0.75);
                Floppy(dc, Blue, 0, 4, 0.75);
                break;
            case "Undo":
                Stroke(dc, "M5,6.5 L10.5,6.5 C12.8,6.5 14,8.2 14,10 C14,11.8 12.8,13.5 10.5,13.5 L6.5,13.5", fg, 1.6);
                Fill(dc, "M1.5,6.5 L5.8,2.8 L5.8,10.2 Z", fg);
                break;
            case "Redo":
                Stroke(dc, "M11,6.5 L5.5,6.5 C3.2,6.5 2,8.2 2,10 C2,11.8 3.2,13.5 5.5,13.5 L9.5,13.5", fg, 1.6);
                Fill(dc, "M14.5,6.5 L10.2,2.8 L10.2,10.2 Z", fg);
                break;
            case "Build":
                Fill(dc, "M1.5,9.5 L3.5,9.5 L3.5,12.5 L12.5,12.5 L12.5,9.5 L14.5,9.5 L14.5,14.5 L1.5,14.5 Z", Gray);
                Fill(dc, "M6.8,1.5 L9.2,1.5 L9.2,6.5 L11.8,6.5 L8,10.5 L4.2,6.5 L6.8,6.5 Z", Blue);
                break;
            case "Chevron":
                Stroke(dc, "M4.5,6.5 L8,10 L11.5,6.5", fg, 1.3);
                break;

            // ---- Debug ---------------------------------------------------------------------------------------
            case "Start":
                Fill(dc, "M4,2 L13.5,8 L4,14 Z", Green);
                break;
            case "StartNoDebug":
                Stroke(dc, "M4.5,2.8 L12.8,8 L4.5,13.2 Z", Green, 1.4, PenLineCap.Flat);
                break;
            case "Stop":
                Fill(dc, "M3.5,3.5 L12.5,3.5 L12.5,12.5 L3.5,12.5 Z", Red);
                break;
            case "Pause":
                Fill(dc, "M3.5,2.5 L6.5,2.5 L6.5,13.5 L3.5,13.5 Z M9.5,2.5 L12.5,2.5 L12.5,13.5 L9.5,13.5 Z", Blue);
                break;
            case "Restart":
                Stroke(dc, "M13,8.5 A5,5 0 1 1 8,3.5", Green, 1.8);
                Fill(dc, "M7.5,0.5 L11.5,3.5 L7.5,6.5 Z", Green);
                break;
            case "StepInto":
                Stroke(dc, "M8,1.5 L8,8", Blue, 1.8);
                Fill(dc, "M4.5,6.5 L11.5,6.5 L8,10.5 Z", Blue);
                Fill(dc, "M6.3,13 A1.7,1.7 0 1 0 9.7,13 A1.7,1.7 0 1 0 6.3,13 Z", Blue);
                break;
            case "StepOut":
                Stroke(dc, "M8,10 L8,4", Blue, 1.8);
                Fill(dc, "M4.5,5 L11.5,5 L8,1 Z", Blue);
                Fill(dc, "M6.3,13.5 A1.7,1.7 0 1 0 9.7,13.5 A1.7,1.7 0 1 0 6.3,13.5 Z", Blue);
                break;
            case "StepOver":
                Stroke(dc, "M2.5,9 C2.5,3 12,2.5 12.5,7.5", Blue, 1.8);
                Fill(dc, "M9.5,6.5 L15,6.5 L12.5,10.5 Z", Blue);
                Fill(dc, "M6.3,13 A1.7,1.7 0 1 0 9.7,13 A1.7,1.7 0 1 0 6.3,13 Z", Blue);
                break;
            case "RunAll":
                Fill(dc, "M1,2.5 L8,8 L1,13.5 Z M8,2.5 L15,8 L8,13.5 Z", Green);
                break;
            case "DebugTests":
                Fill(dc, "M1,2 L10.5,8 L1,14 Z", Green);
                Fill(dc, "M12,8.5 A3.5,3.5 0 1 0 12,15.5 A3.5,3.5 0 1 0 12,8.5 Z", Color.Parse("#E51400"));
                break;
            case "RunFailed":
                Fill(dc, "M1,2.5 L9,8 L1,13.5 Z", Green);
                Fill(dc, "M12,6 A4,4 0 1 0 12,14 A4,4 0 1 0 12,6 Z M10.3,8.3 L12,10 L13.7,8.3 L14.4,9 L12.7,10.7 L12.7,9.3 L14.4,11 L13.7,11.7 L12,10 L10.3,11.7 L9.6,11 L11.3,9.3 L9.6,9 Z", ErrorRed);
                break;
            case "Breakpoint":
                Fill(dc, "M8,2.5 A5.5,5.5 0 1 0 8,13.5 A5.5,5.5 0 1 0 8,2.5 Z", Color.Parse("#E51400"));
                break;

            // ---- Tool windows --------------------------------------------------------------------------------
            case "Sync":
                Stroke(dc, "M2,5 L13,5 M10.5,2.5 L13,5 L10.5,7.5 M14,11 L3,11 M5.5,8.5 L3,11 L5.5,13.5", fg, 1.3);
                break;
            case "Refresh":
                Stroke(dc, "M13.2,7 A5.2,5.2 0 1 0 12,11.2", Blue, 1.6);
                Fill(dc, "M10.5,6.5 L15,6.5 L15,2 Z", Blue);
                break;
            case "CollapseAll":
                Stroke(dc, "M5,2 L14,2 L14,11", fg, 1.1, PenLineCap.Square);
                Stroke(dc, "M2,5 L11,5 L11,14 L2,14 Z", fg, 1.1, PenLineCap.Square);
                Stroke(dc, "M4.5,9.5 L8.5,9.5", fg, 1.3);
                break;
            case "Search":
                Stroke(dc, "M14,6.5 A4,4 0 1 0 6,6.5 A4,4 0 1 0 14,6.5 Z M7.2,9.3 L2,14.5", fg, 1.4);
                break;
            case "Close":
                Stroke(dc, "M4.5,4.5 L11.5,11.5 M11.5,4.5 L4.5,11.5", fg, 1.3);
                break;
            case "Pin":
                Stroke(dc, "M5.5,2.5 L10.5,2.5 M6.5,2.5 L6.5,8 M9.5,2.5 L9.5,8 M4,8.5 L12,8.5 M8,8.5 L8,14", fg, 1.2);
                break;
            case "Plus":
                Stroke(dc, "M8,3 L8,13 M3,8 L13,8", fg, 1.4);
                break;
            case "Minus":
                Stroke(dc, "M3,8 L13,8", fg, 1.4);
                break;
            case "Trash":
                Stroke(dc, "M2.5,4.5 L13.5,4.5 M6,4.5 L6,2.5 L10,2.5 L10,4.5 M4,4.5 L5,14 L11,14 L12,4.5 M6.8,7 L6.8,11.5 M9.2,7 L9.2,11.5", fg, 1.2);
                break;
            case "Discard":
                Stroke(dc, "M5,5.5 L10.5,5.5 C12.6,5.5 14,7.2 14,9.2 C14,11.3 12.6,13 10.5,13 L6,13", fg, 1.4);
                Fill(dc, "M2,5.5 L5.5,2.5 L5.5,8.5 Z", fg);
                break;

            // ---- Git -----------------------------------------------------------------------------------------
            case "Fetch":
                Stroke(dc, "M8,1.5 L8,3 M8,5 L8,6.5 M8,8.5 L8,9.5", Blue, 1.6, PenLineCap.Flat);
                Fill(dc, "M4.5,9 L11.5,9 L8,12.5 Z", Blue);
                Stroke(dc, "M3,14.5 L13,14.5", fg, 1.3);
                break;
            case "Pull":
                Stroke(dc, "M8,1.5 L8,9.5", Blue, 1.8);
                Fill(dc, "M4.5,8.5 L11.5,8.5 L8,12.5 Z", Blue);
                Stroke(dc, "M3,14.5 L13,14.5", fg, 1.3);
                break;
            case "Push":
                Stroke(dc, "M8,12.5 L8,5", Blue, 1.8);
                Fill(dc, "M4.5,5.5 L11.5,5.5 L8,1.5 Z", Blue);
                Stroke(dc, "M3,14.5 L13,14.5", fg, 1.3);
                break;
            case "GitSync":
                Stroke(dc, "M5,13 L5,4", Blue, 1.6);
                Fill(dc, "M2,5 L8,5 L5,1.5 Z", Blue);
                Stroke(dc, "M11,3 L11,12", Blue, 1.6);
                Fill(dc, "M8,11 L14,11 L11,14.5 Z", Blue);
                break;
            case "Branch":
                Stroke(dc, "M5,4.5 L5,11.5 M11,5.5 C11,9 5,7.5 5,11", fg, 1.2);
                Stroke(dc, "M5,1.8 A1.6,1.6 0 1 0 5,5 A1.6,1.6 0 1 0 5,1.8 Z M11,2.6 A1.6,1.6 0 1 0 11,5.8 A1.6,1.6 0 1 0 11,2.6 Z M5,11 A1.6,1.6 0 1 0 5,14.2 A1.6,1.6 0 1 0 5,11 Z", fg, 1.1);
                break;
            case "Pencil":
                Stroke(dc, "M2.5,13.5 L3.2,10.3 L10.8,2.7 L13.3,5.2 L5.7,12.8 Z M9.3,4.2 L11.8,6.7", fg, 1.1);
                break;

            // ---- Code elements (IntelliSense) ------------------------------------------------------------------
            case "Method":
                Cube(dc, Color.Parse("#B180D7"), Color.Parse("#8A5DB0"), Color.Parse("#D4B7EC"));
                break;
            case "Field":
                Cube(dc, Color.Parse("#75BEFF"), Color.Parse("#3E8DD6"), Color.Parse("#B3DCFF"));
                break;
            case "Local":
                Stroke(dc, "M3,5.5 L13,5.5 L13,13.5 L3,13.5 Z", Blue, 1.4);
                Stroke(dc, "M5.5,8.5 L10.5,8.5 M5.5,11 L8.5,11", Blue, 1.1);
                break;
            case "Property":
                Stroke(dc, "M2.5,13.5 L8,8", Gray, 2.4);
                Fill(dc, "M10.8,1.6 A4,4 0 1 0 14.4,5.2 L12.2,5.6 L10.4,3.8 Z", Gray);
                break;
            case "Class":
                Fill(dc, "M1.5,1.5 L7,1.5 L7,7 L1.5,7 Z M9,6 L14.5,6 L14.5,11.5 L9,11.5 Z M3,9.5 L7.5,9.5 L7.5,14.5 L3,14.5 Z", Color.Parse("#E8AB53"));
                Stroke(dc, "M4.25,7 L4.25,9.5 M7,4.25 L11.75,4.25 L11.75,6", Color.Parse("#E8AB53"), 1.1);
                break;
            case "Struct":
                Fill(dc, "M1.5,3 L7,3 L7,8.5 L1.5,8.5 Z M9,3 L14.5,3 L14.5,8.5 L9,8.5 Z M5,10 L11,10 L11,14.5 L5,14.5 Z", Blue);
                break;
            case "Interface":
                Stroke(dc, "M11,2.5 A3.5,3.5 0 1 0 11,9.5 A3.5,3.5 0 1 0 11,2.5 Z", Blue, 1.8);
                Stroke(dc, "M7.6,6 L1.5,6", Blue, 1.8);
                break;
            case "Enum":
                Fill(dc, "M1.5,2.5 L9,2.5 L9,7.5 L1.5,7.5 Z", Color.Parse("#E8AB53"));
                Stroke(dc, "M4,10 L14.5,10 M4,13 L14.5,13", Color.Parse("#E8AB53"), 1.5);
                break;
            case "EnumMember":
                Fill(dc, "M1.5,6 L14.5,6 L14.5,11 L1.5,11 Z", Blue);
                Stroke(dc, "M4,8.5 L12,8.5", Color.Parse("#222225"), 1.2);
                break;
            case "Event":
                Fill(dc, "M9,1 L3,9 L7.5,9 L6,15 L13,6 L8.5,6 Z", Color.Parse("#E8AB53"));
                break;
            case "Namespace":
                Stroke(dc, "M6,2 C3.5,2 4.5,7 2,8 C4.5,9 3.5,14 6,14 M10,2 C12.5,2 11.5,7 14,8 C11.5,9 12.5,14 10,14", Gray, 1.3);
                break;
            case "Keyword":
                Stroke(dc, "M2,3.5 L14,3.5 L14,12.5 L2,12.5 Z", Gray, 1.1);
                Stroke(dc, "M4.5,6.5 L11.5,6.5 M4.5,9.5 L9,9.5", Gray, 1.2);
                break;
            case "Snippet":
                dc.DrawGeometry(null, new Pen(new SolidColorBrush(Gray), 1.1, new DashStyle([2, 1.5], 0)), G("M2,3.5 L14,3.5 L14,12.5 L2,12.5 Z"));
                Stroke(dc, "M4.5,8 L11.5,8", Gray, 1.2);
                break;
            case "Constant":
                Stroke(dc, "M2,3.5 L14,3.5 L14,12.5 L2,12.5 Z", Gray, 1.1);
                Stroke(dc, "M5,6.8 L11,6.8 M5,9.6 L11,9.6", Gray, 1.3);
                break;
            case "TypeParameter":
                Stroke(dc, "M4.5,3 L1.5,8 L4.5,13 M11.5,3 L14.5,8 L11.5,13 M5.5,4.5 L10.5,4.5 M8,4.5 L8,12", Gray, 1.2);
                break;
            case "Operator":
                Stroke(dc, "M5,2 L5,8 M2,5 L8,5 M9,12 L14,12", Gray, 1.4);
                break;
            case "ClearAll":
                Stroke(dc, "M2,4 L9,4 M2,7.5 L7,7.5 M2,11 L6,11", fg, 1.3);
                Stroke(dc, "M9.5,8.5 L14,13 M14,8.5 L9.5,13", Color.Parse("#F48771"), 1.4);
                break;

            // ---- Status / severity ---------------------------------------------------------------------------
            case "Error":
                Fill(dc, "M8,1 A7,7 0 1 0 8,15 A7,7 0 1 0 8,1 Z M5.3,4.3 L8,7 L10.7,4.3 L11.7,5.3 L9,8 L11.7,10.7 L10.7,11.7 L8,9 L5.3,11.7 L4.3,10.7 L7,8 L4.3,5.3 Z", ErrorRed);
                break;
            case "Warning":
                Fill(dc, "M8,1 L15.5,14.5 L0.5,14.5 Z M7.2,5.2 L8.8,5.2 L8.8,10 L7.2,10 Z M7.2,11.2 L8.8,11.2 L8.8,12.8 L7.2,12.8 Z", Yellow);
                break;
            case "Info":
                Fill(dc, "M8,1 A7,7 0 1 0 8,15 A7,7 0 1 0 8,1 Z M7.2,6.5 L8.8,6.5 L8.8,12 L7.2,12 Z M7.2,3.8 L8.8,3.8 L8.8,5.4 L7.2,5.4 Z", Color.Parse("#3794FF"));
                break;
            case "Pending":
                Stroke(dc, "M8,2 A6,6 0 1 0 8,14 A6,6 0 1 0 8,2 Z", Color.Parse("#8A8A8A"), 1.6);
                break;
            case "Running":
                Stroke(dc, "M8,2 A6,6 0 1 0 8,14 A6,6 0 1 0 8,2 Z", Color.Parse("#3B4A5A"), 1.8);
                Stroke(dc, "M8,2 A6,6 0 0 1 14,8", Color.Parse("#3794FF"), 1.8);
                break;
            case "Ok":
                Fill(dc, "M8,1 A7,7 0 1 0 8,15 A7,7 0 1 0 8,1 Z M4.4,8.3 L6.9,10.8 L11.7,5.7 L10.6,4.7 L6.9,8.7 L5.5,7.2 Z", Green);
                break;

            // ---- Solution Explorer ---------------------------------------------------------------------------
            case "Solution":
                Fill(dc, "M1.5,2.5 L14.5,2.5 L14.5,13.5 L1.5,13.5 Z M2.5,5.5 L2.5,12.5 L13.5,12.5 L13.5,5.5 Z", Purple);
                Fill(dc, "M4,7 L7.5,7 L7.5,11 L4,11 Z M8.5,7 L12,7 L12,11 L8.5,11 Z", Purple);
                break;
            case "SolutionFolder":
            case "Folder":
            case "DependencyGroup":
                FolderIcon(dc, open: false);
                break;
            case "FolderOpen":
                FolderIcon(dc, open: true);
                break;
            case "PropertiesFolder":
                FolderIcon(dc, open: false);
                Stroke(dc, "M8.5,13 L12.5,9 M11.5,8 A2,2 0 1 0 13.5,10", Color.Parse("#6B5A3A"), 1.4);
                break;
            case "WebFolder":
                FolderIcon(dc, open: false);
                Stroke(dc, "M11,7.5 A3,3 0 1 0 11,13.5 A3,3 0 1 0 11,7.5 Z M8,10.5 L14,10.5 M11,7.5 C9.5,9 9.5,12 11,13.5 C12.5,12 12.5,9 11,7.5", Color.Parse("#2B6CB0"), 0.9);
                break;
            case "Project":
            case "ProjectReference":
                Fill(dc, "M0.5,0.5 L15.5,0.5 L15.5,15.5 L0.5,15.5 Z M1.5,1.5 L1.5,14.5 L14.5,14.5 L14.5,1.5 Z", Color.Parse("#388A34"));
                Label(dc, "C#", Color.Parse("#388A34"), new Rect(2.5, 2.5, 11, 11));
                break;
            case "FsProject":
                Fill(dc, "M0.5,0.5 L15.5,0.5 L15.5,15.5 L0.5,15.5 Z M1.5,1.5 L1.5,14.5 L14.5,14.5 L14.5,1.5 Z", Color.Parse("#378BBA"));
                Label(dc, "F#", Color.Parse("#378BBA"), new Rect(2.5, 2.5, 11, 11));
                break;
            case "VbProject":
                Fill(dc, "M0.5,0.5 L15.5,0.5 L15.5,15.5 L0.5,15.5 Z M1.5,1.5 L1.5,14.5 L14.5,14.5 L14.5,1.5 Z", Color.Parse("#00539C"));
                Label(dc, "VB", Color.Parse("#00539C"), new Rect(2.5, 2.5, 11, 11));
                break;

            // ---- Start window --------------------------------------------------------------------------------
            case "CloneRepository":
                // A repository box with a download arrow.
                Stroke(dc, "M2.5,6.5 L2.5,14.5 L13.5,14.5 L13.5,6.5", Gray, 1.1);
                Stroke(dc, "M1.5,6.5 L5,6.5 M11,6.5 L14.5,6.5", Gray, 1.1);
                Fill(dc, "M6.9,1 L9.1,1 L9.1,7 L11.4,7 L8,10.6 L4.6,7 L6.9,7 Z", Blue);
                break;
            case "OpenProject":
                FolderIcon(dc, open: true);
                Fill(dc, "M8.5,8.5 L15.5,8.5 L15.5,15.5 L8.5,15.5 Z", Color.Parse("#222225"));
                Fill(dc, "M9,9 L15,9 L15,15 L9,15 Z M9.8,10.8 L9.8,14.2 L14.2,14.2 L14.2,10.8 Z", Purple);
                Fill(dc, "M10.6,11.6 L11.8,11.6 L11.8,13.4 L10.6,13.4 Z M12.2,11.6 L13.4,11.6 L13.4,13.4 L12.2,13.4 Z", Purple);
                break;
            case "NewProject":
                Fill(dc, "M2,0.5 L8.5,0.5 L12.5,4.5 L12.5,9 L11.5,9 L11.5,5.5 L7.5,5.5 L7.5,1.5 L3,1.5 L3,14.5 L8,14.5 L8,15.5 L2,15.5 Z", Page);
                Fill(dc, "M8.5,1.9 L11.1,4.5 L8.5,4.5 Z", Page);
                Stroke(dc, "M12.5,10 L12.5,15.5 M9.75,12.75 L15.25,12.75", Blue, 1.6);
                break;
            // ---- Claude Code panel ---------------------------------------------------------------------------
            case "Claude":
                // A warm eight-ray spark.
                Stroke(dc, "M8,1.5 L8,14.5 M1.5,8 L14.5,8 M3.4,3.4 L12.6,12.6 M12.6,3.4 L3.4,12.6", Color.Parse("#D97757"), 2.1);
                Fill(dc, "M8,5.6 A2.4,2.4 0 1 0 8,10.4 A2.4,2.4 0 1 0 8,5.6 Z", Color.Parse("#D97757"));
                break;
            case "History":
                Stroke(dc, "M2.6,8 A5.4,5.4 0 1 0 4.2,4.2 M8,4.8 L8,8.3 L10.4,9.8", fg, 1.3);
                Fill(dc, "M1.4,2.6 L4.9,2.9 L4.4,6.3 Z", fg);
                break;
            case "Send":
                Stroke(dc, "M8,13 L8,3.5 M3.8,7.6 L8,3.4 L12.2,7.6", fg, 1.8);
                break;
            case "Telegram":
                // Its blue circle with the white paper plane: the remote control over Telegram.
                Fill(dc, "M8,1 A7,7 0 1 0 8,15 A7,7 0 1 0 8,1 Z", Color.Parse("#2AABEE"));
                Fill(dc, "M3.6,7.7 L11.6,4.6 C12,4.45 12.35,4.7 12.25,5.15 L10.9,11.5 C10.8,11.95 10.5,12.05 10.1,11.85 L8.1,10.35 L7.1,11.3 "
                    + "C7,11.4 6.9,11.5 6.7,11.5 L6.85,9.45 L10.6,6.05 C10.75,5.9 10.55,5.85 10.35,5.95 L5.7,8.9 L3.7,8.25 C3.25,8.1 3.25,7.85 3.6,7.7 Z", Colors.White);
                break;
            case "Copy":
                Stroke(dc, "M5.5,5.5 L13.5,5.5 L13.5,14.5 L5.5,14.5 Z M3.5,11 L2.5,11 L2.5,1.5 L10.5,1.5 L10.5,2.5", fg, 1.1);
                break;
            case "Eye":
                Stroke(dc, "M1,8 C3,4.3 13,4.3 15,8 C13,11.7 3,11.7 1,8 Z", fg, 1.1);
                Fill(dc, "M8,5.9 A2.1,2.1 0 1 0 8,10.1 A2.1,2.1 0 1 0 8,5.9 Z", fg);
                break;
            case "EyeOff":
                Stroke(dc, "M1,8 C3,4.3 13,4.3 15,8 C13,11.7 3,11.7 1,8 Z M2.5,13.5 L13.5,2.5", fg, 1.1);
                break;
            case "Check":
                Stroke(dc, "M2.5,8.5 L6.2,12 L13.5,4", fg, 1.6);
                break;
            case "Hand":
                // An open hand: stop and ask.
                Stroke(dc, "M5,8.5 L5,3.2 C5,2.4 6.4,2.4 6.4,3.2 L6.4,7.5 M6.4,7.5 L6.4,2.2 C6.4,1.4 7.8,1.4 7.8,2.2 L7.8,7.5 M7.8,7.5 L7.8,2.8 C7.8,2 9.2,2 9.2,2.8 L9.2,7.8 M9.2,7.8 L9.2,4.2 C9.2,3.4 10.6,3.4 10.6,4.2 L10.6,9.5 C10.6,12.5 9,14.5 6.8,14.5 C5.2,14.5 4.4,13.6 3.6,12.2 L2.2,9.6 C1.8,8.8 2.9,8.1 3.5,8.8 L5,10.5", fg, 1.1);
                break;
            case "CodeBrackets":
                Stroke(dc, "M5.5,4 L2,8 L5.5,12 M10.5,4 L14,8 L10.5,12 M9,3 L7,13", fg, 1.2);
                break;
            case "PlanDoc":
                Stroke(dc, "M3.5,1.5 L12.5,1.5 L12.5,14.5 L3.5,14.5 Z M5.5,5 L10.5,5 M5.5,8 L10.5,8 M5.5,11 L8.5,11", fg, 1.1);
                break;
            case "Sparkle":
                // A four-pointed star with a small one beside it: the model.
                Line(dc, "M12 3C12.6 8.4 15.6 11.4 21 12C15.6 12.6 12.6 15.6 12 21C11.4 15.6 8.4 12.6 3 12C8.4 11.4 11.4 8.4 12 3Z M19.5 2v4 M17.5 4h4", fg, 1.8);
                break;
            case "FileCode":
                // A page with code brackets: the open file.
                Line(dc, "M14 2H6a2 2 0 0 0-2 2v16a2 2 0 0 0 2 2h12a2 2 0 0 0 2-2V8z M14 2v6h6 M10 12.5l-2.5 3 2.5 3 M14 12.5l2.5 3-2.5 3", fg, 1.8);
                break;
            case "ChevronUp":
                Stroke(dc, "M4.5,9.5 L8,6 L11.5,9.5", fg, 1.3);
                break;
            case "HotReload":
                // Visual Studio's flame: Hot Reload.
                Fill(dc, "M8,1.2 C8.4,3.8 11.8,5.6 11.8,9.8 A3.8,3.8 0 0 1 4.2,9.8 C4.2,7.8 5.3,6.6 6.2,5.4 C6.4,6.9 7,7.6 7.7,7.9 C7.3,5.6 7.2,3.4 8,1.2 Z", Color.Parse("#E8602C"));
                Fill(dc, "M8.1,8.6 C8.9,9.6 9.8,10.4 9.8,11.7 A1.8,1.8 0 0 1 6.2,11.7 C6.2,10.5 7.3,9.7 8.1,8.6 Z", Color.Parse("#F9C440"));
                break;
            case "GitCommit":
                Line(dc, "M12 9a3 3 0 1 0 0 6a3 3 0 1 0 0-6z M3 12h6 M15 12h6", fg, 1.9);
                break;
            case "Repo":
                // An archive box: a repository.
                Line(dc, "M3 3h18v5H3z M4 8v11a2 2 0 0 0 2 2h12a2 2 0 0 0 2-2V8 M10 12h4", fg, 1.8);
                break;
            case "PreviewRight":
                // A window with a pane to the right: the preview beside the editor.
                Line(dc, "M3 4h18v16H3z M13 4v16", fg, 1.8);
                break;
            case "PreviewBelow":
                Line(dc, "M3 4h18v16H3z M3 13h18", fg, 1.8);
                break;
            case "ShieldOff":
                // A shield struck through: nothing stops Claude (bypass permissions).
                Line(dc, "M12 2.5l7.5 3v6c0 4.8-3.2 8.3-7.5 10-4.3-1.7-7.5-5.2-7.5-10v-6z M3 3l18 18", fg, 1.8);
                break;
            case "Remote":
                // A phone with a signal: Remote Control.
                Line(dc, "M6.5 2h7A1.5 1.5 0 0 1 15 3.5v17a1.5 1.5 0 0 1-1.5 1.5h-7A1.5 1.5 0 0 1 5 20.5v-17A1.5 1.5 0 0 1 6.5 2z M9 18.5h2 M18 9a4 4 0 0 1 0 6 M20.5 6.5a7.5 7.5 0 0 1 0 11", fg, 1.8);
                break;
            // The side tool groups' activity bar (VS Code's): monochrome outlines, the tool window in front in white.
            case "ToolExplorer":
                Line(dc, "M15 2H8.5A1.5 1.5 0 0 0 7 3.5v13A1.5 1.5 0 0 0 8.5 18h10a1.5 1.5 0 0 0 1.5-1.5V7z M15 2v5h5 M4 7v12.5A1.5 1.5 0 0 0 5.5 21H15", fg, 1.6);
                break;
            case "ToolTests":
                Line(dc, "M9.5 2.5v6.2L4 19a1.6 1.6 0 0 0 1.4 2.5h13.2A1.6 1.6 0 0 0 20 19l-5.5-10.3V2.5 M8 2.5h8 M6.6 15h10.8", fg, 1.6);
                break;
            case "ToolGit":
                Line(dc, "M6 3.5v11 M6 20.5a2.5 2.5 0 1 0 0-5 2.5 2.5 0 0 0 0 5z M18 8.5a2.5 2.5 0 1 0 0-5 2.5 2.5 0 0 0 0 5z M18 8.5c0 5-6 4-11.2 7.6", fg, 1.6);
                break;
            case "ToolDatabase":
                Line(dc, "M12 2.5c4.7 0 8 1.3 8 2.8s-3.3 2.8-8 2.8-8-1.3-8-2.8 3.3-2.8 8-2.8z M4 5.3v13.4c0 1.5 3.3 2.8 8 2.8s8-1.3 8-2.8V5.3 M4 12c0 1.5 3.3 2.8 8 2.8s8-1.3 8-2.8", fg, 1.6);
                break;
            case "ToolErrors":
                Line(dc, "M12 2.5a9.5 9.5 0 1 0 0 19 9.5 9.5 0 0 0 0-19z M15 9l-6 6 M9 9l6 6", fg, 1.6);
                break;
            case "ToolOutput":
                Line(dc, "M4 4.5h16v15H4z M7.5 9h9 M7.5 12.5h9 M7.5 16h5", fg, 1.6);
                break;
            case "ToolFind":
                Line(dc, "M10.5 3.5a7 7 0 1 0 0 14 7 7 0 0 0 0-14z M15.5 15.5L21 21", fg, 1.7);
                break;
            case "ToolLocals":
                Line(dc, "M8 3H7a2 2 0 0 0-2 2v4.5a2 2 0 0 1-2 2.5 2 2 0 0 1 2 2.5V19a2 2 0 0 0 2 2h1 M16 3h1a2 2 0 0 1 2 2v4.5a2 2 0 0 0 2 2.5 2 2 0 0 0-2 2.5V19a2 2 0 0 1-2 2h-1", fg, 1.6);
                break;
            case "ToolCoverage":
                // A shield half filled: how much of the code the tests cover.
                Line(dc, "M12 2.5l7.5 3v6c0 4.8-3.2 8.3-7.5 10-4.3-1.7-7.5-5.2-7.5-10v-6z M12 2.5v19", fg, 1.6);
                break;
            case "ToolImmediate":
                // A prompt and what it answered: the Immediate window.
                Line(dc, "M4 4.5h16v15H4z M7.5 9.5l3 2.5-3 2.5 M12.5 15h4", fg, 1.6);
                break;
            case "ToolCallStack":
                Line(dc, "M4 4.5h16v4H4z M4 10.5h16v4H4z M4 16.5h16v4H4z", fg, 1.6);
                break;
            case "ToolServers":
                Line(dc, "M4.5 3.5h15a1 1 0 0 1 1 1v5a1 1 0 0 1-1 1h-15a1 1 0 0 1-1-1v-5a1 1 0 0 1 1-1z M4.5 13.5h15a1 1 0 0 1 1 1v5a1 1 0 0 1-1 1h-15a1 1 0 0 1-1-1v-5a1 1 0 0 1 1-1z M7.5 7h.01 M7.5 17h.01 M11 7h6 M11 17h6", fg, 1.6);
                break;
            case "ToolPipelines":
                // Jobs in a row, one after another, each a step of the run.
                Line(dc, "M3.5 9.5h4v5h-4z M10 9.5h4v5h-4z M16.5 9.5h4v5h-4z M7.5 12h2.5 M14 12h2.5 M5.5 9.5v-3.5h13v3.5 M5.5 14.5v3.5h13v-3.5", fg, 1.6);
                break;
            case "ToolPostman":
                // A paper plane: a request sent.
                Line(dc, "M22 2L11 13 M22 2l-7 20l-4-9l-9-4z", fg, 1.6);
                break;
            case "ToolEndpoints":
                // A route from one point to another: an API's endpoints.
                Line(dc, "M6 16a3 3 0 1 0 0 6a3 3 0 1 0 0-6z M18 2a3 3 0 1 0 0 6a3 3 0 1 0 0-6z M9 19h8.5a3.5 3.5 0 0 0 0-7h-11a3.5 3.5 0 0 1 0-7H15", fg, 1.6);
                break;
            case "ToolKubernetes":
                // A helm's wheel: the clusters' ships.
                Line(dc, "M12 4a8 8 0 1 0 0 16a8 8 0 1 0 0-16z M12 9.5a2.5 2.5 0 1 0 0 5a2.5 2.5 0 1 0 0-5z M12 2v7.5 M12 14.5V22 M2 12h7.5 M14.5 12H22 M4.9 4.9l5.3 5.3 M13.8 13.8l5.3 5.3 M4.9 19.1l5.3-5.3 M13.8 10.2l5.3-5.3", fg, 1.5);
                break;
            case "ToolPullRequests":
                // A branch's change asking to come into another: a pull request.
                Line(dc, PullRequestPath, fg, 1.6);
                break;
            case "PullRequest":
                Line(dc, PullRequestPath, Green, 2);
                break;
            case "PullRequestDraft":
                Line(dc, "M6 3a3 3 0 1 0 0 6a3 3 0 1 0 0-6z M18 15a3 3 0 1 0 0 6a3 3 0 1 0 0-6z M18 5v1 M18 10v1 M6 9v12", fg, 2);
                break;
            case "PullRequestMerged":
                Line(dc, "M6 3a3 3 0 1 0 0 6a3 3 0 1 0 0-6z M18 15a3 3 0 1 0 0 6a3 3 0 1 0 0-6z M6 21V9a9 9 0 0 0 9 9", Purple, 2);
                break;
            case "PullRequestClosed":
                Line(dc, "M6 3a3 3 0 1 0 0 6a3 3 0 1 0 0-6z M6 9v12 M18 15a3 3 0 1 0 0 6a3 3 0 1 0 0-6z M18 11.5V15 M21 3l-6 6 M21 9l-6-6", Red, 2);
                break;
            case "Comment":
                Line(dc, "M21 15a2 2 0 0 1-2 2H7l-4 4V5a2 2 0 0 1 2-2h14a2 2 0 0 1 2 2z", fg, 1.8);
                break;
            case "Processes":
                // Rows, each with its mark: what runs.
                Line(dc, "M4 6h2.5 M10 6h10 M4 12h2.5 M10 12h10 M4 18h2.5 M10 18h10", fg, 2);
                break;
            case "MiniPlayer":
                // A screen with a small one in its corner: picture in picture.
                Line(dc, "M4 5h16a1 1 0 0 1 1 1v12a1 1 0 0 1-1 1H4a1 1 0 0 1-1-1V6a1 1 0 0 1 1-1z", fg, 1.6);
                Fill(dc, "M8.2,7.4 L12.6,7.4 L12.6,11.2 L8.2,11.2 Z", fg);
                break;
            case "Expand":
                // Out to its corners: back to its page.
                Line(dc, "M14 4h6v6 M20 4l-7 7 M10 20H4v-6 M4 20l7-7", fg, 1.8);
                break;
            case "Disk":
                // A drive: its case, the line on it and its light.
                Line(dc, "M5.5 4h13A2.5 2.5 0 0 1 21 6.5v11a2.5 2.5 0 0 1-2.5 2.5h-13A2.5 2.5 0 0 1 3 17.5v-11A2.5 2.5 0 0 1 5.5 4z M3 13.5h18 M16.5 16.8h.01", fg, 1.7);
                break;
            case "FileImage":
                // A picture: its frame, a sun and a hill.
                Line(dc, "M4.5 4h15A1.5 1.5 0 0 1 21 5.5v13a1.5 1.5 0 0 1-1.5 1.5h-15A1.5 1.5 0 0 1 3 18.5v-13A1.5 1.5 0 0 1 4.5 4z M8.5 10.5a1.8 1.8 0 1 0 0-3.6a1.8 1.8 0 1 0 0 3.6z M21 15.5l-5-5L5 20", Color.Parse("#4EC9B0"), 1.6);
                break;
            case "FileVideo":
                // A film: its frame and a play mark.
                Line(dc, "M4.5 5h15A1.5 1.5 0 0 1 21 6.5v11a1.5 1.5 0 0 1-1.5 1.5h-15A1.5 1.5 0 0 1 3 17.5v-11A1.5 1.5 0 0 1 4.5 5z", Color.Parse("#C586C0"), 1.6);
                Fill(dc, "M6.7,5.6 L10.7,8 L6.7,10.4 Z", Color.Parse("#C586C0"));
                break;
            case "FileAudio":
                // A note.
                Line(dc, "M9 18V5l11-2v13 M9 18a3 3 0 1 1-6 0a3 3 0 1 1 6 0z M20 16a3 3 0 1 1-6 0a3 3 0 1 1 6 0z", Color.Parse("#DCDCAA"), 1.6);
                break;
            case "Activity":
                // A pulse: what the machine uses as it goes.
                Line(dc, "M2.5 12.5h4l2.5-6 4.5 12 3-7.5 1.5 1.5h3.5", fg, 1.8);
                break;
            case "ToolMachine":
                // A screen on its stand: this computer.
                Line(dc, "M3.5 4h17A1.5 1.5 0 0 1 22 5.5v10a1.5 1.5 0 0 1-1.5 1.5h-17A1.5 1.5 0 0 1 2 15.5v-10A1.5 1.5 0 0 1 3.5 4z M12 17v3.5 M8 20.5h8", fg, 1.6);
                break;
            case "ToolPorts":
                // A mast sending out: a port reached from outside.
                Line(dc, "M12 13.5v7 M9 20.5h6 M12 13.2a1.6 1.6 0 1 0 0-3.2a1.6 1.6 0 1 0 0 3.2z M8.6 8.2a4.8 4.8 0 0 0 0 6.8 M15.4 8.2a4.8 4.8 0 0 1 0 6.8 M5.7 5.3a8.9 8.9 0 0 0 0 12.6 M18.3 5.3a8.9 8.9 0 0 1 0 12.6", fg, 1.6);
                break;
            case "ToolJira":
                // A board: its columns and their cards (Jira's issues).
                Line(dc, "M3.5 3.5h17v17h-17z M9.2 3.5v17 M14.8 3.5v17 M5.3 6.5h2.1 M5.3 9.5h2.1 M5.3 12.5h2.1 M11 6.5h2 M11 9.5h2 M16.6 6.5h2.1", fg, 1.6);
                break;
            case "ToolSkills":
                // An open book: a skill's instructions.
                Line(dc, "M12 6.5c-2-1.6-4.8-2.2-8.5-2v13c3.7-.2 6.5.4 8.5 2 2-1.6 4.8-2.2 8.5-2v-13c-3.7-.2-6.5.4-8.5 2z M12 6.5v13", fg, 1.6);
                break;
            case "ToolMcp":
                // A plug: what an MCP server is to an agent.
                Line(dc, "M8.5 2.5v5 M15.5 2.5v5 M5 7.5h14v3.5a7 7 0 0 1-14 0z M12 18v3.5", fg, 1.6);
                break;
            case "ToolTerminal":
                Line(dc, "M3.5 4.5h17v15h-17z M7 9.5l3 2.5-3 2.5 M12.5 15h4.5", fg, 1.6);
                break;
            // Docker Explorer: the whale, its sections, and Docker Desktop's row actions (monochrome, as there).
            case "Docker":
                Line(dc, "M2.5 12.5h16.8c.8 0 1.5-.4 1.9-1.1.7.2 1.4 0 1.8-.5-.5-.6-1.3-.8-2-.6-.2-.9-.9-1.6-1.7-1.8-.5.9-.4 2.1.3 2.7 M2.5 12.5c.2 4.4 3.7 7.5 8.6 7.5 5.2 0 8.9-2.9 10.3-7.5", fg, 1.6);
                Line(dc, "M5 9.4h2.7v2.7H5z M8.3 9.4H11v2.7H8.3z M11.6 9.4h2.7v2.7h-2.7z M8.3 6.1H11v2.7H8.3z M11.6 6.1h2.7v2.7h-2.7z M11.6 2.8h2.7v2.7h-2.7z", fg, 1.2);
                break;
            case "DockerContainer":
                Line(dc, "M12 2.5l8.5 4.8v9.4L12 21.5l-8.5-4.8V7.3z M3.5 7.3L12 12l8.5-4.7 M12 12v9.5", fg, 1.7);
                break;
            case "DockerStack":
                Line(dc, "M12 2.5l9 4.5-9 4.5-9-4.5z M3 12l9 4.5 9-4.5 M3 16.5L12 21l9-4.5", fg, 1.7);
                break;
            case "DockerImage":
                Line(dc, "M4 4.5h16v15H4z M4 9.5h16 M4 14.5h16 M8 7h.5 M8 12h.5 M8 17h.5", fg, 1.7);
                break;
            case "DockerVolume":
                Line(dc, "M4 6c0-1.7 3.6-3 8-3s8 1.3 8 3-3.6 3-8 3-8-1.3-8-3z M4 6v12c0 1.7 3.6 3 8 3s8-1.3 8-3V6 M4 12c0 1.7 3.6 3 8 3s8-1.3 8-3", fg, 1.7);
                break;
            case "DockerNetwork":
                Line(dc, "M12 3a2.5 2.5 0 1 0 0 5 2.5 2.5 0 1 0 0-5z M5 16a2.5 2.5 0 1 0 0 5 2.5 2.5 0 1 0 0-5z M19 16a2.5 2.5 0 1 0 0 5 2.5 2.5 0 1 0 0-5z M12 8v4 M12 12l-5.3 4.3 M12 12l5.3 4.3", fg, 1.7);
                break;
            case "DockerPlay":
                Line(dc, "M7.5 4.8v14.4L19 12z", fg, 1.9);
                break;
            case "DockerStop":
                Line(dc, "M6.5 6.5h11v11h-11z", fg, 1.9);
                break;
            case "DockerRestart":
                Line(dc, "M20 12a8 8 0 1 1-2.3-5.7 M20 4.5V9h-4.5", fg, 1.9);
                break;
            case "DockerPause":
                Line(dc, "M8.5 5.5v13 M15.5 5.5v13", fg, 2.2);
                break;
            case "DockerDelete":
                Line(dc, "M4 6.5h16 M9 6.5V4h6v2.5 M6 6.5l1 13.5h10l1-13.5 M10 10.5v6 M14 10.5v6", fg, 1.7);
                break;
            case "DockerMore":
                Fill(dc, "M8,2.4 A1.35,1.35 0 1 0 8,5.1 A1.35,1.35 0 1 0 8,2.4 Z M8,6.65 A1.35,1.35 0 1 0 8,9.35 A1.35,1.35 0 1 0 8,6.65 Z M8,10.9 A1.35,1.35 0 1 0 8,13.6 A1.35,1.35 0 1 0 8,10.9 Z", fg);
                break;
            case "DockerLink":
                Line(dc, "M14 4h6v6 M20 4l-9 9 M18 14v5a1 1 0 0 1-1 1H5a1 1 0 0 1-1-1V7a1 1 0 0 1 1-1h5", fg, 1.8);
                break;
            case "DockerBack":
                Line(dc, "M19 12H5 M11 6l-6 6 6 6", fg, 1.9);
                break;
            case "DockerTerminal":
                Line(dc, "M3.5 5h17v14h-17z M7 9.5l3 2.5-3 2.5 M12.5 15H17", fg, 1.7);
                break;
            case "DockerLogs":
                Line(dc, "M5 4h14v16H5z M8.5 8.5h7 M8.5 12h7 M8.5 15.5h4", fg, 1.7);
                break;
            case "DockerStats":
                Line(dc, "M3.5 20.5h17 M6 17v-4 M10.5 17V8 M15 17v-6 M19.5 17V5", fg, 1.9);
                break;
            case "DockerInspect":
                Line(dc, "M9 4.5c-2 0-2.5 1-2.5 2.5v2.5c0 1.3-.8 2.5-2 2.5 1.2 0 2 1.2 2 2.5V17c0 1.5.5 2.5 2.5 2.5 M15 4.5c2 0 2.5 1 2.5 2.5v2.5c0 1.3.8 2.5 2 2.5-1.2 0-2 1.2-2 2.5V17c0 1.5-.5 2.5-2.5 2.5", fg, 1.7);
                break;
            case "Globe":
                Line(dc, "M12 2a10 10 0 1 0 0 20a10 10 0 1 0 0-20z M2 12h20 M12 2a15.3 15.3 0 0 1 4 10 15.3 15.3 0 0 1-4 10 15.3 15.3 0 0 1-4-10 15.3 15.3 0 0 1 4-10z", fg, 1.6);
                break;
            case "User":
                // A person: head and shoulders.
                Stroke(dc, "M8,2 A2.9,2.9 0 1 0 8,7.8 A2.9,2.9 0 1 0 8,2 Z M2.5,14.5 C2.5,11.3 5,9.6 8,9.6 C11,9.6 13.5,11.3 13.5,14.5", fg, 1.2);
                break;
            case "Bolt":
                Stroke(dc, "M9,1.5 L3.5,9 L8,9 L7,14.5 L12.5,7 L8,7 Z", fg, 1.1);
                break;
            case "Gauge":
                Stroke(dc, "M2,11.5 A6,6 0 1 1 14,11.5 M8,11 L11,6.5", fg, 1.3);
                Fill(dc, "M8,9.7 A1.3,1.3 0 1 0 8,12.3 A1.3,1.3 0 1 0 8,9.7 Z", fg);
                break;
            case "Settings":
                // A cog: its teeth, its ring, its hole.
                Stroke(dc, "M8,1.2 L8,3.2 M8,12.8 L8,14.8 M1.2,8 L3.2,8 M12.8,8 L14.8,8 M3.2,3.2 L4.6,4.6 M11.4,11.4 L12.8,12.8 M3.2,12.8 L4.6,11.4 M11.4,4.6 L12.8,3.2", fg, 1.9);
                Stroke(dc, "M8,3.6 A4.4,4.4 0 1 0 8,12.4 A4.4,4.4 0 1 0 8,3.6 Z", fg, 1.3);
                Stroke(dc, "M8,6.2 A1.8,1.8 0 1 0 8,9.8 A1.8,1.8 0 1 0 8,6.2 Z", fg, 1.1);
                break;
            case "Plug":
                Stroke(dc, "M5.5,1.5 L5.5,4.5 M10.5,1.5 L10.5,4.5 M3.5,4.5 L12.5,4.5 L12.5,7 C12.5,9.5 10.5,11 8,11 C5.5,11 3.5,9.5 3.5,7 Z M8,11 L8,14.5", fg, 1.2);
                break;
            case "Attach":
                // A paper clip.
                Stroke(dc, "M11.5,5.5 L6,11 C5,12 3.6,12 2.8,11.2 C2,10.4 2,9 3,8 L9,2 C9.8,1.2 11.2,1.2 12,2 C12.8,2.8 12.8,4.2 12,5 L6.3,10.7 C5.9,11.1 5.3,11.1 4.9,10.7 C4.5,10.3 4.5,9.7 4.9,9.3 L9.5,4.7", fg, 1.1);
                break;
            case "PageFirst":
                Line(dc, "M7 6v12 M17 6l-6 6 6 6", fg, 1.9);
                break;
            case "PagePrevious":
                Line(dc, "M15 6l-6 6 6 6", fg, 1.9);
                break;
            case "PageNext":
                Line(dc, "M9 6l6 6-6 6", fg, 1.9);
                break;
            case "PageLast":
                Line(dc, "M17 6v12 M7 6l6 6-6 6", fg, 1.9);
                break;
            case "Table":
                Line(dc, "M4 4.5h16v15H4z M4 9.5h16 M4 14.5h16 M10 9.5v10", fg, 1.7);
                break;
            case "Diagram":
                Line(dc, "M3.5 3.5h7v5h-7z M13.5 15.5h7v5h-7z M7 8.5v6h6.5 M3.5 15.5", fg, 1.7);
                break;
            case "AgentMap":
                // A box and the three it started, joined.
                Line(dc, "M2.5 9.5h6v5h-6z M15.5 3h6v4h-6z M15.5 10h6v4h-6z M15.5 17h6v4h-6z M8.5 12h3.5 M12 5v14 M12 5h3.5 M12 19h3.5 M12 12h3.5", fg, 1.6);
                break;
            case "ErrorLine":
                Line(dc, "M12 3.5a8.5 8.5 0 1 0 0 17a8.5 8.5 0 1 0 0-17z M12 7.8v5.2 M12 16.3v.2", fg, 1.9);
                break;
            case "WarningLine":
                Line(dc, "M12 4.2L2.8 19.8h18.4z M12 10v4.6 M12 17.3v.2", fg, 1.9);
                break;
            case "Key":
                Line(dc, "M7.5 8.5a4 4 0 1 0 0 7a4 4 0 1 0 0-7z M11.3 12h9.2 M17.5 12v3 M20.5 12v2.5", fg, 1.8);
                break;
            case "Chip":
                Line(dc, "M7 6.5h10a.5.5 0 0 1 .5.5v10a.5.5 0 0 1-.5.5H7a.5.5 0 0 1-.5-.5V7a.5.5 0 0 1 .5-.5z M9.8 9.8h4.4v4.4H9.8z M9.5 3.5v3 M14.5 3.5v3 M9.5 17.5v3 M14.5 17.5v3 M3.5 9.5h3 M3.5 14.5h3 M17.5 9.5h3 M17.5 14.5h3", fg, 1.6);
                break;
            case "InlineCompletions":
                // Lines of code, the last one being written, and a spark.
                Line(dc, "M3.5 6.5h9 M3.5 11.5h6 M3.5 16.5h4.5 M11 16.5h2", fg, 1.8);
                Fill(dc, "M12,4.7 L12.8,6.9 L15,7.7 L12.8,8.5 L12,10.7 L11.2,8.5 L9,7.7 L11.2,6.9 Z", fg);
                break;
            case "OpenExternal":
                Line(dc, "M10.5 4.5H6a1.5 1.5 0 0 0-1.5 1.5v12A1.5 1.5 0 0 0 6 19.5h12a1.5 1.5 0 0 0 1.5-1.5v-4.5 M14 4.5h5.5V10 M19.5 4.5L11 13", fg, 1.8);
                break;
            case "InfoLine":
                Line(dc, "M12 3.5a8.5 8.5 0 1 0 0 17a8.5 8.5 0 1 0 0-17z M12 11v5.3 M12 7.7v.2", fg, 1.8);
                break;
            case "Phone":
                Line(dc, "M8 2.5h8a1.5 1.5 0 0 1 1.5 1.5v16a1.5 1.5 0 0 1-1.5 1.5H8A1.5 1.5 0 0 1 6.5 20V4A1.5 1.5 0 0 1 8 2.5z M11 18.3h2", fg, 1.8);
                break;
            case "Moon":
                Line(dc, "M19.5 14.6A8 8 0 1 1 9.4 4.5a6.3 6.3 0 0 0 10.1 10.1z", fg, 1.8);
                break;
            case "ArrowLeft":
                Line(dc, "M19.5 12h-15 M10.5 6l-6 6 6 6", fg, 1.9);
                break;
            case "Filter":
                Line(dc, "M4 5h16l-6.2 7.6v5.9l-3.6 1.9v-7.8z", fg, 1.8);
                break;
            // The window's own buttons, in the title bar (the design's: thin, in a round plate).
            case "WindowMinimize":
                Stroke(dc, "M4.5,8 L11.5,8", fg, 1.2);
                break;
            case "WindowMaximize":
                Stroke(dc, "M4.5,4.5 L11.5,4.5 L11.5,11.5 L4.5,11.5 Z", fg, 1.1, PenLineCap.Square);
                break;
            case "WindowRestore":
                Stroke(dc, "M4,6.5 L9.5,6.5 L9.5,12 L4,12 Z M6.5,6.5 L6.5,4 L12,4 L12,9.5 L9.5,9.5", fg, 1.1, PenLineCap.Square);
                break;
            case "WindowClose":
                Stroke(dc, "M5,5 L11,11 M11,5 L5,11", fg, 1.2);
                break;
            case "CheckCircle":
                Line(dc, "M12 3.5a8.5 8.5 0 1 0 0 17a8.5 8.5 0 1 0 0-17z M8.2 12.2l2.6 2.6 5-5.2", fg, 1.9);
                break;
            case "Download":
                Line(dc, "M12 3.5v11 M7 10l5 5 5-5 M4 15.5v3a2 2 0 0 0 2 2h12a2 2 0 0 0 2-2v-3", fg, 1.8);
                break;
            case "AddBox":
                Line(dc, "M6 3.5h12a2.5 2.5 0 0 1 2.5 2.5v12a2.5 2.5 0 0 1-2.5 2.5H6a2.5 2.5 0 0 1-2.5-2.5V6A2.5 2.5 0 0 1 6 3.5z M8 12h8 M12 8v8", fg, 1.8);
                break;
            case "FolderLine":
                Line(dc, "M3.5 6.5a2 2 0 0 1 2-2h3.8l2 2.2h7.2a2 2 0 0 1 2 2v9a2 2 0 0 1-2 2h-13a2 2 0 0 1-2-2z", fg, 1.8);
                break;
            case "FolderOpenLine":
                Line(dc, "M3.5 17.5V6.5a2 2 0 0 1 2-2h3.8l2 2.2h6.2a2 2 0 0 1 2 2v1.3 M3.5 17.5l2.6-6.4a1.5 1.5 0 0 1 1.4-1h12.4a1 1 0 0 1 .9 1.4l-2.5 6.3a1.5 1.5 0 0 1-1.4 1.2H5a1.5 1.5 0 0 1-1.5-1.5z", fg, 1.8);
                break;
            case "More":
                Fill(dc, "M3.5,6.65 A1.35,1.35 0 1 0 3.5,9.35 A1.35,1.35 0 1 0 3.5,6.65 Z M8,6.65 A1.35,1.35 0 1 0 8,9.35 A1.35,1.35 0 1 0 8,6.65 Z M12.5,6.65 A1.35,1.35 0 1 0 12.5,9.35 A1.35,1.35 0 1 0 12.5,6.65 Z", fg);
                break;
            case "ArrowRight":
                Stroke(dc, "M2.5,8 L13,8 M9,4 L13,8 L9,12", fg, 1.3);
                break;
            case "Dependencies":
                Stroke(dc, "M2.5,3.5 L7.5,3.5 L7.5,7.5 L2.5,7.5 Z M8.5,8.5 L13.5,8.5 L13.5,12.5 L8.5,12.5 Z M5,7.5 L5,10.5 L8.5,10.5", Gray, 1.1);
                break;
            case "Package":
                Fill(dc, "M8,1 L14.5,4.5 L14.5,11.5 L8,15 L1.5,11.5 L1.5,4.5 Z M8,2.2 L2.9,5 L8,7.8 L13.1,5 Z", Color.Parse("#2F7EC7"));
                break;
            case "Framework":
                Label(dc, ".N", Color.Parse("#5C2D91"), new Rect(1.5, 1.5, 13, 13));
                break;
            case "cs": FileIcon(dc, "C#", Color.Parse("#388A34")); break;
            case "razor": FileIcon(dc, "@", Color.Parse("#8E44AD")); break;
            case "css": FileIcon(dc, "#", Color.Parse("#1572B6")); break;
            case "js": FileIcon(dc, "JS", Color.Parse("#B8A12E")); break;
            case "json": FileIcon(dc, "{}", Color.Parse("#8A6D3B")); break;
            case "xml": FileIcon(dc, "<>", Color.Parse("#C66B12")); break;
            case "html": FileIcon(dc, "<>", Color.Parse("#E44D26")); break;
            case "sql": FileIcon(dc, "SQL", Color.Parse("#A33")); break;
            case "md": FileIcon(dc, "M", Color.Parse("#4A6FA5")); break;
            case "proto": FileIcon(dc, "P", Color.Parse("#5C6BC0")); break;
            case "yaml": FileIcon(dc, "Y", Color.Parse("#CB171E")); break;
            case "image":
                FileIcon(dc, null, default);
                Fill(dc, "M4.5,13.5 L7,10 L8.5,11.5 L10,9.5 L12,13.5 Z", Color.Parse("#2E8B57"));
                break;
            case "binary": FileIcon(dc, "01", Color.Parse("#5A5A5A")); break;
            default:
                FileIcon(dc, null, default);
                break;
        }
    }
}
