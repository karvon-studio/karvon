using CommunityToolkit.Mvvm.ComponentModel;
using Karvon.Editor;

namespace Karvon.ViewModels;

/// <summary>A tab in the document well: an editor, a diff view, the NuGet manager...</summary>
public abstract partial class DocumentTab : ObservableObject, IDisposable
{
    /// <summary>Identity of the tab (a file path, or a virtual key like "nuget:Server").</summary>
    public abstract string Key { get; }

    /// <summary>
    /// The file on disk the tab shows as it is (a document's pages), not in an editor: what Claude is told the user has open,
    /// as an editor's file is. Null for none.
    /// </summary>
    public virtual string? ShownFile => null;

    public abstract string Title { get; }

    /// <summary>The tab's name: the title without the * a change adds (the tab shows a dot for that).</summary>
    public virtual string TabName => Title;

    /// <summary>The tab's icon, as <see cref="Views.IconConverter"/> takes it (a file's Material icon); null for none.</summary>
    public virtual string? TabIcon => null;

    public virtual string ToolTip => Key;

    public virtual bool IsDirty => false;

    /// <summary>Save (Ctrl+S) of a document that is not an editor: whether it kept something.</summary>
    public virtual bool Save() => false;

    /// <summary>
    /// Closing the tab: a document whose owner closes it (a Database Explorer document) asks the owner, which removes the
    /// tab, and says true. The others are closed by the document well.
    /// </summary>
    public virtual bool CloseByOwner() => false;

    /// <summary>Pinned tabs stay at the left and survive "Close All But Pinned".</summary>
    [ObservableProperty]
    public partial bool IsPinned { get; set; }

    public virtual void Dispose()
    {
    }
}

/// <summary>A step of the breadcrumb under an editor's tab: its icon (as IconConverter takes it) and name.</summary>
public sealed record BreadcrumbItem(string? Icon, string Text, bool IsLast = false);

/// <summary>A source file open in the editor.</summary>
public partial class DocumentViewModel : DocumentTab
{
    public DocumentViewModel(EditorHost host)
    {
        Host = host;
        host.DirtyChanged += () =>
        {
            OnPropertyChanged(nameof(IsDirty));
            OnPropertyChanged(nameof(Title));
        };
        host.ZoomChanged += () => OnPropertyChanged(nameof(ZoomText));
        host.DiagnosticsChanged += () =>
        {
            OnPropertyChanged(nameof(IssuesText));
            OnPropertyChanged(nameof(IssuesIcon));
            OnPropertyChanged(nameof(HasIssues));
        };
        host.CaretScopesChanged += RebuildBreadcrumb;
        RebuildBreadcrumb();
    }

    /// <summary>
    /// The breadcrumb under the tab, as the design has it: the project, the file, then the type and the member the caret
    /// is in (the language server's; a namespace is left out, the project says it).
    /// </summary>
    public System.Collections.ObjectModel.ObservableCollection<BreadcrumbItem> Breadcrumb { get; } = [];

    string? _projectName;
    bool _projectRead;

    void RebuildBreadcrumb()
    {
        if (!_projectRead)
        {
            _projectRead = true;
            _projectName = ProjectOf(FilePath);
        }
        var items = new List<BreadcrumbItem>();
        if (_projectName is { } project)
            items.Add(new BreadcrumbItem("Project", project));
        items.Add(new BreadcrumbItem(TabIcon, FileName));
        foreach (var scope in Host.CaretScopes.Where(s => s.Kind is not (Lsp.LspSymbolKind.Namespace or Lsp.LspSymbolKind.Module or Lsp.LspSymbolKind.Package)))
            items.Add(new BreadcrumbItem(SymbolIcon(scope.Kind), ShortName(scope.Name)));
        items[^1] = items[^1] with { IsLast = true };
        if (items.SequenceEqual(Breadcrumb))
            return;
        Breadcrumb.Clear();
        foreach (var item in items)
            Breadcrumb.Add(item);
    }

    /// <summary>A declaration's name without what the server adds to it (its parameters, its type: "Open : int").</summary>
    static string ShortName(string name)
    {
        var cut = name.IndexOfAny(['(', ':']);
        return (cut > 0 ? name[..cut] : name).Trim();
    }

    /// <summary>The project the file is in: the nearest folder up with a project file, by that file's name.</summary>
    static string? ProjectOf(string path)
    {
        try
        {
            var dir = Path.GetDirectoryName(path);
            for (var depth = 0; dir is not null && depth < 8; depth++, dir = Path.GetDirectoryName(dir))
                if (Directory.EnumerateFiles(dir, "*.*proj").FirstOrDefault(f => Workspace.SolutionLoader.IsProjectFile(f)) is { } project)
                    return Path.GetFileNameWithoutExtension(project);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
        return null;
    }

    static string SymbolIcon(Lsp.LspSymbolKind kind) => kind switch
    {
        Lsp.LspSymbolKind.Class or Lsp.LspSymbolKind.Object => "Class",
        Lsp.LspSymbolKind.Struct => "Struct",
        Lsp.LspSymbolKind.Interface => "Interface",
        Lsp.LspSymbolKind.Enum => "Enum",
        Lsp.LspSymbolKind.EnumMember => "EnumMember",
        Lsp.LspSymbolKind.Method or Lsp.LspSymbolKind.Function or Lsp.LspSymbolKind.Constructor or Lsp.LspSymbolKind.Operator => "Method",
        Lsp.LspSymbolKind.Property => "Property",
        Lsp.LspSymbolKind.Field => "Field",
        Lsp.LspSymbolKind.Event => "Event",
        Lsp.LspSymbolKind.Constant => "Constant",
        Lsp.LspSymbolKind.Variable => "Local",
        _ => "CodeBrackets",
    };

    /// <summary>Presets of VS's zoom drop-down in the editor's bottom-left corner.</summary>
    public static IReadOnlyList<int> ZoomLevels { get; } = [20, 50, 70, 100, 150, 200, 400];

    public string ZoomText => $"{Math.Round(Host.Zoom * 100)} %";

    public bool HasIssues => Host.Diagnostics.Any(d => d.Severity is Lsp.DiagnosticSeverity.Error or Lsp.DiagnosticSeverity.Warning);

    /// <summary>VS's document health indicator next to the zoom box.</summary>
    public string IssuesText
    {
        get
        {
            var errors = Host.Diagnostics.Count(d => d.Severity == Lsp.DiagnosticSeverity.Error);
            var warnings = Host.Diagnostics.Count(d => d.Severity == Lsp.DiagnosticSeverity.Warning);
            return errors + warnings == 0 ? L.T("No issues found") : L.F("{0} error(s), {1} warning(s)", errors, warnings);
        }
    }

    public string IssuesIcon => Host.Diagnostics.Any(d => d.Severity == Lsp.DiagnosticSeverity.Error) ? "Error"
        : Host.Diagnostics.Any(d => d.Severity == Lsp.DiagnosticSeverity.Warning) ? "Warning"
        : "Ok";



    public EditorHost Host { get; }

    public string FilePath => Host.FilePath;

    public override string Key => FilePath;

    public string FileName => Path.GetFileName(FilePath);

    /// <summary>VS marks unsaved documents with a trailing asterisk.</summary>
    public override string Title => IsDirty ? FileName + "*" : FileName;

    public override string TabName => FileName;

    public override string? TabIcon => "material:" + Views.MaterialIcons.ForFile(FileName);

    public override string ToolTip => FilePath;

    public override bool IsDirty => Host.IsDirty;

    public override void Dispose() => Host.Dispose();
}
