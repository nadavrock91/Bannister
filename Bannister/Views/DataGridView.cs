using Microsoft.Maui.Controls;
using System.Globalization;

using Bannister.Services;

namespace Bannister.Views;

public class CellTappedEventArgs : EventArgs
{
    public int RowIndex { get; set; }       // Absolute row index (across all pages)
    public int OriginalRowIndex { get; set; } // Index supplied to SetData before grid sorting
    public int ColumnIndex { get; set; }
    public string ColumnName { get; set; } = "";
    public string Value { get; set; } = "";
    public string FullValue { get; set; } = "";
}

public class HeaderTappedEventArgs : EventArgs
{
    public int ColumnIndex { get; init; }
    public string ColumnName { get; init; } = "";
}

public class CellEditRecord
{
    public string IdValue { get; set; } = "";
    public string ColumnName { get; set; } = "";
    public string OldValue { get; set; } = "";
    public string NewValue { get; set; } = "";
    public int RowIndex { get; set; }       // Absolute row index
    public int ColIndex { get; set; }
    public DateTime EditedAt { get; set; } = DateTime.Now;
}

public delegate Task<bool> CellUpdateDelegate(string idValue, string columnName, string newValue);

public enum DataGridSortType
{
    Number,
    Text,
    Date
}

/// <summary>
/// Self-contained data grid with display box, edit, undo, copy, paste, and pagination.
///
/// Exposes ToolbarView (fixed) and GridView (scrollable, includes pagination bar).
/// Set PageSize to control rows per page (default 100, 0 = show all).
/// CellTapped events report absolute row indices.
/// </summary>
public class DataGridView : ContentView
{
    public readonly record struct ViewState(int PageOffset, int SortColumn, bool SortAscending);

    public ViewState CaptureViewState() => new(_pageOffset, _sortColumnIndex, _sortAscending);

    public void RestoreViewState(ViewState state)
    {
        _pageOffset = state.PageOffset;
        _sortColumnIndex = state.SortColumn < _columnCount ? state.SortColumn : -1;
        _sortAscending = state.SortAscending;
        if (_sortColumnIndex >= 0) ApplySort();
        else { ClampPageOffset(); RebuildPage(); }
    }
    // Styling
    private readonly Dictionary<string, Color> _customColors = new();
    private readonly Dictionary<string, ThemeKey> _themeRoles = new();
    internal void SetHeaderTheme(ThemeKey background, ThemeKey text)
    {
        _themeRoles[nameof(HeaderBackgroundColor)] = background;
        _themeRoles[nameof(HeaderTextColor)] = text;
        _customColors.Remove(nameof(HeaderBackgroundColor));
        _customColors.Remove(nameof(HeaderTextColor));
    }
    public Color HeaderBackgroundColor { get => GridColor(nameof(HeaderBackgroundColor)); set { _themeRoles.Remove(nameof(HeaderBackgroundColor)); _customColors[nameof(HeaderBackgroundColor)] = value; } }
    public Color HeaderTextColor { get => GridColor(nameof(HeaderTextColor)); set { _themeRoles.Remove(nameof(HeaderTextColor)); _customColors[nameof(HeaderTextColor)] = value; } }
    public Color CellBackgroundColor { get => GridColor(nameof(CellBackgroundColor)); set => _customColors[nameof(CellBackgroundColor)] = value; }
    public Color CellTextColor { get => GridColor(nameof(CellTextColor)); set => _customColors[nameof(CellTextColor)] = value; }
    public Color AlternateRowColor { get => GridColor(nameof(AlternateRowColor)); set => _customColors[nameof(AlternateRowColor)] = value; }
    public Color SelectedCellColor { get => GridColor(nameof(SelectedCellColor)); set => _customColors[nameof(SelectedCellColor)] = value; }
    public Color EditingCellColor { get => GridColor(nameof(EditingCellColor)); set => _customColors[nameof(EditingCellColor)] = value; }
    public Color BorderColor { get => GridColor(nameof(BorderColor)); set => _customColors[nameof(BorderColor)] = value; }

    private static ThemeKey DefaultColor(string role) => role switch
    {
        nameof(HeaderBackgroundColor) => ThemeKey.ButtonPrimaryBackground,
        nameof(HeaderTextColor) => ThemeKey.ButtonPrimaryText,
        nameof(CellBackgroundColor) => ThemeKey.CardBackground,
        nameof(CellTextColor) => ThemeKey.CardText1,
        nameof(AlternateRowColor) => ThemeKey.RowAltBackground,
        nameof(SelectedCellColor) => ThemeKey.HighlightIndigo,
        nameof(EditingCellColor) => ThemeKey.HighlightYellow,
        nameof(BorderColor) => ThemeKey.Separator,
        _ => throw new ArgumentOutOfRangeException(nameof(role))
    };

    private Color GridColor(string role) => _themeRoles.TryGetValue(role, out var key) ? AppColors.Get(key) :
        _customColors.TryGetValue(role, out var color) ? color : AppColors.Get(DefaultColor(role));

    private void ApplyGridColor(Element element, BindableProperty property, string role)
    {
        if (_themeRoles.TryGetValue(role, out var key)) element.ThemeColor(property, key);
        else if (_customColors.TryGetValue(role, out var color)) element.ThemeColor(property, color);
        else element.ThemeColor(property, DefaultColor(role));
    }

    private void ApplyRowBackground(Label label, int pageRow)
    {
        int absoluteRow = PageRowToAbsolute(pageRow);
        int originalRow = absoluteRow >= 0 && absoluteRow < _allOriginalRowIndices.Count
            ? _allOriginalRowIndices[absoluteRow]
            : absoluteRow;
        Color? rowColor = RowBackgroundColorProvider?.Invoke(originalRow);
        if (rowColor != null)
        {
            label.ThemeColor(BackgroundColorProperty, rowColor);
            return;
        }

        bool isAlt = UseAlternatingRowColors && pageRow % 2 == 1;
        ApplyGridColor(label, BackgroundColorProperty,
            isAlt ? nameof(AlternateRowColor) : nameof(CellBackgroundColor));
    }
    public bool UseAlternatingRowColors { get; set; } = true;
    public bool ShowHeaders { get; set; } = true;
    public bool SortingEnabled { get; set; } = false;
    public double CellPadding { get; set; } = 10;
    public double FontSize { get; set; } = 13;
    public double HeaderFontSize { get; set; } = 14;
    public double MinColumnWidth { get; set; } = 80;
    public double MaxColumnWidth { get; set; } = 300;
    public int FillColumnIndex { get; set; } = -1;
    public string? Title { get; set; }

    /// <summary>Rows per page. 0 = no pagination (show all).</summary>
    public int PageSize { get; set; } = 15;

    public CellUpdateDelegate? OnUpdateCell { get; set; }
    public string IdColumnName { get; set; } = "Id";
    public event EventHandler<CellTappedEventArgs>? CellTapped;
    public event EventHandler<HeaderTappedEventArgs>? HeaderTapped;
    public Func<int, string>? HeaderTextProvider { get; set; }
    public Func<int, Color?>? RowBackgroundColorProvider { get; set; }
    public Func<int, int, View?>? CellViewProvider { get; set; }

    /// <summary>Display box + ⋯ menu. Place OUTSIDE scroll.</summary>
    public View ToolbarView { get; private set; }
    /// <summary>Grid + pagination bar. Place INSIDE scroll.</summary>
    public View GridView { get; private set; }

    // All data (full set)
    private List<string> _headers = new();
    private List<List<string>> _allRows = new();
    private List<List<string>> _allFullRows = new();
    private int _sortColumnIndex = -1;
    private bool _sortAscending = true;
    private List<List<string>>? _originalRows;
    private List<List<string>>? _originalFullRows;
    private List<int> _allOriginalRowIndices = new();
    private readonly Dictionary<int, DataGridSortDefinition> _sortableColumns = new();
    private readonly Dictionary<int, double> _wrappedColumns = new();

    // Current page data
    private List<List<string>> _pageRows = new();
    private List<List<string>> _pageFullRows = new();

    // Grid internals
    private Label[,]? _cellLabels;
    private int _columnCount;
    private int _pageRowCount;
    private Label? _lastSelectedLabel;

    // Toolbar
    private Editor _displayBox;
    private Label _displayHeader;
    private Entry _keyCapture;

    // Pagination
    private int _pageOffset = 0;
    private Label? _pageLabel;
    private Button? _btnPrev;
    private Button? _btnNext;
    private Grid? _paginationBar;
    private VerticalStackLayout _gridWrapper; // holds grid only

    // Selection & edit (absolute indices)
    private int _selectedRow = -1;  // absolute
    private int _selectedCol = -1;
    private string _selectedColumnName = "";
    private string _originalCellValue = "";
    private bool _isEditing = false;

    // Hover
    private int _hoveredRow = -1; // page-relative
    private int _hoveredCol = -1;

    // Undo
    private List<CellEditRecord> _undoHistory = new();
    private const int MaxUndo = 50;

    public DataGridView()
    {
        ToolbarView = new VerticalStackLayout();
        GridView = new VerticalStackLayout();
    }

    // ===================== PUBLIC API =====================

    public void SetData(List<string> headers, List<List<string>> rows, bool resetView = false)
    {
        _headers = headers ?? new(); _allRows = rows ?? new(); _allFullRows = new();
        _originalRows = _allRows.Select(r => new List<string>(r)).ToList();
        _originalFullRows = null;
        _allOriginalRowIndices = Enumerable.Range(0, _allRows.Count).ToList();
        FinishDataChange(resetView);
    }

    public void SetData(List<string> headers, List<List<string>> displayRows, List<List<string>> fullRows, bool resetView = false)
    {
        _headers = headers ?? new(); _allRows = displayRows ?? new(); _allFullRows = fullRows ?? new();
        _originalRows = _allRows.Select(r => new List<string>(r)).ToList();
        _originalFullRows = _allFullRows.Select(r => new List<string>(r)).ToList();
        _allOriginalRowIndices = Enumerable.Range(0, _allRows.Count).ToList();
        FinishDataChange(resetView);
    }

    public void SetData(List<List<string>> rows, bool resetView = false)
    {
        _allRows = rows ?? new(); _allFullRows = new();
        _originalRows = _allRows.Select(r => new List<string>(r)).ToList();
        _originalFullRows = null;
        _allOriginalRowIndices = Enumerable.Range(0, _allRows.Count).ToList();
        int c = _allRows.Count > 0 ? _allRows.Max(r => r.Count) : 0;
        _headers = Enumerable.Range(1, c).Select(i => $"Col {i}").ToList();
        FinishDataChange(resetView);
    }

    private void FinishDataChange(bool resetView)
    {
        if (resetView) _pageOffset = 0;
        if (Content == null) { FullRender(); return; }
        _columnCount = _headers.Count;
        _selectedRow = -1; _selectedCol = -1; _isEditing = false;
        if (_sortColumnIndex >= _columnCount) _sortColumnIndex = -1;
        if (_sortColumnIndex >= 0) ApplySort();
        else { ClampPageOffset(); RebuildPage(); }
    }

    private void ClampPageOffset()
    {
        if (PageSize <= 0) { _pageOffset = 0; return; }
        int lastPage = Math.Max(0, (_allRows.Count - 1) / PageSize) * PageSize;
        _pageOffset = Math.Min(_pageOffset, lastPage);
    }

    public void UpdateCellDisplay(int absRow, int col, string value)
    {
        // Update in all-data arrays
        if (absRow >= 0 && absRow < _allRows.Count && col >= 0)
        {
            string displayValue = GetDisplayValue(col, value);
            if (col < _allRows[absRow].Count) _allRows[absRow][col] = displayValue;
            if (absRow < _allFullRows.Count && col < _allFullRows[absRow].Count) _allFullRows[absRow][col] = value;
        }

        // Update in grid if visible on current page
        int pageRow = absRow - _pageOffset;
        if (_cellLabels != null && pageRow >= 0 && pageRow < _cellLabels.GetLength(0) && col >= 0 && col < _cellLabels.GetLength(1))
        {
            var label = _cellLabels[pageRow, col];
            string displayValue = GetDisplayValue(col, value);
            SetTruncationToolTipValue(label, value, !string.Equals(displayValue, value, StringComparison.Ordinal));
            label.Text = displayValue;
        }
    }

    /// <summary>Updates one source cell without sorting, rebuilding, or changing selection/page.</summary>
    public void UpdateOriginalCellDisplay(int originalRow, int column, string value)
    {
        int absolute = _allOriginalRowIndices.IndexOf(originalRow);
        if (absolute < 0 || column < 0 || column >= _columnCount) return;
        if (_originalRows != null && originalRow < _originalRows.Count && column < _originalRows[originalRow].Count)
            _originalRows[originalRow][column] = GetDisplayValue(column, value);
        if (_originalFullRows != null && originalRow < _originalFullRows.Count && column < _originalFullRows[originalRow].Count)
            _originalFullRows[originalRow][column] = value;
        UpdateCellDisplay(absolute, column, value);
    }

    private string GetDisplayValue(int columnIndex, string value) =>
        _wrappedColumns.ContainsKey(columnIndex) || value.Length <= 50
            ? value
            : value[..47] + "...";

    public void ClearUndoHistory() => _undoHistory.Clear();
    public int UndoCount => _undoHistory.Count;

    public void ResetToFirstPage()
    {
        _pageOffset = 0;
        RebuildPage();
    }

    internal void AddSortableColumn(
        int columnIndex,
        DataGridSortType type,
        Func<int, IComparable?> keyProvider)
    {
        _sortableColumns[columnIndex] = new DataGridSortDefinition(type, keyProvider);
    }

    internal void AddWrappedColumn(int columnIndex, double maximumWidth)
    {
        if (maximumWidth <= 0)
            throw new ArgumentOutOfRangeException(nameof(maximumWidth), "Maximum width must be greater than zero.");
        _wrappedColumns[columnIndex] = maximumWidth;
    }

    // ===================== RENDER =====================

    private void FullRender()
    {
        _columnCount = _headers.Count;
        if (_columnCount == 0 && _allRows.Count > 0) _columnCount = _allRows.Max(r => r.Count);
        _selectedRow = -1; _selectedCol = -1; _isEditing = false;

        BuildToolbar();
        _gridWrapper = new VerticalStackLayout { Spacing = 4 };
        RebuildPage();

        var combined = new VerticalStackLayout { Spacing = 4 };
        combined.Children.Add(ToolbarView);
        combined.Children.Add(_gridWrapper);
        GridView = _gridWrapper;
        Content = combined;
    }

    /// <summary>Rebuild just the grid for the current page without rebuilding toolbar.</summary>
    private void RebuildPage()
    {
        _gridWrapper.Children.Clear();

        // Slice current page
        bool paginated = PageSize > 0 && _allRows.Count > PageSize;
        if (paginated)
        {
            _pageRows = _allRows.Skip(_pageOffset).Take(PageSize).ToList();
            _pageFullRows = _allFullRows.Count > 0
                ? _allFullRows.Skip(_pageOffset).Take(PageSize).ToList()
                : new();
        }
        else
        {
            _pageRows = _allRows;
            _pageFullRows = _allFullRows;
        }

        _pageRowCount = _pageRows.Count;

        // Update pagination bar (lives in toolbar, outside scroll)
        if (_paginationBar != null)
        {
            _paginationBar.IsVisible = paginated;
            if (paginated)
            {
                int start = _pageOffset + 1;
                int end = _pageOffset + _pageRowCount;
                if (_pageLabel != null) _pageLabel.Text = $"{start}-{end} of {_allRows.Count}";
                if (_btnPrev != null) _btnPrev.IsEnabled = _pageOffset > 0;
                if (_btnNext != null) _btnNext.IsEnabled = _pageOffset + PageSize < _allRows.Count;
            }
        }

        // Build grid content
        BuildGridContent();
    }

    private async void SaveAndNavigate(int delta)
    {
        if (_isEditing) await AutoSaveAsync();
        _selectedRow = -1; _selectedCol = -1;
        _pageOffset += delta;
        RebuildPage();

        if (_displayHeader != null)
            _displayHeader.Text = "Left-click: select · Right-click: edit";
        if (_displayBox != null)
        {
            _displayBox.Text = "";
            _displayBox.IsVisible = false;
        }
    }

    private void BuildToolbar()
    {
        var stack = new VerticalStackLayout { Spacing = 2 };

        var headerRow = new Grid
        {
            ColumnDefinitions =
            {
                new ColumnDefinition { Width = GridLength.Star },
                new ColumnDefinition { Width = GridLength.Auto }
            },
            ColumnSpacing = 6
        };

        _displayHeader = (new Label
        {
            Text = "Left-click: select · Right-click: edit",
            FontSize = 11,             VerticalOptions = LayoutOptions.Center
        }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText3, ThemeKey.PageText3, classifyPageText: true);
        headerRow.Add(_displayHeader, 0, 0);

        var menuBtn = (new Button
        {
            Text = "⋯", FontSize = 16, FontAttributes = FontAttributes.Bold,
            HeightRequest = 28, WidthRequest = 36, Padding = 0,
            CornerRadius = 4, VerticalOptions = LayoutOptions.Center
        }).ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.Separator).ThemeColor(Button.TextColorProperty, ThemeKey.CardText2);
        menuBtn.Clicked += OnMenuClicked;
        headerRow.Add(menuBtn, 1, 0);
        stack.Children.Add(headerRow);

        _displayBox = (new Editor
        {
            Text = "", FontSize = 13, FontFamily = "Consolas",
            IsReadOnly = true, HeightRequest = 85, IsVisible = false,
            AutoSize = EditorAutoSizeOption.Disabled
        }).ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.InputBackground).ThemeColor(InputView.TextColorProperty, ThemeKey.InputText);

        _displayBox.Focused += (s, e) =>
        {
            if (_isEditing && _displayBox.Text?.Length > 0)
            {
#if WINDOWS
                var pv = _displayBox.Handler?.PlatformView as Microsoft.UI.Xaml.Controls.TextBox;
                pv?.SelectAll();
#elif ANDROID
                var pv = _displayBox.Handler?.PlatformView as AndroidX.AppCompat.Widget.AppCompatEditText;
                pv?.SelectAll();
#endif
            }
        };
        stack.Children.Add(_displayBox);

        _keyCapture = new Entry { WidthRequest = 0, HeightRequest = 0, Opacity = 0, InputTransparent = false, IsReadOnly = true };
#if WINDOWS
        _keyCapture.HandlerChanged += (s, e) =>
        {
            if (_keyCapture.Handler?.PlatformView is Microsoft.UI.Xaml.Controls.TextBox tb)
                tb.PreviewKeyDown += OnWindowsKeyDown;
        };
#endif
        stack.Children.Add(_keyCapture);

        // Pagination bar (part of toolbar so it stays fixed outside scroll)
        _paginationBar = new Grid
        {
            Padding = new Thickness(0, 4),
            ColumnDefinitions =
            {
                new ColumnDefinition(GridLength.Auto),
                new ColumnDefinition(GridLength.Star),
                new ColumnDefinition(GridLength.Auto)
            },
            ColumnSpacing = 8,
            IsVisible = false
        };

        _btnPrev = (new Button
        {
            Text = "← Prev", FontSize = 12, HeightRequest = 30,
            CornerRadius = 6, Padding = new Thickness(10, 0)
        }).ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.SecondaryButtonBackground).ThemeColor(Button.TextColorProperty, ThemeKey.ButtonPrimaryText);
        _btnPrev.Clicked += (s, e) => { if (_pageOffset >= PageSize) SaveAndNavigate(-PageSize); };
        _paginationBar.Add(_btnPrev, 0, 0);

        _pageLabel = (new Label
        {
            Text = "", FontSize = 12,             HorizontalTextAlignment = TextAlignment.Center, VerticalOptions = LayoutOptions.Center
        }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText2, ThemeKey.PageText3, classifyPageText: true);
        _paginationBar.Add(_pageLabel, 1, 0);

        _btnNext = (new Button
        {
            Text = "Next →", FontSize = 12, HeightRequest = 30,
            CornerRadius = 6, Padding = new Thickness(10, 0)
        }).ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.SecondaryButtonBackground).ThemeColor(Button.TextColorProperty, ThemeKey.ButtonPrimaryText);
        _btnNext.Clicked += (s, e) => { if (_pageOffset + PageSize < _allRows.Count) SaveAndNavigate(PageSize); };
        _paginationBar.Add(_btnNext, 2, 0);

        stack.Children.Add(_paginationBar);

        ToolbarView = stack;
    }

#if WINDOWS
    private async void OnWindowsKeyDown(object sender, Microsoft.UI.Xaml.Input.KeyRoutedEventArgs e)
    {
        if (_isEditing) return;
        if (_selectedRow < 0 || _selectedCol < 0) return;

        bool handled = false;
        int newAbsRow = _selectedRow, newCol = _selectedCol;

        switch (e.Key)
        {
            case Windows.System.VirtualKey.Up:
                if (_selectedRow > 0) { newAbsRow--; handled = true; }
                break;
            case Windows.System.VirtualKey.Down:
                if (_selectedRow < _allRows.Count - 1) { newAbsRow++; handled = true; }
                break;
            case Windows.System.VirtualKey.Left:
                if (_selectedCol > 0) { newCol--; handled = true; }
                break;
            case Windows.System.VirtualKey.Right:
                if (_selectedCol < _columnCount - 1) { newCol++; handled = true; }
                break;
            case Windows.System.VirtualKey.Delete:
            case Windows.System.VirtualKey.Back:
                await ClearSelectedCellAsync();
                handled = true;
                break;
        }

        if (handled)
        {
            e.Handled = true;
            if (newAbsRow != _selectedRow || newCol != _selectedCol)
            {
                // Check if we need to change page
                if (PageSize > 0 && (newAbsRow < _pageOffset || newAbsRow >= _pageOffset + PageSize))
                {
                    _pageOffset = (newAbsRow / PageSize) * PageSize;
                    _selectedRow = newAbsRow; _selectedCol = newCol;
                    RebuildPage();
                    // Select the cell on the new page
                    int pageRow = newAbsRow - _pageOffset;
                    SelectCellByPageRow(pageRow, newCol);
                }
                else
                {
                    SelectCellAbsolute(newAbsRow, newCol);
                }
            }
        }
    }
#endif

    private void BuildGridContent()
    {
        if (_columnCount == 0)
        {
            _gridWrapper.Children.Add((new Label { Text = "No data to display" }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText2, ThemeKey.PageText2, classifyPageText: true));
            return;
        }

        int totalGridRows = (ShowHeaders ? 1 : 0) + _pageRowCount;
        var grid = new Grid { ColumnSpacing = 0, RowSpacing = 0 };
        ApplyGridColor(grid, BackgroundColorProperty, nameof(BorderColor));

        for (int c = 0; c < _columnCount; c++)
            grid.ColumnDefinitions.Add(new ColumnDefinition
            {
                Width = c == FillColumnIndex ? GridLength.Star : GridLength.Auto
            });
        for (int r = 0; r < totalGridRows; r++)
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        int currentRow = 0;

        if (ShowHeaders && _headers.Count > 0)
        {
            for (int col = 0; col < _columnCount; col++)
            {
                double columnMaximumWidth = GetColumnMaximumWidth(col);
                var label = new Label
                {
                    Text = GetHeaderText(col),
                    FontSize = HeaderFontSize, FontAttributes = FontAttributes.Bold,
                    Padding = new Thickness(CellPadding), VerticalTextAlignment = TextAlignment.Center,
                    LineBreakMode = LineBreakMode.TailTruncation, MaxLines = 1,
                    MinimumWidthRequest = Math.Min(MinColumnWidth, columnMaximumWidth),
                    MaximumWidthRequest = col == FillColumnIndex ? double.PositiveInfinity : columnMaximumWidth,
                    Margin = new Thickness(0, 0, 1, 1)
                };
                ApplyGridColor(label, Label.TextColorProperty, nameof(HeaderTextColor));
                ApplyGridColor(label, BackgroundColorProperty, nameof(HeaderBackgroundColor));
                int capturedColumn = col;
                var headerTap = new TapGestureRecognizer();
                headerTap.Tapped += (_, _) =>
                {
                    HeaderTapped?.Invoke(this, new HeaderTappedEventArgs
                    {
                        ColumnIndex = capturedColumn,
                        ColumnName = capturedColumn < _headers.Count ? _headers[capturedColumn] : ""
                    });

                    if (_sortableColumns.ContainsKey(capturedColumn) || SortingEnabled)
                    {
                        if (_sortColumnIndex == capturedColumn)
                            _sortAscending = !_sortAscending;
                        else
                        {
                            _sortColumnIndex = capturedColumn;
                            _sortAscending = true;
                        }
                        ApplySort();
                    }
                };
                label.GestureRecognizers.Add(headerTap);
                grid.Add(label, col, currentRow);
            }
            currentRow++;
        }

        _cellLabels = new Label[_pageRowCount, _columnCount];
        for (int rowIdx = 0; rowIdx < _pageRowCount; rowIdx++)
        {
            var rowData = _pageRows[rowIdx];
            for (int col = 0; col < _columnCount; col++)
            {
                string text = col < rowData.Count ? rowData[col] : "";
                bool wraps = _wrappedColumns.ContainsKey(col);
                double columnMaximumWidth = GetColumnMaximumWidth(col);
                var label = new Label
                {
                    Text = text, FontSize = FontSize, Padding = new Thickness(CellPadding),
                    VerticalTextAlignment = TextAlignment.Center,
                    LineBreakMode = wraps ? LineBreakMode.WordWrap : LineBreakMode.TailTruncation,
                    MaxLines = wraps ? -1 : 1,
                    MinimumWidthRequest = Math.Min(MinColumnWidth, columnMaximumWidth),
                    MaximumWidthRequest = col == FillColumnIndex ? double.PositiveInfinity : columnMaximumWidth,
                    Margin = new Thickness(0, 0, 1, 1)
                };

                ApplyGridColor(label, Label.TextColorProperty, nameof(CellTextColor));
                ApplyRowBackground(label, rowIdx);
                _cellLabels[rowIdx, col] = label;
                int absoluteRow = PageRowToAbsolute(rowIdx);
                string fullText = absoluteRow < _allFullRows.Count && col < _allFullRows[absoluteRow].Count
                    ? _allFullRows[absoluteRow][col]
                    : text;
                ConfigureTruncationToolTip(label, fullText, !string.Equals(text, fullText, StringComparison.Ordinal));
                int cPageRow = rowIdx, cCol = col;

                var leftTap = new TapGestureRecognizer();
                leftTap.Tapped += (s, e) => HandleLeftClick(cPageRow, cCol);
                label.GestureRecognizers.Add(leftTap);

                var hover = new PointerGestureRecognizer();
                hover.PointerEntered += (s, e) => { _hoveredRow = cPageRow; _hoveredCol = cCol; };
                label.GestureRecognizers.Add(hover);

                grid.Add(label, col, currentRow);
                var customView = CellViewProvider?.Invoke(_allOriginalRowIndices[absoluteRow], col);
                if (customView != null)
                {
                    grid.Children.Remove(label);
                    grid.Add(customView, col, currentRow);
                }
            }
            currentRow++;
        }

        if (_pageRowCount == 0)
        {
            var emptyLabel = (new Label { Text = "No rows", HorizontalTextAlignment = TextAlignment.Center, Padding = new Thickness(20) }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText3, ThemeKey.PageText2, classifyPageText: true);
            grid.Add(emptyLabel, 0, currentRow);
            Grid.SetColumnSpan((BindableObject)emptyLabel, _columnCount);
        }

#if WINDOWS
        grid.HandlerChanged += (s, e) =>
        {
            if (grid.Handler?.PlatformView is Microsoft.UI.Xaml.FrameworkElement fe)
                fe.RightTapped += (sender, args) =>
                {
                    if (_hoveredRow >= 0 && _hoveredCol >= 0)
                    { HandleRightClick(_hoveredRow, _hoveredCol); args.Handled = true; }
                };
        };
#endif

        for (int rowIdx = 0; rowIdx < _pageRowCount && _cellLabels != null; rowIdx++)
            for (int col = 0; col < _columnCount; col++)
            {
                int cR = rowIdx, cC = col;
                var lp = new TapGestureRecognizer { NumberOfTapsRequired = 2 };
                lp.Tapped += (s, e) => HandleRightClick(cR, cC);
                _cellLabels[rowIdx, col].GestureRecognizers.Add(lp);
            }

        _gridWrapper.Children.Add(grid);
    }

    private double GetColumnMaximumWidth(int columnIndex) =>
        _wrappedColumns.TryGetValue(columnIndex, out var maximumWidth)
            ? maximumWidth
            : MaxColumnWidth;

    private static void ConfigureTruncationToolTip(Label label, string fullText, bool forceFullText)
    {
#if WINDOWS
        SetTruncationToolTipValue(label, fullText, forceFullText);
        label.HandlerChanged += (_, _) => label.Dispatcher.Dispatch(() => UpdateTruncationToolTip(label));
        label.SizeChanged += (_, _) => UpdateTruncationToolTip(label);
        label.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == Label.TextProperty.PropertyName)
                label.Dispatcher.Dispatch(() => UpdateTruncationToolTip(label));
        };
#endif
    }

    private static void SetTruncationToolTipValue(Label label, string fullText, bool forceFullText)
    {
#if WINDOWS
        label.SetValue(FullToolTipTextProperty, fullText);
        label.SetValue(ForceFullToolTipProperty, forceFullText);
        label.Dispatcher.Dispatch(() => UpdateTruncationToolTip(label));
#endif
    }

#if WINDOWS
    private static void UpdateTruncationToolTip(Label label)
    {
        if (label.Handler?.PlatformView is not Microsoft.UI.Xaml.Controls.TextBlock textBlock) return;
        string value = (string?)label.GetValue(FullToolTipTextProperty) ?? "";
        bool force = (bool)label.GetValue(ForceFullToolTipProperty);
        Microsoft.UI.Xaml.Controls.ToolTipService.SetToolTip(
            textBlock,
            !string.IsNullOrEmpty(value) && (force || textBlock.IsTextTrimmed) ? value : null);
    }
#endif

#if WINDOWS
    private static readonly BindableProperty FullToolTipTextProperty = BindableProperty.CreateAttached(
        "FullToolTipText",
        typeof(string),
        typeof(DataGridView),
        "");

    private static readonly BindableProperty ForceFullToolTipProperty = BindableProperty.CreateAttached(
        "ForceFullToolTip",
        typeof(bool),
        typeof(DataGridView),
        false);
#endif

    private string GetHeaderText(int col)
    {
        var raw = HeaderTextProvider?.Invoke(col)
            ?? (col < _headers.Count ? _headers[col] : "");
        if ((!SortingEnabled && !_sortableColumns.ContainsKey(col)) || _sortColumnIndex != col) return raw;
        return raw + (_sortAscending ? " ▲" : " ▼");
    }

    private void ApplySort()
    {
        if (_originalRows == null || _sortColumnIndex < 0) return;

        var paired = _originalRows
            .Select((row, index) => (display: row,
                full: _originalFullRows != null && index < _originalFullRows.Count
                    ? _originalFullRows[index]
                    : null,
                originalIndex: index))
            .ToList();

        IComparable? Key((List<string> display, List<string>? full, int originalIndex) pair)
        {
            if (_sortableColumns.TryGetValue(_sortColumnIndex, out var definition))
                return definition.KeyProvider(pair.originalIndex);
            return ParseSortKey(pair.display, _sortColumnIndex);
        }

        paired = paired
            .OrderBy(pair => IsBlankSortKey(Key(pair)) ? 1 : 0)
            .ThenBy(pair => Key(pair), new DataGridSortKeyComparer(_sortAscending))
            .ThenBy(pair => pair.originalIndex)
            .ToList();

        _allRows = paired.Select(pair => pair.display).ToList();
        _allFullRows = _originalFullRows != null
            ? paired.Select(pair => pair.full!).ToList()
            : new List<List<string>>();
        _allOriginalRowIndices = paired.Select(pair => pair.originalIndex).ToList();

        ClampPageOffset();
        RebuildPage();
    }

    private static IComparable? ParseSortKey(List<string> row, int col)
    {
        if (col >= row.Count) return null;
        var value = row[col] ?? "";
        if (string.IsNullOrWhiteSpace(value)) return null;
        var numericText = new string(value
            .Where(c => char.IsDigit(c) || c == '.' || c == ',' || c == '+' || c == '-')
            .ToArray())
            .Replace(",", "", StringComparison.Ordinal);
        if (decimal.TryParse(numericText, NumberStyles.Any, CultureInfo.InvariantCulture, out var number))
            return new SortKey(0, number, default, value);
        if (DateTime.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
            return new SortKey(1, 0, date, value);
        return new SortKey(2, 0, default, value);
    }

    private static bool IsBlankSortKey(IComparable? key) => key == null ||
        key is string text && string.IsNullOrWhiteSpace(text);

    private sealed record DataGridSortDefinition(
        DataGridSortType Type,
        Func<int, IComparable?> KeyProvider);

    private sealed class DataGridSortKeyComparer(bool ascending) : IComparer<IComparable?>
    {
        public int Compare(IComparable? left, IComparable? right)
        {
            if (left == null && right == null) return 0;
            if (left == null) return 1;
            if (right == null) return -1;
            int comparison = left.CompareTo(right);
            return ascending ? comparison : -comparison;
        }
    }

    private sealed record SortKey(int Kind, decimal Number, DateTime Date, string Text) : IComparable
    {
        public int CompareTo(object? obj)
        {
            if (obj is not SortKey other) return 1;
            if (Kind != other.Kind)
                return string.Compare(Text, other.Text, StringComparison.OrdinalIgnoreCase);
            return Kind switch
            {
                0 => Number.CompareTo(other.Number),
                1 => Date.CompareTo(other.Date),
                _ => string.Compare(Text, other.Text, StringComparison.OrdinalIgnoreCase)
            };
        }
    }

    // ===================== ABSOLUTE ↔ PAGE ROW HELPERS =====================

    private int PageRowToAbsolute(int pageRow) => _pageOffset + pageRow;
    private int AbsoluteToPageRow(int absRow) => absRow - _pageOffset;
    private bool IsOnCurrentPage(int absRow) => absRow >= _pageOffset && absRow < _pageOffset + _pageRowCount;

    // ===================== LEFT CLICK → SELECT =====================

    private async void HandleLeftClick(int pageRow, int col)
    {
        if (_isEditing) await AutoSaveAsync();
        SelectCellByPageRow(pageRow, col);
        await Task.Delay(30);
        _keyCapture?.Focus();
    }

    private void SelectCellByPageRow(int pageRow, int col)
    {
        SelectCellAbsolute(PageRowToAbsolute(pageRow), col);
    }

    private void SelectCellAbsolute(int absRow, int col)
    {
        if (col < 0 || col >= _columnCount) return;
        if (absRow < 0 || absRow >= _allRows.Count) return;

        // Reset previous
        if (_lastSelectedLabel != null) ResetLabelColor(_lastSelectedLabel);

        // Highlight if on current page
        int pageRow = AbsoluteToPageRow(absRow);
        if (_cellLabels != null && pageRow >= 0 && pageRow < _cellLabels.GetLength(0) && col < _cellLabels.GetLength(1))
        {
            var label = _cellLabels[pageRow, col];
            ApplyGridColor(label, BackgroundColorProperty, nameof(SelectedCellColor));
            _lastSelectedLabel = label;
        }

        _selectedRow = absRow;
        _selectedCol = col;
        _selectedColumnName = col < _headers.Count ? _headers[col] : $"Col {col + 1}";

        string fullValue = (_allFullRows.Count > absRow && _allFullRows[absRow].Count > col) ? _allFullRows[absRow][col]
            : (_allRows.Count > absRow && _allRows[absRow].Count > col) ? _allRows[absRow][col] : "";
        _originalCellValue = fullValue;

        if (_displayHeader != null) _displayHeader.Text = $"Row {absRow + 1} • {_selectedColumnName}";
        if (_displayBox != null)
        {
            _displayBox.Text = fullValue;
            _displayBox.IsVisible = true;
        }

        CellTapped?.Invoke(this, new CellTappedEventArgs
        {
            RowIndex = absRow,
            OriginalRowIndex = absRow < _allOriginalRowIndices.Count ? _allOriginalRowIndices[absRow] : absRow,
            ColumnIndex = col, ColumnName = _selectedColumnName,
            Value = _allRows[absRow].Count > col ? _allRows[absRow][col] : "", FullValue = fullValue
        });
    }

    // ===================== RIGHT CLICK → EDIT =====================

    private async void HandleRightClick(int pageRow, int col)
    {
        int absRow = PageRowToAbsolute(pageRow);
        if (_isEditing && (absRow != _selectedRow || col != _selectedCol))
            await AutoSaveAsync();

        SelectCellAbsolute(absRow, col);

        if (_selectedColumnName.Equals(IdColumnName, StringComparison.OrdinalIgnoreCase)) return;
        if (OnUpdateCell == null) return;

        EnterEditMode();
    }

    // ===================== DELETE KEY =====================

    private async Task ClearSelectedCellAsync()
    {
        if (_selectedRow < 0 || _selectedCol < 0 || OnUpdateCell == null) return;
        if (_selectedColumnName.Equals(IdColumnName, StringComparison.OrdinalIgnoreCase)) return;

        string? idValue = GetIdForRow(_selectedRow);
        if (idValue == null) return;

        string oldValue = (_allFullRows.Count > _selectedRow && _allFullRows[_selectedRow].Count > _selectedCol)
            ? _allFullRows[_selectedRow][_selectedCol] : "";
        if (string.IsNullOrEmpty(oldValue) || oldValue == "NULL") return;

        try
        {
            bool ok = await OnUpdateCell(idValue, _selectedColumnName, "");
            if (ok)
            {
                PushUndo(idValue, _selectedColumnName, oldValue, "", _selectedRow, _selectedCol);
                UpdateCellDisplay(_selectedRow, _selectedCol, "");
                if (_displayBox != null) _displayBox.Text = "";
                if (_displayHeader != null) _displayHeader.Text = $"Cleared ✓ {_selectedColumnName} in row {_selectedRow + 1}";
            }
        }
        catch (Exception ex) { if (_displayHeader != null) _displayHeader.Text = $"Clear failed: {ex.Message}"; }
    }

    // ===================== EDIT MODE =====================

    private async void EnterEditMode()
    {
        if (_selectedRow < 0 || _selectedCol < 0) return;
        _isEditing = true;
        _displayBox.IsReadOnly = false;
        _displayBox.ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.HighlightYellow);
        _displayHeader.Text = $"✏️ EDITING — Row {_selectedRow + 1} • {_selectedColumnName}";

        int pageRow = AbsoluteToPageRow(_selectedRow);
        if (_cellLabels != null && pageRow >= 0 && pageRow < _cellLabels.GetLength(0) && _selectedCol < _cellLabels.GetLength(1))
            ApplyGridColor(_cellLabels[pageRow, _selectedCol], BackgroundColorProperty, nameof(EditingCellColor));

        await Task.Delay(50);
        _displayBox.Focus();
    }

    private void ExitEditMode()
    {
        int pageRow = AbsoluteToPageRow(_selectedRow);
        if (_cellLabels != null && pageRow >= 0 && pageRow < _cellLabels.GetLength(0) &&
            _selectedCol >= 0 && _selectedCol < _cellLabels.GetLength(1))
        {
            ApplyRowBackground(_cellLabels[pageRow, _selectedCol], pageRow);
        }
        _isEditing = false;
        if (_displayBox != null) { _displayBox.IsReadOnly = true; _displayBox.ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.InputBackground); }
    }

    private async Task AutoSaveAsync()
    {
        if (!_isEditing || _selectedRow < 0 || _selectedCol < 0 || OnUpdateCell == null) return;

        string newValue = _displayBox.Text ?? "";
        if (newValue == _originalCellValue) { ExitEditMode(); return; }

        string? idValue = GetIdForRow(_selectedRow);
        if (idValue == null) { ExitEditMode(); return; }

        int sRow = _selectedRow, sCol = _selectedCol;
        string sColName = _selectedColumnName;

        try
        {
            bool ok = await OnUpdateCell(idValue, sColName, newValue);
            if (ok)
            {
                PushUndo(idValue, sColName, _originalCellValue, newValue, sRow, sCol);
                UpdateCellDisplay(sRow, sCol, newValue);
                ExitEditMode();
                if (_displayHeader != null) _displayHeader.Text = $"Saved ✓ {sColName} in row {sRow + 1}";
            }
            else { ExitEditMode(); if (_displayHeader != null) _displayHeader.Text = $"Save failed for {sColName}"; }
        }
        catch (Exception ex) { ExitEditMode(); if (_displayHeader != null) _displayHeader.Text = $"Error: {ex.Message}"; }
    }

    private void ResetLabelColor(Label label)
    {
        if (_cellLabels == null) { ApplyGridColor(label, BackgroundColorProperty, nameof(CellBackgroundColor)); return; }
        for (int r = 0; r < _cellLabels.GetLength(0); r++)
            for (int c = 0; c < _cellLabels.GetLength(1); c++)
                if (_cellLabels[r, c] == label)
                { ApplyRowBackground(label, r); return; }
        ApplyGridColor(label, BackgroundColorProperty, nameof(CellBackgroundColor));
    }

    // ===================== UNDO =====================

    private void PushUndo(string idValue, string colName, string oldVal, string newVal, int row, int col)
    {
        _undoHistory.Add(new CellEditRecord { IdValue = idValue, ColumnName = colName, OldValue = oldVal, NewValue = newVal, RowIndex = row, ColIndex = col });
        if (_undoHistory.Count > MaxUndo) _undoHistory.RemoveAt(0);
    }

    // ===================== ⋯ MENU =====================

    private async void OnMenuClicked(object? sender, EventArgs e)
    {
        if (_isEditing) await AutoSaveAsync();

        bool hasSel = _selectedRow >= 0 && _selectedCol >= 0;
        bool isId = _selectedColumnName.Equals(IdColumnName, StringComparison.OrdinalIgnoreCase);
        bool canEdit = OnUpdateCell != null;

        var actions = new List<string>();
        actions.Add("📋 Copy to Clipboard");
        if (hasSel && !isId && canEdit) actions.Add("📥 Paste from Clipboard");
        if (hasSel && !isId && canEdit) actions.Add("✏️ Edit Cell");
        if (_undoHistory.Count > 0)
        {
            var last = _undoHistory[^1];
            actions.Add($"↩ Undo ({last.ColumnName} row {last.RowIndex + 1})");
        }

        Page? page = FindParentPage();
        if (page == null) return;

        string result = await page.DisplayActionSheet("Actions", "Cancel", null, actions.ToArray());

        if (result == "📋 Copy to Clipboard")
        { await Clipboard.Default.SetTextAsync(_displayBox.Text ?? ""); if (_displayHeader != null) _displayHeader.Text += " — copied!"; }
        else if (result == "📥 Paste from Clipboard") await PasteAsync();
        else if (result == "✏️ Edit Cell") { if (hasSel && !isId) EnterEditMode(); }
        else if (result != null && result.StartsWith("↩ Undo")) await UndoAsync();
    }

    private async Task PasteAsync()
    {
        if (_selectedRow < 0 || _selectedCol < 0 || OnUpdateCell == null) return;
        string? clip = await Clipboard.Default.GetTextAsync();
        if (string.IsNullOrEmpty(clip)) return;

        string? idValue = GetIdForRow(_selectedRow);
        if (idValue == null) return;

        string oldValue = (_allFullRows.Count > _selectedRow && _allFullRows[_selectedRow].Count > _selectedCol)
            ? _allFullRows[_selectedRow][_selectedCol] : "";

        try
        {
            bool ok = await OnUpdateCell(idValue, _selectedColumnName, clip);
            if (ok)
            {
                PushUndo(idValue, _selectedColumnName, oldValue, clip, _selectedRow, _selectedCol);
                UpdateCellDisplay(_selectedRow, _selectedCol, clip);
                if (_displayBox != null) _displayBox.Text = clip;
                if (_displayHeader != null) _displayHeader.Text = $"Pasted ✓ {_selectedColumnName} in row {_selectedRow + 1}";
            }
        }
        catch (Exception ex) { if (_displayHeader != null) _displayHeader.Text = $"Paste failed: {ex.Message}"; }
    }

    private async Task UndoAsync()
    {
        if (_undoHistory.Count == 0 || OnUpdateCell == null) return;
        var last = _undoHistory[^1]; _undoHistory.RemoveAt(_undoHistory.Count - 1);

        try
        {
            bool ok = await OnUpdateCell(last.IdValue, last.ColumnName, last.OldValue);
            if (ok)
            {
                UpdateCellDisplay(last.RowIndex, last.ColIndex, last.OldValue);
                if (_selectedRow == last.RowIndex && _selectedCol == last.ColIndex && _displayBox != null)
                    _displayBox.Text = last.OldValue;
                if (_displayHeader != null) _displayHeader.Text = $"Undone ✓ {last.ColumnName} row {last.RowIndex + 1}";
            }
        }
        catch (Exception ex) { if (_displayHeader != null) _displayHeader.Text = $"Undo failed: {ex.Message}"; }
    }

    // ===================== HELPERS =====================

    private string? GetIdForRow(int absRow)
    {
        int idx = _headers.FindIndex(h => h.Equals(IdColumnName, StringComparison.OrdinalIgnoreCase));
        if (idx < 0 || _allFullRows.Count <= absRow || _allFullRows[absRow].Count <= idx) return null;
        return _allFullRows[absRow][idx];
    }

    private Page? FindParentPage()
    {
        Element? el = GridView as Element;
        while (el != null) { if (el is Page p) return p; el = el.Parent; }
        el = ToolbarView as Element;
        while (el != null) { if (el is Page p) return p; el = el.Parent; }
        if (Application.Current?.MainPage is Shell shell) return shell.CurrentPage;
        return Application.Current?.MainPage;
    }

    private void ScrollToTop()
    {
        // Walk up from GridView to find the parent ScrollView and scroll to top
        Element? el = _gridWrapper;
        while (el != null)
        {
            if (el is ScrollView sv)
            {
                sv.ScrollToAsync(0, 0, false);
                return;
            }
            el = el.Parent;
        }
    }

    // ===================== BUILDER =====================

    public static DataGridViewBuilder Create(List<string> headers, List<List<string>> rows)
        => new DataGridViewBuilder(headers, rows);

    public static DataGridViewBuilder Create(List<List<string>> rows)
    {
        int c = rows.Count > 0 ? rows.Max(r => r.Count) : 0;
        return new DataGridViewBuilder(Enumerable.Range(1, c).Select(i => $"Col {i}").ToList(), rows);
    }
}

public class DataGridViewBuilder
{
    private readonly DataGridView _grid;
    private readonly List<string> _headers;
    private readonly List<List<string>> _rows;
    private List<List<string>>? _fullRows;

    public DataGridViewBuilder(List<string> headers, List<List<string>> rows) { _grid = new DataGridView(); _headers = headers; _rows = rows; }

    public DataGridViewBuilder WithTitle(string t) { _grid.Title = t; return this; }
    public DataGridViewBuilder WithHeaderStyle(Color bg, Color tx) { _grid.HeaderBackgroundColor = bg; _grid.HeaderTextColor = tx; return this; }
    public DataGridViewBuilder WithHeaderStyle(ThemeKey bg, ThemeKey tx) { _grid.SetHeaderTheme(bg, tx); return this; }
    public DataGridViewBuilder WithCellStyle(Color bg, Color tx) { _grid.CellBackgroundColor = bg; _grid.CellTextColor = tx; return this; }
    public DataGridViewBuilder WithAlternateRowColor(Color c) { _grid.AlternateRowColor = c; _grid.UseAlternatingRowColors = true; return this; }
    public DataGridViewBuilder WithoutAlternatingRows() { _grid.UseAlternatingRowColors = false; return this; }
    public DataGridViewBuilder WithBorderColor(Color c) { _grid.BorderColor = c; return this; }
    public DataGridViewBuilder WithFontSize(double cell, double hdr) { _grid.FontSize = cell; _grid.HeaderFontSize = hdr; return this; }
    public DataGridViewBuilder WithCellPadding(double p) { _grid.CellPadding = p; return this; }
    public DataGridViewBuilder WithColumnWidths(double min, double max) { _grid.MinColumnWidth = min; _grid.MaxColumnWidth = max; return this; }
    public DataGridViewBuilder WithFillColumn(string column) { _grid.FillColumnIndex = FindColumnIndex(column); return this; }
    public DataGridViewBuilder HideHeaders() { _grid.ShowHeaders = false; return this; }
    public DataGridViewBuilder WithFullRows(List<List<string>> f) { _fullRows = f; return this; }
    public DataGridViewBuilder OnCellTapped(EventHandler<CellTappedEventArgs> h) { _grid.CellTapped += h; return this; }
    public DataGridViewBuilder OnHeaderTapped(EventHandler<HeaderTappedEventArgs> h) { _grid.HeaderTapped += h; return this; }
    public DataGridViewBuilder WithHeaderTextProvider(Func<int, string> provider) { _grid.HeaderTextProvider = provider; return this; }
    public DataGridViewBuilder WithRowBackgroundColor(Func<int, Color?> provider) { _grid.RowBackgroundColorProvider = provider; return this; }
    public DataGridViewBuilder WithCellView(Func<int, int, View?> provider) { _grid.CellViewProvider = provider; return this; }
    public DataGridViewBuilder WithUpdateCallback(CellUpdateDelegate cb) { _grid.OnUpdateCell = cb; return this; }
    public DataGridViewBuilder WithIdColumn(string id) { _grid.IdColumnName = id; return this; }
    public DataGridViewBuilder WithPageSize(int size) { _grid.PageSize = size; return this; }
    public DataGridViewBuilder WithSorting() { _grid.SortingEnabled = true; return this; }
    public DataGridViewBuilder WithWrappedColumn(string column, double maximumWidth)
    {
        int index = FindColumnIndex(column);
        _grid.AddWrappedColumn(index, maximumWidth);
        return this;
    }
    public DataGridViewBuilder WithSortableNumberColumn(string column, Func<int, double?> keyProvider)
        => WithSortableColumn(column, DataGridSortType.Number, index => keyProvider(index));
    public DataGridViewBuilder WithSortableTextColumn(string column, Func<int, string?> keyProvider)
        => WithSortableColumn(column, DataGridSortType.Text, index => keyProvider(index));
    public DataGridViewBuilder WithSortableDateColumn(string column, Func<int, DateTime?> keyProvider)
        => WithSortableColumn(column, DataGridSortType.Date, index => keyProvider(index));

    private DataGridViewBuilder WithSortableColumn(
        string column,
        DataGridSortType type,
        Func<int, IComparable?> keyProvider)
    {
        int index = FindColumnIndex(column);
        _grid.AddSortableColumn(index, type, keyProvider);
        return this;
    }

    private int FindColumnIndex(string column)
    {
        int index = _headers.FindIndex(header => string.Equals(header, column, StringComparison.OrdinalIgnoreCase));
        if (index < 0) throw new ArgumentException($"Unknown grid column '{column}'.", nameof(column));
        return index;
    }

    public DataGridView Build()
    {
        if (_fullRows != null) _grid.SetData(_headers, _rows, _fullRows);
        else _grid.SetData(_headers, _rows);
        return _grid;
    }
}

public static class DataGridHelper
{
    public static DataGridView CreateDataGrid(List<string> headers, List<List<string>> rows, string? title = null)
    { var g = new DataGridView(); if (title != null) g.Title = title; g.SetData(headers, rows); return g; }

    public static DataGridView CreateDataGrid(List<Dictionary<string, object?>> data, string? title = null)
    {
        if (data == null || data.Count == 0) { var g = new DataGridView(); g.SetData(new(), new()); return g; }
        var h = data[0].Keys.ToList();
        return CreateDataGrid(h, data.Select(d => h.Select(k => d.ContainsKey(k) ? (d[k]?.ToString() ?? "NULL") : "").ToList()).ToList(), title);
    }

    public static DataGridView CreateDataGrid<T>(List<T> items, string? title = null) where T : class
    {
        if (items == null || items.Count == 0) { var g = new DataGridView(); g.SetData(new(), new()); return g; }
        var props = typeof(T).GetProperties();
        return CreateDataGrid(props.Select(p => p.Name).ToList(),
            items.Select(i => props.Select(p => p.GetValue(i)?.ToString() ?? "NULL").ToList()).ToList(), title);
    }
}
