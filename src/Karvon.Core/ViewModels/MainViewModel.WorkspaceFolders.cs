using CommunityToolkit.Mvvm.Input;
using Karvon.Services;
using Karvon.Workspace;

namespace Karvon.ViewModels;

/// <summary>
/// The workspace's other folders, as VS Code's: added beside the solution's own (File > Add Folder to Workspace...), each is a
/// root of Solution Explorer of its own, Git Changes has its repositories, Find in Files and Claude reach it, and it stays
/// with the solution (kept in its .vs, state.json) until it is removed.
/// </summary>
public partial class MainViewModel
{
    readonly List<string> _workspaceFolders = [];

    public IReadOnlyList<string> WorkspaceFolders => _workspaceFolders;

    /// <summary>Every folder of the workspace: the solution's, then the others.</summary>
    public IReadOnlyList<string> WorkspaceRoots => Solution is { } solution ? [solution.Directory, .. _workspaceFolders] : [];

    public event Action? WorkspaceFoldersChanged;

    [RelayCommand]
    async Task AddFolderToWorkspace()
    {
        if (Solution is null || Dialogs is null || await Dialogs.PickFolderAsync("Add Folder to Workspace") is not { } folder)
            return;
        if (await AddWorkspaceFolderAsync(folder) is { } problem)
            SetStatus(problem, StatusKind.Ready);
    }

    /// <summary>A folder added to the workspace, kept with the solution: why it was not, or null.</summary>
    public async Task<string?> AddWorkspaceFolderAsync(string folder)
    {
        if (Solution is null)
            return L.T("Open a solution or a folder first.");
        if (Admit(folder) is { } problem)
            return problem;
        await WorkspaceFoldersChangedAsync();
        return null;
    }

    /// <summary>A folder taken out of the workspace (its files stay where they are).</summary>
    public async Task RemoveWorkspaceFolderAsync(string folder)
    {
        var full = Full(folder);
        if (_workspaceFolders.FindIndex(f => string.Equals(f, full, FilePaths.Comparison)) is not (>= 0 and var index))
            return;
        _workspaceFolders.RemoveAt(index);
        if (ExplorerRoots.FirstOrDefault(r => r.IsWorkspaceFolder && string.Equals(r.Path, full, FilePaths.Comparison)) is { } root)
            ExplorerRoots.Remove(root);
        await WorkspaceFoldersChangedAsync();
    }

    static string Full(string folder) => Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));

    /// <summary>The folder, in the workspace and in Solution Explorer: why not, or null.</summary>
    string? Admit(string folder)
    {
        if (Solution is not { } solution)
            return L.T("Open a solution or a folder first.");
        var full = Full(folder);
        if (!Directory.Exists(full))
            return L.F("{0} is not a folder.", full);
        if (FilePaths.IsSameOrUnder(full, solution.Directory))
            return L.F("{0} is in the solution's folder already.", full);
        if (FilePaths.IsSameOrUnder(solution.Directory, full))
            return L.F("{0} holds the solution's folder: open it instead.", full);
        if (_workspaceFolders.Any(f => FilePaths.IsSameOrUnder(full, f) || FilePaths.IsSameOrUnder(f, full)))
            return L.F("{0} is in the workspace already.", full);
        _workspaceFolders.Add(full);
        ExplorerRoots.Add(new ExplorerNode(NodeKind.Folder, Path.GetFileName(full), full, () => SolutionLoader.DirectoryChildren(full))
        {
            IsWorkspaceFolder = true,
            Detail = Path.GetDirectoryName(full) is { } parent ? $"({ShortPath(parent)})" : null,
        });
        return null;
    }

    static string ShortPath(string path)
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return FilePaths.IsSameOrUnder(path, home) ? "~" + path[home.Length..] : path;
    }

    /// <summary>Those the solution was left with, back as it opens (one gone from the disk is let go).</summary>
    void RestoreWorkspaceFolders(SolutionState state)
    {
        _workspaceFolders.Clear();
        foreach (var folder in state.WorkspaceFolders)
            Admit(folder);
    }

    /// <summary>Kept with the solution; Git Changes has the repositories of them all; the modules (Claude) told.</summary>
    async Task WorkspaceFoldersChangedAsync()
    {
        _state.WorkspaceFolders = [.. _workspaceFolders];
        SaveSession();
        if (Solution is { } solution)
        {
            CloseGit();
            await OpenGitAsync(solution);
        }
        WorkspaceFoldersChanged?.Invoke();
    }
}
