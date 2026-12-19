using Bannister.Services;

namespace Bannister.Views;

internal static class MagentaAutoCropSettingsView
{
    public static View Create(ModeThemedPage page)
    {
        var stack = new VerticalStackLayout { Spacing = 9 };
        stack.Children.Add(MediaDialogs.Label("Auto-crop magenta grids", ThemeKey.CardText1, 18));
        var ask = new Switch { IsToggled = MagentaAutoCropPreferences.AskWhenLoading };
        stack.Children.Add(new HorizontalStackLayout
        {
            Spacing = 8,
            Children = { ask, MediaDialogs.Label("Ask to auto-crop when loading grids") }
        });
        stack.Children.Add(MediaDialogs.Label("Default answer", ThemeKey.CardText2));
        var mode = MediaDialogs.StylePicker(new Picker { Title = "Default answer" });
        mode.Items.Add(MagentaAutoCropPreferences.Ask);
        mode.Items.Add(MagentaAutoCropPreferences.AlwaysAuto);
        mode.Items.Add(MagentaAutoCropPreferences.AlwaysManual);
        mode.SelectedItem = MagentaAutoCropPreferences.DefaultAnswer;
        mode.SelectedIndexChanged += (_, _) =>
        {
            if (mode.SelectedItem is string answer)
                MagentaAutoCropPreferences.DefaultAnswer = answer;
        };
        ask.Toggled += (_, _) =>
        {
            MagentaAutoCropPreferences.AskWhenLoading = ask.IsToggled;
            if (ask.IsToggled &&
                MagentaAutoCropPreferences.DefaultAnswer == MagentaAutoCropPreferences.AlwaysManual)
                mode.SelectedItem = MagentaAutoCropPreferences.Ask;
        };
        stack.Children.Add(mode);
        stack.Children.Add(MediaDialogs.Label(MagentaAutoCropPreferences.Explanation,
            ThemeKey.CardText2, 12));
        var copy = MediaDialogs.Button("Copy instruction", ThemeKey.InfoButtonBackground);
        copy.Clicked += async (_, _) => await ClipboardFeedback.CopyAsync(page,
            MagentaAutoCropPreferences.GeneratorInstruction, "Instruction copied.");
        stack.Children.Add(copy);
        return stack;
    }
}
