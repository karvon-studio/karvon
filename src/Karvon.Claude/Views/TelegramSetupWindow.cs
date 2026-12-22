using Avalonia;
using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Karvon.Claude.Remote;

namespace Karvon.Views;

/// <summary>
/// Telegram's remote control set up in three steps: the bot's token (checked with Telegram), a group with topics where the
/// bot is an administrator, and a code sent there, which pairs the group and the person who sent it. It shows how far it
/// got as it goes, and what is wrong in words.
/// </summary>
public sealed class TelegramSetupWindow : Window
{
    readonly TelegramRemote _remote;
    readonly TextBox _token;
    readonly Button _check;
    readonly TextBlock _tokenState;
    readonly TextBlock _groupText;
    readonly StackPanel _groupStep;
    readonly StackPanel _pairStep;
    readonly TextBox _code;
    readonly Button _copy;
    readonly Button _again;
    readonly TextBlock _pairState;
    readonly Border _session;
    readonly VsIcon _eye;

    static readonly IBrush Good = new SolidColorBrush(Karvon.Views.KarvonTheme.Color("#89D185"));
    static readonly IBrush Bad = new SolidColorBrush(Karvon.Views.KarvonTheme.Color("#F48771"));

    public TelegramSetupWindow(TelegramRemote remote)
    {
        _remote = remote;
        Title = L.T("Telegram Remote Control");
        Width = 560;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        ShowInTaskbar = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = Brush("VsEnvironmentBrush", "#1B1B1D");
        Foreground = Brush("VsTextBrush", "#E6E6E8");
        var muted = Brush("VsGrayTextBrush", "#A7A7AE");

        _token = new TextBox { Name = "Token", PasswordChar = '•', Watermark = "123456789:AA…" };
        _eye = new VsIcon { Kind = "Eye", Width = 14, Height = 14 };
        var show = new Button { Name = "ShowToken", Content = _eye, Padding = new Thickness(8, 0), VerticalAlignment = VerticalAlignment.Stretch };
        ToolTip.SetTip(show, L.T("Show the token"));
        show.Click += (_, _) =>
        {
            var shown = _token.PasswordChar != '\0';
            _token.PasswordChar = shown ? '\0' : '•';
            _eye.Kind = shown ? "EyeOff" : "Eye";
        };
        _check = new Button { Name = "Check", Content = L.T("Check"), MinWidth = 80, HorizontalContentAlignment = HorizontalAlignment.Center };
        _check.Click += async (_, _) => await CheckAsync();
        _token.KeyDown += async (_, e) =>
        {
            if (e.Key == Avalonia.Input.Key.Enter)
            {
                e.Handled = true;
                await CheckAsync();
            }
        };
        _tokenState = new TextBlock { Name = "TokenState", FontSize = 12, TextWrapping = TextWrapping.Wrap };

        _groupText = new TextBlock { TextWrapping = TextWrapping.Wrap, Foreground = muted };
        _groupStep = new StackPanel { Spacing = 6, Children = { Heading(L.T("2. A group with topics")), _groupText } };

        _code = new TextBox { Name = "Code", IsReadOnly = true, FontFamily = new FontFamily("monospace"), FontSize = 15 };
        _copy = new Button { Name = "Copy", Content = L.T("Copy"), MinWidth = 80, HorizontalContentAlignment = HorizontalAlignment.Center };
        _copy.Click += async (_, _) =>
        {
            if (Clipboard is { } clipboard && _code.Text is { Length: > 0 } text)
            {
                await clipboard.SetTextAsync(text);
                _copy.Content = L.T("Copied");
            }
        };
        _again = new Button { Name = "PairAgain", Content = L.T("Pair with another group"), IsVisible = false };
        _again.Click += (_, _) =>
        {
            _remote.BeginPairing();
            Refresh();
        };
        _pairState = new TextBlock { Name = "PairState", FontSize = 12, TextWrapping = TextWrapping.Wrap };
        _pairStep = new StackPanel
        {
            Spacing = 6,
            Children =
            {
                Heading(L.T("3. Pair it")),
                new TextBlock { TextWrapping = TextWrapping.Wrap, Foreground = muted, Text = L.T("Send this in the group. Whoever sends it there is the one Karvon hears; no one else, and nowhere else.") },
                new DockPanel { Children = { Docked(_copy, Dock.Right), _code } },
                _pairState,
                _again,
            },
        };
        _session = new Border
        {
            Name = "ForSession",
            Background = new SolidColorBrush(Karvon.Views.KarvonTheme.Color("#3A2A1E")),
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(12, 8),
            Child = new TextBlock
            {
                TextWrapping = TextWrapping.Wrap,
                Text = L.T("The vault has no passphrase: the token and the pairing are kept until Karvon closes. Set one (Tools > Vault > Set Passphrase) to keep them."),
            },
        };
        var close = new Button { Name = "Close", Content = L.T("Close"), IsCancel = true, MinWidth = 90, HorizontalContentAlignment = HorizontalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Right };
        close.Click += (_, _) => Close();

        Content = new StackPanel
        {
            Margin = new Thickness(20),
            Spacing = 14,
            Children =
            {
                new StackPanel
                {
                    Spacing = 6,
                    Children =
                    {
                        new TextBlock { Text = L.T("Remote control over Telegram"), FontSize = 17, FontWeight = FontWeight.SemiBold },
                        new TextBlock
                        {
                            TextWrapping = TextWrapping.Wrap, Foreground = muted,
                            Text = L.T("Your conversations in a Telegram group of yours: each in a topic of its own, what it does as it goes, its questions "
                                + "with Allow and Deny, its answer when it ends. A message in its topic is a prompt for it; one in General begins a new "
                                + "conversation. The token is kept in the vault's sealed part, which no agent reaches."),
                        },
                    },
                },
                new StackPanel
                {
                    Spacing = 6,
                    Children =
                    {
                        Heading(L.T("1. A bot")),
                        new TextBlock { TextWrapping = TextWrapping.Wrap, Foreground = muted, Text = L.T("In Telegram, send /newbot to @BotFather and paste the token it gives.") },
                        new DockPanel { Children = { Docked(_check, Dock.Right), Docked(show, Dock.Right), _token } },
                        _tokenState,
                    },
                },
                _groupStep,
                _pairStep,
                _session,
                close,
            },
        };
        _remote.Changed += OnChanged;
        Closed += (_, _) => _remote.Changed -= OnChanged;
        Refresh();
        Opened += (_, _) => Dispatcher.UIThread.Post(() => (_remote.Token is null ? _token : (Control)close).Focus());
    }

    void OnChanged() => Dispatcher.UIThread.Post(Refresh);

    async Task CheckAsync()
    {
        if ((_token.Text ?? "").Trim() is not { Length: > 0 } token)
            return;
        _check.IsEnabled = false;
        _tokenState.Text = L.T("Asking Telegram…");
        _tokenState.Foreground = Brush("VsGrayTextBrush", "#A7A7AE");
        var problem = await _remote.SetTokenAsync(token);
        _check.IsEnabled = true;
        if (problem is not null)
        {
            _tokenState.Text = problem;
            _tokenState.Foreground = Bad;
            return;
        }
        _token.Text = "";
        if (_remote.Pairing is null)
            _remote.BeginPairing();
        Refresh();
    }

    /// <summary>Each step as far as it got.</summary>
    void Refresh()
    {
        var hasToken = _remote.Token is not null;
        // The code first: once it was sent, the group is kept before the code goes.
        var code = _remote.PairingCode;
        var pairing = _remote.Pairing;
        if (hasToken && _tokenState.Foreground != Bad)
        {
            _tokenState.Text = _remote.BotName is { } name ? L.F("✓ The bot is set up: {0}. Paste another token to change it.", name) : L.T("✓ The bot is set up. Paste another token to change it.");
            _tokenState.Foreground = Good;
        }
        _groupStep.IsEnabled = _pairStep.IsEnabled = hasToken;
        _groupStep.Opacity = _pairStep.Opacity = hasToken ? 1 : 0.5;
        var bot = _remote.BotName ?? L.T("your bot");
        _groupText.Text = L.F("Create a group (or use one of yours), turn Topics on in its settings, and add {0} to it as an administrator who may manage topics.", bot);
        if (pairing is not null && code is null)
        {
            _code.Text = "";
            _code.IsVisible = _copy.IsVisible = false;
            _pairState.Text = L.F("✓ Paired with “{0}”: Karvon hears {1} alone there.", pairing.ChatTitle, pairing.UserName);
            _pairState.Foreground = Good;
            _again.IsVisible = true;
        }
        else
        {
            code = hasToken ? code ?? _remote.BeginPairing() : null;
            _code.Text = code is null ? "" : "/pair " + code;
            _code.IsVisible = _copy.IsVisible = true;
            // The state is in Karvon's language: compared with the waiting one as it says it.
            var state = _remote.State;
            _pairState.Text = !hasToken ? "" : pairing is not null ? L.F("Waiting for it to be sent… Until then Karvon stays paired with “{0}”.", pairing.ChatTitle) : code is not null && state == L.F("Waiting for “/pair {0}” in your group", code) ? L.T("Waiting for it to be sent… (the code is good for 15 minutes)") : state;
            _pairState.Foreground = Brush("VsGrayTextBrush", "#A7A7AE");
            _again.IsVisible = false;
        }
        _session.IsVisible = hasToken && _remote.IsForSession;
    }

    static TextBlock Heading(string text) => new() { Text = text, FontWeight = FontWeight.SemiBold };

    static Control Docked(Control control, Dock dock)
    {
        DockPanel.SetDock(control, dock);
        if (dock == Dock.Right)
            control.Margin = new Thickness(6, 0, 0, 0);
        return control;
    }

    static IBrush Brush(string resource, string fallback) =>
        Application.Current?.TryFindResource(resource, out var found) == true && found is IBrush brush ? brush : new SolidColorBrush(Karvon.Views.KarvonTheme.Color(fallback));
}
