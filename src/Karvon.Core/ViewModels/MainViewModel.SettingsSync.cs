using System.Text.Json.Nodes;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.Input;
using Karvon.Services;

namespace Karvon.ViewModels;

/// <summary>
/// Settings Sync (Tools > Settings Sync): the preferences kept in a folder that syncs (Dropbox's, Syncthing's, a share's)
/// or in a secret GitHub gist (the Pipelines module's, through gh), and taken from there on the user's other machines.
/// Synced when Karvon starts, a moment after a synced setting changes, and when asked.
/// </summary>
public partial class MainViewModel
{
    static readonly TimeSpan SettingsSyncDelay = TimeSpan.FromSeconds(3);
    DispatcherTimer? _settingsSyncTimer;
    bool _syncingSettings;

    /// <summary>Where the settings can be kept: a folder, and the modules' (GitHub).</summary>
    public IReadOnlyList<SettingsSyncTarget> SettingsSyncTargets =>
    [
        new("folder", "A folder", "A folder another tool syncs between the machines (Dropbox, Syncthing, OneDrive, a share): karvon-settings.json in it.",
            state => new FolderSettingsStore(state.Location ?? throw new InvalidOperationException("Settings Sync has no folder."))),
        .. Modules.SelectMany(m => m.SettingsSyncTargets),
    ];

    public bool IsSettingsSyncOn => Settings.Sync is not null;

    void WatchSettingsSync()
    {
        // A synced setting changed: sent a moment after (several changes, once).
        Settings.Saved += () => Dispatcher.UIThread.Post(() =>
        {
            if (Settings.Sync is not { } state || _syncingSettings || state.Last == SettingsSync.Of(Settings).ToJsonString())
                return;
            _settingsSyncTimer ??= new DispatcherTimer(SettingsSyncDelay, DispatcherPriority.Background, async (_, _) =>
            {
                _settingsSyncTimer!.Stop();
                await SyncSettingsAsync();
            });
            _settingsSyncTimer.Stop();
            _settingsSyncTimer.Start();
        });
        // When Karvon starts: what the other machines changed comes.
        if (Settings.Sync is not null)
            Dispatcher.UIThread.Post(() => _ = SyncSettingsAsync(), DispatcherPriority.Background);
    }

    [RelayCommand]
    async Task TurnOnSettingsSync()
    {
        if (Dialogs is null)
            return;
        var targets = SettingsSyncTargets;
        var choice = targets.Count == 1 ? L.T(targets[0].Name)
            : await Dialogs.PickAsync(L.T("Turn On Settings Sync"), L.T("Keep the settings in"), [.. targets.Select(t => L.T(t.Name))], L.T(targets[^1].Name));
        if (targets.FirstOrDefault(t => L.T(t.Name) == choice) is not { } target)
            return;
        var state = new SettingsSyncState { Target = target.Id };
        if (target.Id == "folder")
        {
            if (await Dialogs.PickFolderAsync(L.T("A folder to keep the settings in (Dropbox, Syncthing, a share)")) is not { } folder)
                return;
            state.Location = folder;
        }
        Settings.Sync = state;
        if (!await SyncSettingsAsync(firstTime: true))
            Settings.Sync = null;
        Settings.Save();
        OnPropertyChanged(nameof(IsSettingsSyncOn));
    }

    [RelayCommand]
    Task SyncSettingsNow() => SyncSettingsAsync();

    [RelayCommand]
    void TurnOffSettingsSync()
    {
        Settings.Sync = null;
        Settings.Save();
        OnPropertyChanged(nameof(IsSettingsSyncOn));
        SetStatus("Settings Sync is off: the settings kept there stay there.");
    }

    /// <summary>
    /// The settings merged with those kept there (what changed here since the last sync stays here's, the rest comes
    /// from there), then put there when they differ. The first time, when both have settings that differ, the user
    /// chooses whose. False when it could not.
    /// </summary>
    internal async Task<bool> SyncSettingsAsync(bool firstTime = false)
    {
        if (Settings.Sync is not { } state || _syncingSettings)
            return false;
        if (SettingsSyncTargets.FirstOrDefault(t => t.Id == state.Target) is not { } target)
        {
            SetStatus(L.F("Settings Sync keeps the settings in {0}, which no module here offers (its module is off).", state.Target));
            return false;
        }
        _syncingSettings = true;
        try
        {
            var store = target.Open(state);
            var theirs = await store.ReadAsync(CancellationToken.None);
            var mine = SettingsSync.Of(Settings);
            JsonObject merged;
            if (theirs is null)
                merged = mine;
            else if (firstTime && !SettingsSync.Same(mine, theirs.Settings))
            {
                var take = Dialogs is null ? true : await Dialogs.ConfirmAsync(L.T("Turn On Settings Sync"),
                    L.F("{0} has the settings of {1} ({2:g}), not this machine's. Use them here? No puts this machine's there in their place.",
                        store.Name, theirs.Machine.Length > 0 ? theirs.Machine : L.T("another machine"), theirs.Written.LocalDateTime));
                if (take is null)
                    return false;
                merged = take == true ? theirs.Settings : mine;
            }
            else
                merged = SettingsSync.Merge(state.Last is { } last ? JsonNode.Parse(last) as JsonObject : null, mine, theirs.Settings);
            if (!SettingsSync.Same(merged, mine))
            {
                SettingsSync.Apply(Settings, merged);
                OnSyncedSettingsApplied();
            }
            if (theirs is null || !SettingsSync.Same(merged, theirs.Settings))
                await store.WriteAsync(new SyncedSettings(merged, DateTimeOffset.Now, Environment.MachineName), CancellationToken.None);
            state.Last = merged.ToJsonString();
            state.LastSynced = DateTimeOffset.Now;
            Settings.Save();
            SetStatus(L.F("Settings synced with {0}.", store.Name));
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or System.Text.Json.JsonException)
        {
            SetStatus(L.F("Settings Sync failed: {0}", ex.Message));
            return false;
        }
        finally
        {
            _syncingSettings = false;
        }
    }

    /// <summary>Settings came from another machine: what shows them follows.</summary>
    void OnSyncedSettingsApplied()
    {
        foreach (var name in new[] { nameof(InlayHints), nameof(CodeLens), nameof(StickyScroll), nameof(Minimap), nameof(LineBlame), nameof(MarkdownPreview) })
            OnPropertyChanged(name);
        Editor.EditorHost.DefaultZoom = Math.Clamp(Settings.EditorZoom, Editor.EditorHost.MinZoom, Editor.EditorHost.MaxZoom);
        foreach (var editor in Editors)
            ApplyEditorView(editor.Host);
        if (Karvon.Claude.ClaudeLanguage.Has(Settings.UiLanguage))
            Karvon.Claude.ClaudeLanguage.Instance.Language = Settings.UiLanguage;
    }
}
