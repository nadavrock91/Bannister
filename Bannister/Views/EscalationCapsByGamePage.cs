using Bannister.Models;
using Bannister.Services;

namespace Bannister.Views;

public sealed class EscalationCapsByGamePage : ModeThemedPage
{
    private sealed record Row(Game Game, int Level, int TotalExp, int Milestone, EscalationCapProgress? Cap,
        LevelCapStatus? Timing)
    {
        public bool NeedsSetup => Game.UseEscalationCaps &&
            (Cap == null || Cap.Cap.RequirementType == LevelCapRequirementType.NotSetUp);
        public string Status
        {
            get
            {
                if (Cap == null) return Game.UseEscalationCaps ? "Not set up" : "Off";
                if (!Game.UseEscalationCaps)
                    return Cap.RenewalText.Length > 0 ? $"Off · {Cap.RenewalText}" : "Off";
                if (Cap.Evaluation.State is LevelCapState.Blocking or LevelCapState.WillBlock)
                    return $"{ExpService.CapStatusText(Cap.Cap.Level, TotalExp)} · " +
                        (Cap.Cap.RequirementType == LevelCapRequirementType.NotSetUp
                            ? "Set up requirement"
                            : $"{(Cap.TargetActivity?.IsImageOnly == true ? ActivityNameView.Text(Cap.TargetActivity) : EscalationCapService.PlainRequirementText(Cap.Cap, Cap.TargetActivity))} · {Cap.ProgressText}");
                if (Cap.Cap.LiftedAt.HasValue) return "Lifted";
                if (Cap.IsStale) return Cap.RenewalText;
                string status = $"Set up · {(Cap.TargetActivity?.IsImageOnly == true ? ActivityNameView.Text(Cap.TargetActivity) : EscalationCapService.PlainRequirementText(Cap.Cap, Cap.TargetActivity))} · {Cap.ProgressText}";
                return Cap.RenewalText.Length > 0 ? $"{status} · {Cap.RenewalText}" : status;
            }
        }
    }

    private readonly AuthService _auth;
    private readonly GameService _games;
    private readonly ActivityService _activities;
    private readonly ExpService _exp;
    private readonly DatabaseService _db;
    private readonly PrivacyModeService _mode;
    private readonly EscalationCapService _caps;
    private readonly AppSettingsService _settings;
    private readonly Label _defaultLabel;
    private readonly Picker _filter;
    private readonly VerticalStackLayout _gridHost = new() { Spacing = 8 };
    private List<Row> _rows = [];
    private List<Row> _shownRows = [];
    private DataGridView? _grid;
    private bool _loading;
    private bool _subscribed;
    private int _request;

    public EscalationCapsByGamePage(AuthService auth, GameService games, ActivityService activities,
        ExpService exp, DatabaseService db, PrivacyModeService mode, EscalationCapService caps,
        AppSettingsService settings)
    {
        _auth = auth; _games = games; _activities = activities; _exp = exp;
        _db = db; _mode = mode; _caps = caps; _settings = settings;
        Title = "Escalation caps by game";
        _defaultLabel = Text("", ThemeKey.PageText2, 13);
        _filter = new Picker { Title = "Filter", ItemsSource = new[] { "All", "Opted in", "Opted out", "Needs setup" }, SelectedIndex = 0 };
        _filter.ThemeColor(Picker.TextColorProperty, ThemeKey.InputText)
            .ThemeColor(Picker.TitleColorProperty, ThemeKey.InputText)
            .ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.InputBackground);
        _filter.SelectedIndexChanged += (_, _) => Render(resetView: true);
        var content = new VerticalStackLayout { Padding = 20, Spacing = 12 };
        content.Children.Add(Text("Escalation caps by game", ThemeKey.PageText1, 24));
        content.Children.Add(_defaultLabel);
        var changeDefault = Button("Change default in Settings", ThemeKey.SecondaryButtonBackground);
        changeDefault.Clicked += async (_, _) => await Navigation.PushAsync(
            new SettingsPage(_auth, _db, Resolve<BackupService>(), Resolve<HomeButtonVisibilityService>()));
        content.Children.Add(changeDefault);
        if (_db.IsReadOnly)
            content.Children.Add(Text("View only on this secondary device. Sync to see changes.", ThemeKey.PageText2, 13));
        content.Children.Add(_filter);
        var bulk = new HorizontalStackLayout { Spacing = 8 };
        var on = Button("Turn on for all shown", ThemeKey.SuccessButtonBackground);
        var off = Button("Turn off for all shown", ThemeKey.ErrorButtonBackground);
        on.IsEnabled = off.IsEnabled = !_db.IsReadOnly;
        on.Clicked += async (_, _) => await BulkAsync(true);
        off.Clicked += async (_, _) => await BulkAsync(false);
        bulk.Children.Add(on); bulk.Children.Add(off);
        content.Children.Add(bulk);
        content.Children.Add(_gridHost);
        Content = new ScrollView { Orientation = ScrollOrientation.Both, Content = content };
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        if (!_subscribed) { PrivacyModeService.ModeChanged += ModeChanged; _subscribed = true; }
        await LoadAsync();
    }

    protected override void OnDisappearing()
    {
        if (_subscribed) { PrivacyModeService.ModeChanged -= ModeChanged; _subscribed = false; }
        base.OnDisappearing();
    }

    private void ModeChanged(object? sender, DisplayModeChangedEventArgs args)
    {
        if (string.Equals(args.Username, _auth.CurrentUsername, StringComparison.OrdinalIgnoreCase))
            Dispatcher.Dispatch(async () => await LoadAsync());
    }

    private async Task LoadAsync()
    {
        int request = ++_request;
        _loading = true;
        try
        {
            string? setting = await _settings.GetAsync(_auth.CurrentUsername, AppSettingsService.EscalationCapsNewGamesKey);
            var games = GameDisplayRules.Apply(await _games.GetGamesAsync(_auth.CurrentUsername),
                _mode.GetDisplayMode(_auth.CurrentUsername));
            var rows = new List<Row>();
            foreach (var game in games)
            {
                int totalExp = await _exp.GetTotalExpAsync(_auth.CurrentUsername, game.GameId);
                int level = ExpEngine.GetLevelFromTotalExp(totalExp);
                int milestone = EscalationCapService.NextMilestone(level);
                var progress = await _caps.GetProgressAsync(_auth.CurrentUsername, game.GameId, level, game.UseEscalationCaps);
                var pending = progress.FirstOrDefault(item => !item.Cap.LiftedAt.HasValue &&
                    item.Cap.Level <= level && item.Evaluation.State is LevelCapState.Blocking or LevelCapState.WillBlock);
                if (pending != null) milestone = pending.Cap.Level;
                var cap = progress.FirstOrDefault(item => item.Cap.Level == milestone);
                var timing = cap == null ? null : (await _exp.GetLevelCapStatusesAsync(_auth.CurrentUsername, game.GameId))
                    .FirstOrDefault(status => status.CapKey == cap.Cap.CapKey);
                rows.Add(new Row(game, level, totalExp, milestone, cap, timing));
            }
            if (request != _request) return;
            _rows = rows;
            _defaultLabel.Text = $"Default for new games: {(setting == "0" ? "Off" : "On")}";
            _loading = false;
            Render();
        }
        catch (InvalidOperationException ex) when (_db.IsReadOnly && ex.Message.Contains("fresh sync", StringComparison.OrdinalIgnoreCase))
        { await DisplayAlert("Fresh sync required", ex.Message, "OK"); }
        finally { _loading = false; }
    }

    private List<Row> Shown() => _filter.SelectedIndex switch
    {
        1 => _rows.Where(row => row.Game.UseEscalationCaps).ToList(),
        2 => _rows.Where(row => !row.Game.UseEscalationCaps).ToList(),
        3 => _rows.Where(row => row.NeedsSetup).ToList(),
        _ => _rows
    };

    private void Render(bool resetView = false)
    {
        if (_loading) return;
        _shownRows = Shown();
        var headers = new List<string> { "Game", "Opted in", "Current level", "Next milestone", "Next cap status", "Days capped", "Action" };
        var rows = _shownRows.Select(row => new List<string> { row.Game.DisplayName,
            row.Game.UseEscalationCaps ? "On" : "Off", row.Level.ToString(),
            $"Lv {row.Milestone}", row.Status, row.Timing?.DurationText ?? "",
            row.NeedsSetup ? "Set up" : "" }).ToList();
        if (_grid != null)
        {
            _grid.SetData(headers, rows, resetView);
            return;
        }
        var grid = DataGridView.Create(headers, rows)
            .WithSorting()
            .WithSortableTextColumn("Game", index => _shownRows[index].Game.DisplayName)
            .WithSortableNumberColumn("Opted in", index => _shownRows[index].Game.UseEscalationCaps ? 1 : 0)
            .WithSortableNumberColumn("Current level", index => _shownRows[index].Level)
            .WithSortableNumberColumn("Next milestone", index => _shownRows[index].Milestone)
            .WithSortableTextColumn("Next cap status", index => _shownRows[index].Status)
            .WithSortableNumberColumn("Days capped", index => _shownRows[index].Timing?.DaysCapped ?? -1)
            .WithWrappedColumn("Next cap status", 400)
            .WithFillColumn("Next cap status")
            .WithCellView((index, column) => Cell(_shownRows[index], column))
            .Build();
        _grid = grid;
        void SizeGrid() => grid.WidthRequest = Math.Max(680, Width - 40);
        SizeGrid();
        EventHandler sizeHandler = (_, _) => SizeGrid();
        SizeChanged += sizeHandler;
        grid.Unloaded += (_, _) => SizeChanged -= sizeHandler;
        _gridHost.Children.Clear();
        _gridHost.Children.Add(grid);
    }

    private View? Cell(Row row, int column)
    {
        if (column == 4 && row.Cap?.TargetActivity?.IsImageOnly == true)
        {
            var stack = new VerticalStackLayout { Spacing = 2 };
            stack.Children.Add(ActivityNameView.Create(this, row.Cap.TargetActivity));
            stack.Children.Add(Text(row.Status, ThemeKey.CardText2, 12));
            return stack;
        }
        if (column == 1)
        {
            var toggle = new Switch { IsToggled = row.Game.UseEscalationCaps, IsEnabled = !_db.IsReadOnly,
                VerticalOptions = LayoutOptions.Center, HorizontalOptions = LayoutOptions.Center };
#if WINDOWS
            toggle.HandlerChanged += (_, _) =>
            {
                if (toggle.Handler?.PlatformView is Microsoft.UI.Xaml.Controls.ToggleSwitch native)
                { native.OnContent = ""; native.OffContent = ""; }
            };
#endif
            toggle.Toggled += async (_, args) =>
            {
                if (_loading || _db.IsReadOnly || row.Game.UseEscalationCaps == args.Value) return;
                row.Game.UseEscalationCaps = args.Value;
                await _games.UpdateGameAsync(row.Game);
                await LoadAsync();
            };
            return toggle;
        }
        if (column != 6 || !row.NeedsSetup) return null;
        var button = Button("Set up", ThemeKey.InfoButtonBackground);
        button.IsEnabled = !_db.IsReadOnly;
        button.Clicked += async (_, _) =>
        {
            var cap = await _caps.EnsurePlaceholderAsync(_auth.CurrentUsername, row.Game.GameId, row.Milestone);
            await EscalationCapSetupPopup.ShowAsync(this, _caps, _activities, cap);
            await LoadAsync();
        };
        return button;
    }

    private async Task BulkAsync(bool enabled)
    {
        if (_db.IsReadOnly) { ReadOnlyModeNotifier.ShowBlockedWriteMessage(); return; }
        var affected = Shown().Where(row => row.Game.UseEscalationCaps != enabled).ToList();
        if (affected.Count == 0) return;
        var confirmation = new TaskCompletionSource<bool>();
        var message = (new Label { Text = $"Turn {(enabled ? "on" : "off")} escalation caps for {affected.Count} games?" })
            .ThemeColor(Label.TextColorProperty, ThemeKey.CardText1);
        var footer = new HorizontalStackLayout { Spacing = 8, HorizontalOptions = LayoutOptions.End };
        var cancel = Button("Cancel", ThemeKey.SecondaryButtonBackground);
        var confirm = Button("Confirm", enabled ? ThemeKey.SuccessButtonBackground : ThemeKey.ErrorButtonBackground);
        footer.Children.Add(cancel); footer.Children.Add(confirm);
        ViewportPopupHandle? popup = null;
        cancel.Clicked += (_, _) => { popup?.Close(); confirmation.TrySetResult(false); };
        confirm.Clicked += (_, _) => { popup?.Close(); confirmation.TrySetResult(true); };
        popup = ViewportPopup.Show(this, message, footer,
            (new Label { Text = "Confirm escalation caps", FontSize = 18, FontAttributes = FontAttributes.Bold })
                .ThemeColor(Label.TextColorProperty, ThemeKey.CardText1), 460, 320);
        if (!await confirmation.Task) return;
        foreach (var row in affected)
        {
            row.Game.UseEscalationCaps = enabled;
            await _games.UpdateGameAsync(row.Game);
        }
        await LoadAsync();
    }

    private static T Resolve<T>() where T : class =>
        (T?)Application.Current?.Handler?.MauiContext?.Services.GetService(typeof(T))
        ?? throw new InvalidOperationException($"{typeof(T).Name} is not registered.");

    private static Label Text(string text, ThemeKey key, double size) =>
        (new Label { Text = text, FontSize = size })
        .ThemeColor(Label.TextColorProperty, key, key, classifyPageText: true);

    private static Button Button(string text, ThemeKey background) =>
        (new Button { Text = text, Padding = new Thickness(12, 0), HeightRequest = 40 })
        .ThemeColor(VisualElement.BackgroundColorProperty, background)
        .ThemeColor(Microsoft.Maui.Controls.Button.TextColorProperty, ThemeKey.ButtonPrimaryText);
}
