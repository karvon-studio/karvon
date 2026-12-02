using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Karvon.Pipelines;
using Karvon.PullRequests.Providers;

namespace Karvon.PullRequests.ViewModels;

/// <summary>A comment of the conversation (or on a line of a file).</summary>
public sealed record CommentRow(PullRequestComment Comment)
{
    public string Author => Comment.Author;

    public string Body => Comment.Body;

    public string When => PipelineStatuses.Ago(Comment.Created, DateTimeOffset.Now);

    public string? Where => Comment.Path is { Length: > 0 } path ? Comment.Line is { } line ? $"{path}:{line}" : path : null;

    public bool HasWhere => Where is not null;
}

public sealed record ReviewRow(PullRequestReview Review)
{
    public string Author => Review.Author;

    public string Text => L.T(Review.Verdict.Text());

    public string Icon => Review.Verdict switch { ReviewVerdict.Approve => "Ok", ReviewVerdict.RequestChanges => "Error", _ => "Comment" };
}

public sealed record CheckRow(PullRequestCheck Check)
{
    public string Name => Check.Name;

    public string Icon => Check.Status.Icon();

    public string StatusText => L.T(Check.Status.Text());
}

public sealed record FileRow(PullRequestFile File)
{
    public string Letter => File.Letter;

    public string Path => File.Path;

    public string Name => System.IO.Path.GetFileName(File.Path);

    public string Folder => System.IO.Path.GetDirectoryName(File.Path)?.Replace('\\', '/') ?? "";

    public string Counts => $"+{File.Additions} −{File.Deletions}";

    public string Added => $"+{File.Additions}";

    public string Deleted => $"−{File.Deletions}";

    public bool IsDeleted => File.Letter == "D";

    /// <summary>The design's five blocks: how much of the change is added (green) and how much deleted (red).</summary>
    public IReadOnlyList<string> Blocks
    {
        get
        {
            var total = File.Additions + File.Deletions;
            var added = total == 0 ? 0 : (int)Math.Round(5.0 * File.Additions / total);
            var deleted = total == 0 ? 0 : 5 - added;
            return [.. Enumerable.Range(0, 5).Select(i => Karvon.Views.KarvonTheme.Hex(i < added ? "#4FB97F" : i < added + deleted ? "#E5636E" : "#3A3A40"))];
        }
    }

    /// <summary>The review comments on its lines.</summary>
    public int CommentCount { get; init; }

    public bool HasComments => CommentCount > 0;
}

/// <summary>A line of a file's patch as the Files tab shows it: a hunk's header, or a line kept, added or deleted, with the comments on it.</summary>
public sealed record PatchLine(char Kind, int? Old, int? New, string Text)
{
    public bool IsHunk => Kind == '@';

    public bool IsAdded => Kind == '+';

    public bool IsDeleted => Kind == '-';

    public string Sign => Kind is '+' or '-' ? Kind == '-' ? "−" : "+" : "";

    public IReadOnlyList<CommentRow> Comments { get; init; } = [];

    public bool HasComments => Comments.Count > 0;

    /// <summary>A unified patch's lines, numbered on both sides; the comments on a line (of its new side) under it.</summary>
    public static IReadOnlyList<PatchLine> Parse(string patch, IReadOnlyList<CommentRow> comments)
    {
        var lines = new List<PatchLine>();
        int old = 0, @new = 0;
        foreach (var raw in patch.Replace("\r\n", "\n").Split('\n'))
        {
            if (raw.StartsWith("@@", StringComparison.Ordinal))
            {
                var match = System.Text.RegularExpressions.Regex.Match(raw, @"^@@ -(\d+)(?:,\d+)? \+(\d+)(?:,\d+)? @@");
                if (match.Success)
                    (old, @new) = (int.Parse(match.Groups[1].Value), int.Parse(match.Groups[2].Value));
                lines.Add(new PatchLine('@', null, null, raw));
                continue;
            }
            switch (raw.FirstOrDefault())
            {
                case '+':
                    lines.Add(new PatchLine('+', null, @new, raw[1..]) { Comments = On(@new) });
                    @new++;
                    break;
                case '-':
                    lines.Add(new PatchLine('-', old, null, raw[1..]));
                    old++;
                    break;
                case '\\':
                    break;
                default:
                    if (lines.Count == 0)
                        break;
                    lines.Add(new PatchLine(' ', old, @new, raw.Length > 0 ? raw[1..] : "") { Comments = On(@new) });
                    old++;
                    @new++;
                    break;
            }
        }
        // A patch's last newline is not a line of it.
        if (lines.Count > 0 && lines[^1] is { Kind: ' ', Text: "" } && patch.EndsWith('\n'))
            lines.RemoveAt(lines.Count - 1);
        return lines;

        IReadOnlyList<CommentRow> On(int line) => [.. comments.Where(c => c.Comment.Line == line)];
    }
}

public sealed record MergeChoice(MergeMethod Method, string Text)
{
    public override string ToString() => Text;
}

/// <summary>
/// A pull request's page: what it asks (its branch into the target), its description, the conversation, the reviewers'
/// say and its checks; its files, each opening as a diff; and what a reviewer does: comment, approve, ask for changes,
/// merge (merge, squash or rebase; the branch deleted, if asked), close, check it out, or ask Claude to review it.
/// </summary>
public sealed partial class PullRequestPageViewModel : ObservableObject, IDisposable
{
    readonly PullRequestsViewModel _window;
    readonly IPullRequestProvider _provider;

    public PullRequestPageViewModel(PullRequestsViewModel window, PullRequestRepo repo, PullRequest pr)
    {
        _window = window;
        Repo = repo;
        _provider = repo.Provider ?? throw new InvalidOperationException("The repository's service is not connected.");
        PullRequest = pr;
        MergeChoices = _provider.CanRebase
            ? [new(MergeMethod.Merge, L.T("Create a Merge Commit")), new(MergeMethod.Squash, L.T("Squash and Merge")), new(MergeMethod.Rebase, L.T("Rebase and Merge"))]
            : [new(MergeMethod.Merge, L.T("Merge")), new(MergeMethod.Squash, L.T("Squash and Merge"))];
        Merge = MergeChoices[0];
    }

    public PullRequestRepo Repo { get; }

    public string Prefix => _provider.Prefix;

    public string Short => _provider.Short;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Heading), nameof(Facts), nameof(Icon), nameof(StateText), nameof(IsOpen), nameof(IsMerged), nameof(IsClosed),
        nameof(IsDraft), nameof(Body), nameof(HasBody), nameof(MergeNote), nameof(HasMergeNote), nameof(CanMerge), nameof(Labels), nameof(HasLabels))]
    public partial PullRequest PullRequest { get; private set; }

    public string Heading => $"{PullRequest.Title} {Prefix}{PullRequest.Number}";

    public string Facts =>
        L.F("{0} wants to merge {1} into {2} · opened {3}", PullRequest.Author, PullRequest.SourceBranch, PullRequest.TargetBranch, PipelineStatuses.Ago(PullRequest.Created, DateTimeOffset.Now))
        + (PullRequest.ChangedFiles > 0 ? " · " + (PullRequest.ChangedFiles == 1 ? L.F("{0} file", PullRequest.ChangedFiles) : L.F("{0} files", PullRequest.ChangedFiles)) : "")
        + (PullRequest.Additions + PullRequest.Deletions > 0 ? $" (+{PullRequest.Additions} −{PullRequest.Deletions})" : "");

    public string Icon => PullRequest.State.Icon();

    public string StateText => PullRequest.State switch
    {
        PullRequestState.Open => L.T("Open"),
        PullRequestState.Draft => L.T("Draft"),
        PullRequestState.Merged => L.T("Merged"),
        _ => L.T("Closed"),
    };

    public bool IsOpen => PullRequest.IsOpen;

    public bool IsMerged => PullRequest.State == PullRequestState.Merged;

    public bool IsClosed => PullRequest.State == PullRequestState.Closed;

    public bool IsDraft => PullRequest.State == PullRequestState.Draft;

    public string Body => PullRequest.Body.Length > 0 ? PullRequest.Body : L.T("*No description.*");

    public bool HasBody => true;

    public string Labels => string.Join("  ", PullRequest.Labels);

    public bool HasLabels => PullRequest.Labels.Count > 0;

    public string? MergeNote => PullRequest.MergeNote is { } note ? L.T(note) : null;

    public bool HasMergeNote => IsOpen && MergeNote is not null;

    /// <summary>Open and not a draft, nor known not to merge.</summary>
    public bool CanMerge => PullRequest.State == PullRequestState.Open && PullRequest.Mergeable != false;

    public ObservableCollection<CommentRow> Comments { get; } = [];

    public ObservableCollection<ReviewRow> Reviews { get; } = [];

    public ObservableCollection<CheckRow> Checks { get; } = [];

    public ObservableCollection<FileRow> Files { get; } = [];

    public bool HasReviews => Reviews.Count > 0;

    public bool HasChecks => Checks.Count > 0;

    public string FilesHeader => L.F("Files Changed ({0})", Files.Count);

    /// <summary>"4 files changed", over the Files tab's list.</summary>
    public string FilesSummary => Files.Count == 1 ? L.T("1 file changed") : L.F("{0} files changed", Files.Count);

    public string AddedText => $"+{Files.Sum(f => f.File.Additions)}";

    public string DeletedText => $"−{Files.Sum(f => f.File.Deletions)}";

    /// <summary>The files the filter lets through.</summary>
    public ObservableCollection<FileRow> ShownFiles { get; } = [];

    /// <summary>Words of a file's path, to list only those files.</summary>
    [ObservableProperty]
    public partial string FileFilter { get; set; } = "";

    partial void OnFileFilterChanged(string value) => FilterFiles();

    void FilterFiles()
    {
        var words = FileFilter.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        Replace(ShownFiles, Files.Where(f => words.All(w => f.Path.Contains(w, StringComparison.OrdinalIgnoreCase))));
        if (SelectedFile is null || !ShownFiles.Contains(SelectedFile))
            SelectedFile = ShownFiles.FirstOrDefault();
    }

    /// <summary>The file whose patch shows beside the list.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelectedFile))]
    public partial FileRow? SelectedFile { get; set; }

    public bool HasSelectedFile => SelectedFile is not null;

    /// <summary>The selected file's patch, a row a line.</summary>
    public ObservableCollection<PatchLine> Patch { get; } = [];

    partial void OnSelectedFileChanged(FileRow? value) =>
        Replace(Patch, value is null ? [] : PatchLine.Parse(value.File.Patch, [.. Comments.Where(c => c.Comment.Path == value.Path && c.Comment.Line is not null)]));

    [RelayCommand]
    Task OpenSelectedFileAsync() => OpenFileAsync(SelectedFile);

    public string ChecksHeader => L.F("Checks ({0})", Checks.Count);

    public string ReviewersText => PullRequest.Reviewers.Count > 0 ? L.F("Review requested: {0}", string.Join(", ", PullRequest.Reviewers)) : "";

    public IReadOnlyList<MergeChoice> MergeChoices { get; }

    [ObservableProperty]
    public partial MergeChoice Merge { get; set; }

    [ObservableProperty]
    public partial bool DeleteBranch { get; set; } = true;

    /// <summary>The comment (or review) being written.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(CommentCommand), nameof(RequestChangesCommand))]
    public partial string NewComment { get; set; } = "";

    bool HasComment => NewComment.Trim().Length > 0;

    [ObservableProperty]
    public partial bool IsBusy { get; private set; }

    [ObservableProperty]
    public partial string? Error { get; private set; }

    /// <summary>The tab shown: conversation, files or checks.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsConversation), nameof(IsFiles), nameof(IsChecks))]
    public partial string Tab { get; set; } = "conversation";

    public bool IsConversation => Tab == "conversation";

    public bool IsFiles => Tab == "files";

    public bool IsChecks => Tab == "checks";

    [RelayCommand]
    void ShowTab(string? tab) => Tab = tab ?? "conversation";

    [RelayCommand]
    void OpenCheck(CheckRow? row)
    {
        if (row?.Check.Url is { Length: > 0 } url)
            _window.Host.OpenUrl(url);
    }

    [RelayCommand]
    public async Task RefreshAsync()
    {
        IsBusy = true;
        try
        {
            PullRequest = await _provider.GetAsync(PullRequest.Number, default);
            var details = await _provider.DetailsAsync(PullRequest, default);
            var files = await _provider.FilesAsync(PullRequest, default);
            Replace(Comments, details.Comments.Select(c => new CommentRow(c)));
            Replace(Reviews, details.Reviews.Select(r => new ReviewRow(r)));
            Replace(Checks, details.Checks.Select(c => new CheckRow(c)));
            var selected = SelectedFile?.Path;
            Replace(Files, files.Select(f => new FileRow(f) { CommentCount = details.Comments.Count(c => c.Path == f.Path && c.Line is not null) }));
            SelectedFile = null;
            FilterFiles();
            if (ShownFiles.FirstOrDefault(f => f.Path == selected) is { } again)
                SelectedFile = again;
            OnPropertyChanged(nameof(FilesSummary));
            OnPropertyChanged(nameof(AddedText));
            OnPropertyChanged(nameof(DeletedText));
            OnPropertyChanged(nameof(HasReviews));
            OnPropertyChanged(nameof(HasChecks));
            OnPropertyChanged(nameof(FilesHeader));
            OnPropertyChanged(nameof(ChecksHeader));
            OnPropertyChanged(nameof(ReviewersText));
            Error = null;
        }
        catch (Exception ex) when (ex is PipelineException or IOException or HttpRequestException or TaskCanceledException or System.Text.Json.JsonException)
        {
            Error = ex.Message;
        }
        finally
        {
            IsBusy = false;
        }
    }

    static void Replace<T>(ObservableCollection<T> items, IEnumerable<T> with)
    {
        items.Clear();
        foreach (var item in with)
            items.Add(item);
    }

    /// <summary>A file against its version before the change (the merge base's, from the patch; else the target's).</summary>
    [RelayCommand]
    public async Task OpenFileAsync(FileRow? row)
    {
        if (row?.File is not { } file)
            return;
        try
        {
            var after = file.Letter == "D" ? "" : await _provider.FileAtAsync(PullRequest.HeadSha, file.Path, default) ?? "";
            var before = file.Letter == "A" ? ""
                : UnifiedPatch.Reverse(after, file.Patch) ?? await _provider.FileAtAsync(PullRequest.BaseSha, file.OldPath ?? file.Path, default) ?? "";
            var name = Path.GetFileName(file.Path);
            _window.Host.ShowDiff(Path.Combine(Repo.Repository.Root, file.Path), before, after,
                $"{Path.GetFileName(file.OldPath ?? file.Path)};{PullRequest.TargetBranch}", $"{name};{Prefix}{PullRequest.Number}",
                $"pull-request:{Repo.Name}{Prefix}{PullRequest.Number}:{file.Path}");
        }
        catch (Exception ex) when (ex is PipelineException or IOException or HttpRequestException)
        {
            Error = ex.Message;
        }
    }

    [RelayCommand(CanExecute = nameof(HasComment))]
    Task CommentAsync() => ActAsync(() => _provider.CommentAsync(PullRequest, NewComment.Trim(), default), L.T("Comment added."), clear: true);

    [RelayCommand]
    Task ApproveAsync() => ActAsync(() => _provider.ReviewAsync(PullRequest, ReviewVerdict.Approve, NewComment.Trim(), default), L.T("Approved."), clear: true);

    [RelayCommand(CanExecute = nameof(HasComment))]
    Task RequestChangesAsync() =>
        ActAsync(() => _provider.ReviewAsync(PullRequest, ReviewVerdict.RequestChanges, NewComment.Trim(), default), L.T("Changes requested."), clear: true);

    [RelayCommand]
    async Task MergeAsync()
    {
        var method = Merge;
        if (!await _window.ConfirmAsync($"{method.Text}?",
                L.F("Merge {0} ({1}) into {2}", $"{Prefix}{PullRequest.Number}", PullRequest.SourceBranch, PullRequest.TargetBranch)
                + (DeleteBranch && !PullRequest.IsFromFork ? L.F(", and delete {0} on the remote?", PullRequest.SourceBranch) : "?"), L.T("Merge")))
            return;
        await ActAsync(() => _provider.MergeAsync(PullRequest, method.Method, DeleteBranch, default), L.F("{0} merged.", $"{Short} {Prefix}{PullRequest.Number}"));
    }

    [RelayCommand]
    async Task CloseAsync()
    {
        if (!await _window.ConfirmAsync(L.F("Close {0}?", $"{Prefix}{PullRequest.Number}"), L.F("Close \"{0}\" without merging it?", PullRequest.Title), L.T("Close"), danger: true))
            return;
        await ActAsync(() => _provider.CloseAsync(PullRequest, default), L.F("{0} closed.", $"{Short} {Prefix}{PullRequest.Number}"));
    }

    [RelayCommand]
    async Task CheckoutAsync()
    {
        try
        {
            await _window.CheckoutAsync(PullRequest);
        }
        catch (InvalidOperationException ex)
        {
            Error = ex.Message;
        }
    }

    [RelayCommand]
    void OpenInBrowser()
    {
        if (PullRequest.Url.Length > 0)
            _window.Host.OpenUrl(PullRequest.Url);
    }

    /// <summary>The pull request as Claude Code's task: it reads it with its pull request tools and says what it finds.</summary>
    [RelayCommand]
    void AskClaude() => _window.Host.AskClaude(
        $"Review {_provider.Noun} {Prefix}{PullRequest.Number} (\"{PullRequest.Title}\", {PullRequest.SourceBranch} into {PullRequest.TargetBranch}) "
        + "of this repository: read it with mcp__karvon__pr_view and its changes with mcp__karvon__pr_diff, then tell me what is wrong or risky "
        + "and what you would change, file by file. Do not comment, approve or merge unless I ask.");

    async Task ActAsync(Func<Task> action, string done, bool clear = false)
    {
        IsBusy = true;
        try
        {
            await action();
            _window.Host.Status(done);
            if (clear)
                NewComment = "";
            Error = null;
        }
        catch (Exception ex) when (ex is PipelineException or IOException or HttpRequestException or TaskCanceledException)
        {
            Error = ex.Message;
        }
        finally
        {
            IsBusy = false;
        }
        await RefreshAsync();
        _ = _window.RefreshAsync();
    }

    public void Dispose()
    {
    }
}
