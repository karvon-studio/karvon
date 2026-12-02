using Avalonia.Controls;
using Avalonia.Input;

namespace Karvon.Jira.Views;

/// <summary>An issue's page (see <see cref="ViewModels.JiraIssuePageViewModel"/>).</summary>
public partial class JiraIssuePageView : UserControl
{
    public JiraIssuePageView() => InitializeComponent();

    /// <summary>Ctrl+Enter sends the comment (Enter goes on to a new line).</summary>
    void OnCommentKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && e.KeyModifiers.HasFlag(KeyModifiers.Control) && DataContext is ViewModels.JiraIssuePageViewModel vm
            && vm.CommentCommand.CanExecute(null))
        {
            vm.CommentCommand.Execute(null);
            e.Handled = true;
        }
    }
}
