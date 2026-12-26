using Bannister.Models;
using Bannister.Services;
using Microsoft.Extensions.DependencyInjection;

namespace Bannister.Views;

internal static class CappedPossibleFlow
{
    private static readonly HashSet<string> RepairOffersShown = new(StringComparer.Ordinal);
    private static CappedPossibleService? Service(ContentPage page) =>
        page.Handler?.MauiContext?.Services.GetService<CappedPossibleService>();

    private static Label Text(string value, int size = 14, bool bold = false) =>
        (new Label { Text = value, FontSize = size,
            FontAttributes = bold ? FontAttributes.Bold : FontAttributes.None,
            LineBreakMode = LineBreakMode.WordWrap })
            .ThemeColor(Label.TextColorProperty, bold ? ThemeKey.CardText1 : ThemeKey.CardText2);

    private static Button Action(string label, ThemeKey background, ThemeKey foreground) =>
        (new Button { Text = label, FontSize = 14, FontAttributes = FontAttributes.Bold,
            MinimumHeightRequest = 44 })
            .ThemeColor(VisualElement.BackgroundColorProperty, background)
            .ThemeColor(Button.TextColorProperty, foreground);

    private static View ActivityVisual(ContentPage page, Activity activity, int titleSize,
        double imageSize)
    {
        if (activity.IsImageOnly)
            return ActivityNameView.Create(page, activity, fontSize: titleSize,
                imageSize: imageSize, rowHeight: imageSize + 16, maximumWidth: 540);
        var visual = DailyDeadlineViewHelper.BuildActivityVisual(activity, preferImage: true);
        View thumbnail = visual is Image ? visual :
            (new Label { Text = "🖼", FontSize = imageSize * 0.45,
                VerticalOptions = LayoutOptions.Center })
                .ThemeColor(Label.TextColorProperty, ThemeKey.CardText2);
        thumbnail.WidthRequest = imageSize;
        thumbnail.HeightRequest = imageSize;
        var row = new Grid { ColumnDefinitions = { new(GridLength.Auto), new(GridLength.Star) },
            ColumnSpacing = 10, MinimumHeightRequest = imageSize + 10 };
        row.Add(thumbnail, 0, 0);
        row.Add(ActivityNameView.Create(page, activity, fontSize: titleSize), 1, 0);
        return row;
    }

    public static async Task OfferNewAsync(ContentPage page, Activity activity)
    {
        var service = Service(page);
        if (service == null || !activity.CappedPossiblePromptPending || activity.Id <= 0) return;
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var header = new VerticalStackLayout { Spacing = 8 };
        header.Children.Add(Text($"Lv {activity.CappedPossibleLevel} locked", 18, true));
        header.Children.Add(ActivityVisual(page, activity, 22, 82));
        var body = Text($"Lv {activity.CappedPossibleLevel} is locked, so this activity is being moved to Possible until you unlock it.");
        var buttons = new VerticalStackLayout { Spacing = 7 };
        var move = Action("Move to Possible", ThemeKey.SuccessButtonBackground, ThemeKey.ButtonPrimaryText);
        var active = Action("Add as Active anyway", ThemeKey.SecondaryButtonBackground, ThemeKey.ButtonPrimaryText);
        var optOut = Action("Don't do this for this game", ThemeKey.NeutralButtonBackground, ThemeKey.NeutralButtonText);
        buttons.Children.Add(move); buttons.Children.Add(active); buttons.Children.Add(optOut);
        ViewportPopupHandle? popup = null;
        bool closing = false;
        async Task ChooseAsync(Func<Task> operation)
        {
            if (closing) return;
            closing = true;
            try { await operation(); }
            finally { popup?.Close(); done.TrySetResult(); }
        }
        move.Clicked += async (_, _) => await ChooseAsync(() => service.KeepAsync(activity));
        active.Clicked += async (_, _) => await ChooseAsync(() => service.ActivateAsync(activity));
        optOut.Clicked += async (_, _) => await ChooseAsync(() => service.OptOutAsync(activity));
        EventHandler? disappearing = null;
        disappearing = (_, _) =>
        {
            page.Disappearing -= disappearing;
            if (!closing) _ = service.KeepAsync(activity);
            done.TrySetResult();
        };
        page.Disappearing += disappearing;
        ViewportPopup.GuardInitialActions(buttons);
        popup = ViewportPopup.Show(page, body, buttons, header, 620, 620);
        await done.Task;
        page.Disappearing -= disappearing;
    }

    public static async Task OfferPendingAsync(ContentPage page, string username, string gameId)
    {
        var service = Service(page);
        if (service == null) return;
        foreach (var activity in (await service.WaitingAsync(username, gameId))
            .Where(item => item.CappedPossiblePromptPending))
            await OfferNewAsync(page, activity);
    }

    public static async Task OfferRepairAsync(ContentPage page, string username, string gameId)
    {
        var service = Service(page);
        if (service == null || !RepairOffersShown.Add(username + "\n" + gameId)) return;
        EventHandler? disappearing = null;
        try
        {
        var candidates = await service.RepairableStreaksAsync(username, gameId);
        if (candidates.Count == 0) return;
        var rows = new List<(Activity Activity, CheckBox Check)>();
        var body = new VerticalStackLayout { Spacing = 10 };
        body.Children.Add(Text("These Possible activities started an empty streak attempt. Park them until activation? Only attempts with no completions can be converted."));
        foreach (var activity in candidates)
        {
            var check = new CheckBox { IsChecked = true };
            var row = new Grid { ColumnDefinitions = { new(GridLength.Auto), new(GridLength.Star) } };
            row.Add(check, 0, 0);
            row.Add(ActivityVisual(page, activity, 17, 64), 1, 0);
            body.Children.Add(row);
            rows.Add((activity, check));
        }
        var buttons = new VerticalStackLayout { Spacing = 8 };
        var convert = Action("Park selected empty attempts", ThemeKey.SuccessButtonBackground, ThemeKey.ButtonPrimaryText);
        var keep = Action("Keep as they are", ThemeKey.NeutralButtonBackground, ThemeKey.NeutralButtonText);
        buttons.Children.Add(convert);
        buttons.Children.Add(keep);
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        ViewportPopupHandle? popup = null;
        convert.Clicked += async (_, _) =>
        {
            try
            {
                foreach (var row in rows.Where(row => row.Check.IsChecked))
                    await service.ParkEmptyStreakAsync(row.Activity.Id);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Parked streak conversion skipped: {ex}");
            }
            finally
            {
                try { popup?.Close(); }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine($"Parked streak popup close skipped: {ex}");
                }
                done.TrySetResult();
            }
        };
        keep.Clicked += (_, _) =>
        {
            try { popup?.Close(); }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Parked streak popup close skipped: {ex}");
            }
            done.TrySetResult();
        };
        disappearing = (_, _) => { page.Disappearing -= disappearing; done.TrySetResult(); };
        page.Disappearing += disappearing;
        popup = ViewportPopup.Show(page, body, buttons,
            Text("Park empty streak attempts", 18, true), 700, 720);
        await done.Task;
        page.Disappearing -= disappearing;
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Parked streak offer skipped: {ex}");
        }
        finally
        {
            if (disappearing != null) page.Disappearing -= disappearing;
        }
    }

    public static async Task<int> ReleasedCountAsync(ContentPage page, string username, string gameId)
    {
        var service = Service(page);
        return service == null ? 0 : (await service.ReleasedAsync(username, gameId)).Count;
    }

    public static async Task OfferReleaseAsync(ContentPage page, string username, string gameId,
        bool automatic = false)
    {
        var service = Service(page);
        if (service == null) return;
        var released = await service.ReleasedAsync(username, gameId);
        if (released.Count == 0 || automatic && released.All(item => item.CappedPossibleReleaseNotified)) return;

        var checkedRows = new List<(Activity Activity, CheckBox Check)>();
        var body = new VerticalStackLayout { Spacing = 10 };
        foreach (var activity in released)
        {
            var check = new CheckBox { IsChecked = true };
            var row = new Grid { ColumnDefinitions = { new(GridLength.Auto), new(GridLength.Star) },
                ColumnSpacing = 8 };
            row.Add(check, 0, 0);
            var details = new VerticalStackLayout { Spacing = 3 };
            details.Children.Add(ActivityVisual(page, activity, 17, 64));
            details.Children.Add(Text($"Moved from Lv {activity.CappedPossibleLevel} cap" +
                (activity.PendingStreakAttempt
                    ? $" · will be a streak attempt ({activity.PendingStreakTargetDays} days)" : ""), 12));
            row.Add(details, 1, 0);
            body.Children.Add(row);
            checkedRows.Add((activity, check));
        }
        var bulk = new HorizontalStackLayout { Spacing = 8 };
        var checkAll = Action("Check all", ThemeKey.SecondaryButtonBackground, ThemeKey.ButtonPrimaryText);
        var uncheckAll = Action("Uncheck all", ThemeKey.NeutralButtonBackground, ThemeKey.NeutralButtonText);
        checkAll.Clicked += (_, _) => checkedRows.ForEach(row => row.Check.IsChecked = true);
        uncheckAll.Clicked += (_, _) => checkedRows.ForEach(row => row.Check.IsChecked = false);
        bulk.Children.Add(checkAll); bulk.Children.Add(uncheckAll);
        body.Children.Insert(0, bulk);

        var footer = new VerticalStackLayout { Spacing = 7 };
        var activate = Action("Move selected to Active", ThemeKey.SuccessButtonBackground, ThemeKey.ButtonPrimaryText);
        var keep = Action("Keep in Possible", ThemeKey.NeutralButtonBackground, ThemeKey.NeutralButtonText);
        footer.Children.Add(activate); footer.Children.Add(keep);
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        ViewportPopupHandle? popup = null;
        bool closing = false;
        async Task CompleteAsync(bool moveSelected)
        {
            if (closing) return;
            closing = true;
            try
            {
                if (moveSelected)
                    foreach (var row in checkedRows.Where(row => row.Check.IsChecked))
                        await service.ActivateAsync(row.Activity);
                await service.MarkReleaseNotifiedAsync(released.Where(item => item.IsPossible));
            }
            finally { popup?.Close(); done.TrySetResult(); }
        }
        activate.Clicked += async (_, _) => await CompleteAsync(true);
        keep.Clicked += async (_, _) => await CompleteAsync(false);
        EventHandler? disappearing = null;
        disappearing = (_, _) => { page.Disappearing -= disappearing; done.TrySetResult(); };
        page.Disappearing += disappearing;
        string levelLabel = released.Select(activity => activity.CappedPossibleLevel).Distinct().Count() == 1
            ? $"Lv {released[0].CappedPossibleLevel} cap" : "level caps";
        popup = ViewportPopup.Show(page, body, footer,
            Text($"These activities were moved to Possible because of the {levelLabel}. Move them to Active?", 18, true),
            700, 720);
        await done.Task;
        page.Disappearing -= disappearing;
    }
}
