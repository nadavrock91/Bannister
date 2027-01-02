using Bannister.Services;

namespace Bannister.Views;

public partial class ClipsExperimentPage
{
    private readonly Dictionary<(int Post, int Platform), SemaphoreSlim> _fieldWrites = [];
    private SemaphoreSlim FieldWriteGate(int post, int platform = -1)
    {
        if (!_fieldWrites.TryGetValue((post, platform), out var gate)) _fieldWrites[(post, platform)] = gate = new(1, 1);
        return gate;
    }

    private sealed class NumericField
    {
        public Editor Input { get; }
        public View Body { get; }
        private readonly Label _feedback;
        private readonly Label _label;
        private readonly Func<string, string?> _validate;
        private readonly Func<string, Task>? _save;
        private readonly Func<Exception, Task>? _failed;
        private readonly ThemeKey _textRole;
        private string _saved;
        private bool _syncing;
        private int _version, _requested = -1, _pending;
        public bool Dirty => (Input.Text ?? "") != _saved || _pending > 0;
        public event Action? Changed;

        public NumericField(string label, string value, double width, bool onCard, bool readOnly,
            Func<string, string?> validate, Func<string, Task>? save = null, Func<Exception, Task>? failed = null, bool numeric = true)
        {
            _saved = value; _validate = validate; _save = save; _failed = failed;
            _textRole = onCard ? ThemeKey.CardText2 : ThemeKey.PageText1;
            Input = MediaDialogs.StyleEditor(new Editor { Text = value, WidthRequest = width, MinimumHeightRequest = 48,
                AutoSize = EditorAutoSizeOption.TextChanges, Keyboard = numeric ? Keyboard.Numeric : Keyboard.Default, FontSize = 14, IsReadOnly = readOnly });
            SemanticProperties.SetDescription(Input, label);
            _feedback = MediaDialogs.Label("", _textRole, 12);
            _feedback.MinimumHeightRequest = 18; // Keep the row steady when Saved comes/goes.
            _label = MediaDialogs.Label(label, _textRole, 13);
            Body = new VerticalStackLayout { WidthRequest = width, Spacing = 2, Children = { _label, Input, _feedback } };
            Input.TextChanged += (_, _) => {
                if (_syncing) return;
                _version++; Validate(); Changed?.Invoke();
            };
            if (numeric) WireNumericCommit(Input, CommitAsync);
            else Input.Unfocused += async (_, _) => await CommitAsync();
            Validate();
        }
        public bool Validate()
        {
            string? error = _validate(Input.Text ?? "");
            Feedback(error ?? "", error != null);
            return error == null;
        }
        public void Error(string message) => Feedback(message, true);
        public void SetLabel(string text) { _label.Text=text; SemanticProperties.SetDescription(Input,text); }
        private void Feedback(string text, bool error = false)
        {
            _feedback.Text = text;
            _feedback.ThemeColor(Label.TextColorProperty, error ? ThemeKey.ErrorText : _textRole);
        }
        public async Task CommitAsync()
        {
            if (Input.IsReadOnly || _requested == _version) return;
            if (!Dirty || _save == null) { if (_feedback.Text != "Saved") Validate(); return; }
            if (!Validate()) return;
            int version = _version; _requested = version; string text = Input.Text ?? "";
            _pending++;
            Feedback("Saving…");
            try {
                // Save starts now and captures this edit before waiting for its write turn.
                await _save(text);
                _saved = text;
                if (_version == version) { Feedback("Saved"); _ = ClearSavedAsync(version); }
            }
            catch (Exception ex) {
                if (_requested == version) _requested = -1;
                if (_version == version) Feedback("Not saved · leave box to retry", true);
                if (_failed != null) await _failed(ex);
            }
            finally { _pending--; }
        }
        private async Task ClearSavedAsync(int version)
        {
            await Task.Delay(1600);
            if (_version == version && _feedback.Text == "Saved") Feedback("");
        }
        public void Sync(string text)
        {
            if (Dirty || Input.IsFocused || text == _saved) return;
            Set(text);
        }
        public void Set(string text)
        {
            _syncing = true;
            try { _saved = text; Input.Text = text; _version++; _requested = -1; Validate(); }
            finally { _syncing = false; }
        }
    }

    private static void WireNumericCommit(Editor editor, Func<Task> commit)
    {
        editor.Unfocused += async (_, _) => await commit();
        editor.Completed += async (_, _) => await commit();
        // Only intercept an actual Enter key. Pasting multiple lines remains intact
        // and is rejected by validation rather than truncated or silently submitted.
#if WINDOWS
        Microsoft.UI.Xaml.Controls.TextBox? native = null;
        async void Key(object sender, Microsoft.UI.Xaml.Input.KeyRoutedEventArgs args)
        {
            if (args.Key != Windows.System.VirtualKey.Enter) return;
            args.Handled = true; await commit();
        }
        editor.HandlerChanged += (_, _) => {
            if (native != null) native.PreviewKeyDown -= Key;
            native = editor.Handler?.PlatformView as Microsoft.UI.Xaml.Controls.TextBox;
            if (native != null) native.PreviewKeyDown += Key;
        };
#elif ANDROID
        Android.Widget.EditText? native = null;
        async void Key(object? sender, Android.Views.View.KeyEventArgs args)
        {
            if (args.KeyCode != Android.Views.Keycode.Enter) return;
            args.Handled = true;
            if (args.Event?.Action == Android.Views.KeyEventActions.Down) await commit();
        }
        async void Action(object? sender, Android.Widget.TextView.EditorActionEventArgs args)
        {
            if (args.ActionId is not (Android.Views.InputMethods.ImeAction.Done or Android.Views.InputMethods.ImeAction.Next or Android.Views.InputMethods.ImeAction.Go)) return;
            args.Handled = true; await commit();
        }
        editor.HandlerChanged += (_, _) => {
            if (native != null) { native.KeyPress -= Key; native.EditorAction -= Action; }
            native = editor.Handler?.PlatformView as Android.Widget.EditText;
            if (native != null) {
                native.ImeOptions = Android.Views.InputMethods.ImeAction.Done;
                native.KeyPress += Key; native.EditorAction += Action;
            }
        };
#endif
    }
}
