using System.Text.Json;

namespace Karvon.Services;

/// <summary>
/// Everything Karvon remembers about one solution, kept next to it in .vs/&lt;Solution&gt;/Karvon/state.json as Visual
/// Studio keeps its .suo in .vs/&lt;Solution&gt;/v17: open documents with their caret, scroll position, collapsed blocks and
/// pins, the active document, startup project, launch profile and configuration, breakpoints and watches, the
/// Solution Explorer nodes that were expanded and the Claude Code conversation. Paths are stored relative to the
/// solution folder, so the state moves with it. In memory they are full paths.
/// </summary>
public sealed class SolutionState
{
    public List<DocumentState> Documents { get; set; } = [];
    public string? ActiveDocument { get; set; }
    public string? StartupProject { get; set; }
    public string? LaunchProfile { get; set; }

    /// <summary>A folder's startup item chosen on the toolbar (in place of a startup project), by its name.</summary>
    public string? StartupTask { get; set; }

    /// <summary>The modules' projects (a frontend's folder) that start with the startup project, by their folders.</summary>
    public List<string> StartWith { get; set; } = [];
    public string Configuration { get; set; } = "Debug";

    /// <summary>Tab groups side by side (New Vertical Tab Group) rather than one above the other.</summary>
    public bool DocumentGroupsVertical { get; set; } = true;
    public Dictionary<string, List<int>> Breakpoints { get; set; } = [];

    /// <summary>The breakpoints' own settings (a condition, a hit count, a message, off), by file.</summary>
    public Dictionary<string, List<Debugging.SavedBreakpoint>> BreakpointSettings { get; set; } = [];
    public List<string> Watches { get; set; } = [];

    /// <summary>Solution Explorer nodes that were expanded (paths, or "folder:Name" for solution folders).</summary>
    public List<string> ExpandedNodes { get; set; } = [];

    public string? SelectedNode { get; set; }

    /// <summary>What the modules keep of the solution, by their own keys ("claude.conversation": the conversation that was open).</summary>
    public Dictionary<string, string> Modules { get; set; } = [];

    /// <summary>Solution-level default encoding id ("utf-8", "windows-1251"...); null uses global setting.</summary>
    public string? DefaultEncoding { get; set; }

    /// <summary>Per-solution extension to encoding id rules (e.g. ".pck" -> "windows-1251").</summary>
    public Dictionary<string, string> FileEncodingByExtension { get; set; } = [];

    /// <summary>Per-solution folder to encoding id rules.</summary>
    public Dictionary<string, string> FileEncodingByFolder { get; set; } = [];

    /// <summary>Per-file remembered encodings in this solution (relative paths on disk, full paths in memory).</summary>
    public Dictionary<string, string> FileEncodings { get; set; } = [];

    /// <summary>The workspace's other folders, added beside the solution's own (File > Add Folder to Workspace), until removed.</summary>
    public List<string> WorkspaceFolders { get; set; } = [];

    /// <summary>Before modules: the Claude Code conversation that was open. Read once, into <see cref="Modules"/>.</summary>
    public string? ClaudeConversation { get; set; }

    public sealed class DocumentState
    {
        public string Path { get; set; } = "";
        public int CaretLine { get; set; } = 1;
        public int CaretColumn { get; set; } = 1;
        public int FirstVisibleLine { get; set; } = 1;
        public bool Pinned { get; set; }

        /// <summary>The tab group it is in: 0, 1... in the main window; -1, -2... for floating windows.</summary>
        public int Group { get; set; }

        /// <summary>The tab in front of its group.</summary>
        public bool Front { get; set; }

        /// <summary>First lines of the blocks that were collapsed.</summary>
        public List<int> Collapsed { get; set; } = [];

        /// <summary>Encoding id active when the document was saved into state.</summary>
        public string? Encoding { get; set; }
    }

    static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    /// <summary>.vs/&lt;Solution&gt;/Karvon/state.json in the solution's folder (a project opened alone: the project's).</summary>
    public static string FileFor(string solutionPath) => Directory.Exists(solutionPath)
        ? Path.Combine(solutionPath, ".vs", Path.GetFileName(solutionPath.TrimEnd(Path.DirectorySeparatorChar)), "Karvon", "state.json")
        : Path.Combine(Path.GetDirectoryName(solutionPath)!, ".vs", Path.GetFileNameWithoutExtension(solutionPath), "Karvon", "state.json");

    /// <summary>The folder a solution (or a project, or a folder opened as it is) is in, which its paths are relative to.</summary>
    static string FolderOf(string solutionPath) => Directory.Exists(solutionPath) ? solutionPath : Path.GetDirectoryName(solutionPath)!;

    /// <summary>The saved state; else what older Karvon versions kept in settings.json (moved out of there); else empty.</summary>
    public static SolutionState Load(string solutionPath, Settings settings)
    {
        var folder = FolderOf(solutionPath);
        try
        {
            var file = FileFor(solutionPath);
            if (File.Exists(file) && JsonSerializer.Deserialize<SolutionState>(File.ReadAllText(file)) is { } saved)
            {
                if (saved.ClaudeConversation is { } conversation)
                    saved.Modules.TryAdd("claude.conversation", conversation);
                saved.ClaudeConversation = null;
                return saved.Resolve(folder, toFull: true);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            // An unreadable state file never blocks opening the solution.
        }
        if (settings.Solutions.Remove(solutionPath, out var legacy))
        {
            settings.Save();
            return new SolutionState
            {
                Documents = legacy.OpenDocuments.Select(p => new DocumentState { Path = p }).ToList(),
                ActiveDocument = legacy.ActiveDocument,
                StartupProject = legacy.StartupProject,
                LaunchProfile = legacy.LaunchProfile,
                Configuration = legacy.Configuration,
                Breakpoints = legacy.Breakpoints,
                Watches = legacy.Watches,
            };
        }
        return new SolutionState();
    }

    /// <summary>Writes the state (replacing the file in one step); false when the folder cannot be written.</summary>
    public bool Save(string solutionPath)
    {
        var file = FileFor(solutionPath);
        try
        {
            var vs = Path.Combine(FolderOf(solutionPath), ".vs");
            var created = !Directory.Exists(vs);
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            // Keeps .vs out of git status in repositories whose .gitignore does not list it (Visual Studio's does).
            if (created)
                File.WriteAllText(Path.Combine(vs, ".gitignore"), "*\n");
            var copy = JsonSerializer.Deserialize<SolutionState>(JsonSerializer.Serialize(this, Json))!
                .Resolve(FolderOf(solutionPath), toFull: false);
            var temp = file + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(copy, Json));
            File.Move(temp, file, overwrite: true);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>Turns every path to full (after reading) or relative to <paramref name="folder"/> (before writing).</summary>
    SolutionState Resolve(string folder, bool toFull)
    {
        string? Convert(string? path)
        {
            if (string.IsNullOrEmpty(path) || path.StartsWith("folder:", StringComparison.Ordinal))
                return path;
            return toFull ? Path.GetFullPath(Path.Combine(folder, path)) : Path.GetRelativePath(folder, path);
        }
        foreach (var doc in Documents)
            doc.Path = Convert(doc.Path)!;
        ActiveDocument = Convert(ActiveDocument);
        StartupProject = Convert(StartupProject);
        Breakpoints = Breakpoints.ToDictionary(kv => Convert(kv.Key)!, kv => kv.Value);
        FileEncodings = FileEncodings.ToDictionary(kv => Convert(kv.Key)!, kv => kv.Value);
        FileEncodingByFolder = FileEncodingByFolder.ToDictionary(kv => Convert(kv.Key)!, kv => kv.Value);
        ExpandedNodes = ExpandedNodes.Select(n => Convert(n)!).ToList();
        SelectedNode = Convert(SelectedNode);
        StartWith = StartWith.Select(p => Convert(p)!).ToList();
        WorkspaceFolders = WorkspaceFolders.Select(p => Convert(p)!).ToList();
        return this;
    }
}
