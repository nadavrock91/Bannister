using System.Diagnostics;
using Bannister.Services;

namespace Bannister.Views;

public sealed record StreamingCommandResult(
    bool Started,
    int ExitCode,
    bool Cancelled,
    string Error,
    IReadOnlyList<string> OutputLines)
{
    public bool Succeeded => Started && !Cancelled && ExitCode == 0;
}

public sealed class StreamingCommandView : ContentView
{
    private readonly Editor _output;
    private readonly Button _cancel;
    private readonly List<string> _lines = new();
    private readonly object _linesLock = new();
    private CancellationTokenSource? _activeRun;

    public StreamingCommandView(
        double outputHeight = 200,
        bool showHeading = true,
        bool showCancelButton = true,
        string headingText = "Command Output",
        string cancelButtonText = "Cancel")
    {
        var heading = (new Label
        {
            Text = headingText,
            FontSize = 13,
            FontAttributes = FontAttributes.Bold,
            IsVisible = showHeading
        }).ThemeColor(Label.TextColorProperty, ThemeKey.MediaText, ThemeKey.CardText1);

        _output = (new Editor
        {
            IsReadOnly = true,
            AutoSize = EditorAutoSizeOption.Disabled,
            HeightRequest = outputHeight,
            FontFamily = "Consolas",
            FontSize = 11,
            Text = ""
        }).ThemeColor(Editor.BackgroundColorProperty, ThemeKey.MediaBackground)
          .ThemeColor(Editor.TextColorProperty, ThemeKey.MediaText);

        _cancel = (new Button
        {
            Text = cancelButtonText,
            CornerRadius = 8,
            HeightRequest = 36,
            FontSize = 12,
            IsVisible = false
        }).ThemeColor(Button.BackgroundColorProperty, ThemeKey.ErrorButtonBackground)
          .ThemeColor(Button.TextColorProperty, ThemeKey.ButtonPrimaryText);
        _cancel.Clicked += (_, _) => Cancel();

        Content = (new Frame
        {
            Padding = 8,
            CornerRadius = 8,
            Content = new VerticalStackLayout
            {
                Spacing = 6,
                Children = { heading, _output, _cancel }
            }
        }).ThemeColor(Microsoft.Maui.Controls.Frame.BorderColorProperty, ThemeKey.NeutralDarkButton)
          .ThemeColor(Microsoft.Maui.Controls.Frame.BackgroundColorProperty, ThemeKey.MediaBackground);

        ShowCancelButton = showCancelButton;
    }

    public bool ShowCancelButton { get; }

    public IReadOnlyList<string> Lines
    {
        get
        {
            lock (_linesLock) return _lines.ToList();
        }
    }

    public void Reset()
    {
        lock (_linesLock) _lines.Clear();
        _output.Text = "";
    }

    public void AppendLine(string line)
    {
        string text;
        lock (_linesLock)
        {
            _lines.Add(line);
            if (_lines.Count > 200) _lines.RemoveAt(0);
            text = string.Join("\n", _lines);
        }
        MainThread.BeginInvokeOnMainThread(() => _output.Text = text);
    }

    public void SetOutputVisible(bool visible) => _output.IsVisible = visible;

    public void Cancel() => _activeRun?.Cancel();

    public async Task<StreamingCommandResult> RunShellCommandAsync(
        string workingDirectory,
        string command,
        CancellationToken cancellationToken = default)
    {
        Reset();
        AppendLine($"$ cd {workingDirectory}");
        AppendLine($"$ {command}");
        AppendLine("");

#if WINDOWS
        if (string.IsNullOrWhiteSpace(workingDirectory))
            return Failure("No working directory was provided.");
        if (!Directory.Exists(workingDirectory))
            return Failure($"Working directory does not exist: {workingDirectory}");
        if (string.IsNullOrWhiteSpace(command))
            return Failure("No command was provided.");

        var errors = new List<string>();
        object errorsLock = new();
        using var linkedCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        _activeRun = linkedCancellation;
        if (ShowCancelButton) _cancel.IsVisible = true;
        try
        {
            var startInfo = new ProcessStartInfo
            {
                FileName = "cmd.exe",
                Arguments = $"/c {command}",
                WorkingDirectory = workingDirectory,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            using var process = new Process { StartInfo = startInfo };
            var outputDone = new TaskCompletionSource<bool>(
                TaskCreationOptions.RunContinuationsAsynchronously);
            var errorDone = new TaskCompletionSource<bool>(
                TaskCreationOptions.RunContinuationsAsynchronously);
            process.OutputDataReceived += (_, args) =>
            {
                if (args.Data == null) outputDone.TrySetResult(true);
                else AppendLine(args.Data);
            };
            process.ErrorDataReceived += (_, args) =>
            {
                if (args.Data == null)
                {
                    errorDone.TrySetResult(true);
                    return;
                }
                lock (errorsLock) errors.Add(args.Data);
                AppendLine($"[stderr] {args.Data}");
            };
            if (!process.Start()) return Failure("Process.Start returned false.");
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();
            using var registration = linkedCancellation.Token.Register(() =>
            {
                try
                {
                    if (!process.HasExited) process.Kill(entireProcessTree: true);
                }
                catch { }
            });
            try
            {
                await process.WaitForExitAsync(linkedCancellation.Token);
                await Task.WhenAll(outputDone.Task, errorDone.Task);
            }
            catch (OperationCanceledException)
            {
                try
                {
                    if (!process.HasExited) process.Kill(entireProcessTree: true);
                    await process.WaitForExitAsync();
                }
                catch { }
                return new(true, -1, true, "Cancelled.", Lines);
            }

            string error;
            lock (errorsLock)
                error = process.ExitCode == 0
                    ? ""
                    : errors.LastOrDefault(line => !string.IsNullOrWhiteSpace(line)) ??
                      $"Process exited with code {process.ExitCode}.";
            return new(true, process.ExitCode, false, error, Lines);
        }
        catch (Exception ex)
        {
            return Failure(ex.Message);
        }
        finally
        {
            if (ReferenceEquals(_activeRun, linkedCancellation)) _activeRun = null;
            _cancel.IsVisible = false;
        }
#else
        await Task.CompletedTask;
        return Failure("Local processes are not available in this host.");
#endif
    }

    private StreamingCommandResult Failure(string error) =>
        new(false, -1, false, error, Lines);
}
