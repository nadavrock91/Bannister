using Bannister.Services;

namespace Bannister.Views;

internal sealed class EscalationChoiceView
{
    public VerticalStackLayout Content { get; } = new() { Spacing = 9 };
    public bool IsYes { get; private set; }
    public string Type => EscalationHistoryService.Types[Math.Max(0, _type.SelectedIndex)];
    public string From => _from.Text ?? "";
    public string To => _to.Text ?? "";

    private readonly Picker _type;
    private readonly Editor _from;
    private readonly Editor _to;

    public EscalationChoiceView(string gameName, bool alreadyCounted)
    {
        Label Label(string value, int size = 15) =>
            (new Label { Text = value, FontSize = size, LineBreakMode = LineBreakMode.WordWrap })
            .ThemeColor(Microsoft.Maui.Controls.Label.TextColorProperty, ThemeKey.CardText1);
        Editor Input(string hint) => (new Editor { Placeholder = hint, FontSize = 15,
            AutoSize = EditorAutoSizeOption.TextChanges, MinimumHeightRequest = 58 })
            .ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.InputBackground)
            .ThemeColor(Editor.TextColorProperty, ThemeKey.InputText)
            .ThemeColor(Editor.PlaceholderColorProperty, ThemeKey.InputText);

        Content.Children.Add(Label($"Is this an escalation in {gameName}?", 17));
        if (alreadyCounted)
        {
            Content.Children.Add(Label($"Already counted as an escalation in {gameName} this month"));
        }
        else
        {
            var answers = new HorizontalStackLayout { Spacing = 8 };
            var yes = AnswerButton("Yes");
            var no = AnswerButton("No");
            answers.Children.Add(yes);
            answers.Children.Add(no);
            Content.Children.Add(answers);
            yes.Clicked += (_, _) => { IsYes = true; Update(); };
            no.Clicked += (_, _) => { IsYes = false; Update(); };
            void Update()
            {
                yes.Opacity = IsYes ? 1 : 0.6;
                no.Opacity = IsYes ? 0.6 : 1;
                _details.IsVisible = IsYes;
            }
            Update();
        }

        _type = (new Picker { ItemsSource = EscalationHistoryService.Types.ToList(),
            SelectedIndex = 4, Title = "Type (optional)" })
            .ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.InputBackground)
            .ThemeColor(Picker.TextColorProperty, ThemeKey.InputText);
        _from = Input("From (optional)");
        _to = Input("To (optional)");
        _details.Children.Add(Label("Type and from → to (optional)", 14));
        _details.Children.Add(_type);
        _details.Children.Add(_from);
        _details.Children.Add(_to);
        _details.IsVisible = false;
        Content.Children.Add(_details);
    }

    private readonly VerticalStackLayout _details = new() { Spacing = 7 };

    private static Button AnswerButton(string text) => (new Button { Text = text,
        MinimumWidthRequest = 75, FontSize = 15 })
        .ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.SecondaryButtonBackground)
        .ThemeColor(Button.TextColorProperty, ThemeKey.ButtonPrimaryText);
}
