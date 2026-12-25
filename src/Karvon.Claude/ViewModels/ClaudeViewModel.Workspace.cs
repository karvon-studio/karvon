namespace Karvon.ViewModels;

/// <summary>
/// The workspace's other folders (added beside the solution's own): the sessions get them (Claude Code's --add-dir, the
/// sandbox's folders to change). One added or removed: the session goes once it is not at work, and the next prompt
/// starts it again with them, going on with the conversation (--resume).
/// </summary>
public partial class ClaudeViewModel
{
    /// <summary>The workspace's other folders (set by the module).</summary>
    public Func<IReadOnlyList<string>> WorkspaceFolders { get; set; } = () => [];

    bool _foldersChanged;

    public async Task OnWorkspaceFoldersChangedAsync()
    {
        if (_session is null)
            return;
        if (IsRunning || _backgroundTasks > 0)
        {
            _foldersChanged = true;
            return;
        }
        await StopSessionAsync();
    }

    /// <summary>A turn ended: the session waiting for the folders goes now.</summary>
    void AfterTurnForFolders()
    {
        if (!_foldersChanged || IsRunning || _backgroundTasks > 0)
            return;
        _foldersChanged = false;
        _ = StopSessionAsync();
    }
}
