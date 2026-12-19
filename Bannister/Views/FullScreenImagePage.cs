using SkiaSharp;
using Bannister.Services;
using Microsoft.Maui.Graphics.Platform;

namespace Bannister.Views;

public class FullScreenImagePage : Bannister.Views.ModeThemedPage
{
    protected override bool PreserveCanvasBackground => true;
    private enum HandleKind { MainV, MainH, BottomV, BottomH }

    private sealed class Handle
    {
        public BoxView View = null!;
        public HandleKind Kind;
        public int Index;
        public int Row = -1;
    }

    private double _panStartImageX = -1;
    private double _panStartImageY = -1;

    // Non-interactive mode — crop preview
    public FullScreenImagePage(ImageSource source)
    {
        Title = "";

        NavigationPage.SetHasNavigationBar(this, false);

        var image = new Image
        {
            Source = source,
            Aspect = Aspect.AspectFit,
            HorizontalOptions = LayoutOptions.Fill,
            VerticalOptions = LayoutOptions.Fill,
            InputTransparent = true
        };

        var hint = new Label
        {
            Text = "Tap anywhere to close",
            FontSize = 13,
            TextColor = AppColors.Get(ThemeKey.ButtonPrimaryText).WithAlpha(0.6f),
            HorizontalOptions = LayoutOptions.Center,
            VerticalOptions = LayoutOptions.End,
            Margin = new Thickness(0, 0, 0, 24)
        };

        var rootGrid = (new Grid
        {
            Children = { image, hint }
        }).ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.MediaBackground);

        var tap = new TapGestureRecognizer();
        tap.Tapped += async (_, _) => await Navigation.PopAsync();
        rootGrid.GestureRecognizers.Add(tap);

        Content = rootGrid;
    }

    public FullScreenImagePage(
        byte[] sourceImageBytes,
        bool[,] selected,
        int imagePixelW,
        int imagePixelH,
        GridGeometry geometry,
        Action<bool[,]>? onSelectionChanged,
        Action<GridGeometry>? onGeometryChanged)
    {
        Title = "";

        NavigationPage.SetHasNavigationBar(this, false);

        var g = geometry.Clone();
        g.EnsureEdges(imagePixelW, imagePixelH);
        int selectionRows = selected.GetLength(0);
        int selectionCols = selected.GetLength(1);
        var localSelected = new bool[selectionRows, selectionCols];
        for (int r = 0; r < selectionRows; r++)
            for (int c = 0; c < selectionCols; c++)
                localSelected[r, c] = selected[r, c];

        using var sourceStream = new MemoryStream(sourceImageBytes);
        var gridDrawing = new GridCutPreviewDrawable
        {
            Image = PlatformImage.FromStream(sourceStream),
            Geometry = g, Selection = localSelected, ShowSelection = true
        };
        var displayOverlay = new GraphicsView
        {
            Drawable = gridDrawing,
            HorizontalOptions = LayoutOptions.Fill,
            VerticalOptions = LayoutOptions.Fill
        };

        var overlay = new AbsoluteLayout
        {
            HorizontalOptions = LayoutOptions.Fill,
            VerticalOptions = LayoutOptions.Fill,
            InputTransparent = true
        };

        var handles = new List<Handle>();
        var dragLabel = (new Label
        {
            BackgroundColor = AppColors.Get(ThemeKey.Overlay).WithAlpha(0.7f),
            FontSize = 12,
            Padding = new Thickness(8, 4),
            IsVisible = false
        }).ThemeColor(Label.TextColorProperty, ThemeKey.ButtonPrimaryText, ThemeKey.PageText3, classifyPageText: true);

        void BuildHandles()
        {
            overlay.Children.Clear();
            handles.Clear();

            void AddHandle(HandleKind kind, int index, ThemeKey color, int row = -1)
            {
                var view = (new BoxView
                {
                    CornerRadius = 2,
                    Opacity = 0.9
                }).ThemeColor(BoxView.ColorProperty, color);
                handles.Add(new Handle { View = view, Kind = kind, Index = index, Row = row });
                overlay.Children.Add(view);
            }

            if (g.RowColEdges.Length == g.MainRows)
            {
                for (int row = 0; row < g.MainRows; row++)
                    for (int k = 1; k < g.RowColEdges[row].Length; k++)
                        AddHandle(HandleKind.MainV, k, ThemeKey.InfoText, row);
            }
            else
                for (int k = 1; k <= g.Cols; k++)
                    AddHandle(HandleKind.MainV, k, ThemeKey.InfoText);
            for (int k = 1; k <= g.MainRows; k++)
                AddHandle(HandleKind.MainH, k, ThemeKey.InfoText);
            if (g.SeparateBottom)
            {
                AddHandle(HandleKind.BottomH, 1, ThemeKey.WarningButtonBackground);
                for (int k = 1; k <= g.BottomCols; k++)
                    AddHandle(HandleKind.BottomV, k, ThemeKey.WarningButtonBackground);
            }

            overlay.Children.Add(dragLabel);
        }

        BuildHandles();

#if WINDOWS
        const string geometryHint = "Tap panels to toggle · drag any line to move just that line";
#else
        const string geometryHint = "Tap a grid line to select it, then use ◀▶▲▼ to nudge · tap panel to toggle";
#endif
        var hint = new Label
        {
            Text = geometryHint,
            FontSize = 13,
            TextColor = AppColors.Get(ThemeKey.ButtonPrimaryText).WithAlpha(0.8f),
            InputTransparent = true,
            HorizontalOptions = LayoutOptions.Center,
            VerticalOptions = LayoutOptions.End,
            Margin = new Thickness(0, 0, 0, 70)
        };

        var closeBtn = (new Button
        {
            Text = "✓ Done",
            CornerRadius = 8,
            FontSize = 14,
            HeightRequest = 44,
            WidthRequest = 140,
            HorizontalOptions = LayoutOptions.Center,
            VerticalOptions = LayoutOptions.End,
            Margin = new Thickness(0, 0, 0, 16)
        }).ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.ButtonPrimaryBackground).ThemeColor(Button.TextColorProperty, ThemeKey.ButtonPrimaryText);

        var rootGrid = (new Grid
        {
            Children = { displayOverlay, overlay, hint, closeBtn }
        }).ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.MediaBackground);

        (double renderedW, double renderedH, double offsetX, double offsetY) GetFit(
            double viewW, double viewH)
        {
            // Use the measured drawing surface, not the page or a partial paint rect.
            viewW = displayOverlay.Width;
            viewH = displayOverlay.Height;
            if (viewW <= 0 || viewH <= 0 || imagePixelW <= 0 || imagePixelH <= 0)
                return (0, 0, 0, 0);
            double imageAspect = (double)imagePixelW / imagePixelH;
            double viewAspect = viewW / viewH;
            if (imageAspect > viewAspect)
            {
                double renderedW = viewW;
                double renderedH = viewW / imageAspect;
                return (renderedW, renderedH, displayOverlay.X,
                    displayOverlay.Y + (viewH - renderedH) / 2.0);
            }
            else
            {
                double renderedH = viewH;
                double renderedW = viewH * imageAspect;
                return (renderedW, renderedH,
                    displayOverlay.X + (viewW - renderedW) / 2.0, displayOverlay.Y);
            }
        }

        bool InImage(double x, double y)
        {
            var fit = GetFit(displayOverlay.Width, displayOverlay.Height);
            return fit.renderedW > 0 && fit.renderedH > 0 &&
                x >= fit.offsetX && x <= fit.offsetX + fit.renderedW &&
                y >= fit.offsetY && y <= fit.offsetY + fit.renderedH;
        }

        (double x, double y) ImageToView(double x, double y)
        {
            var fit = GetFit(rootGrid.Width, rootGrid.Height);
            return (
                fit.offsetX + x / imagePixelW * fit.renderedW,
                fit.offsetY + y / imagePixelH * fit.renderedH);
        }

        (double x, double y) ViewToImage(double x, double y)
        {
            var fit = GetFit(rootGrid.Width, rootGrid.Height);
            if (fit.renderedW <= 0 || fit.renderedH <= 0) return (0, 0);
            return (
                (x - fit.offsetX) / fit.renderedW * imagePixelW,
                (y - fit.offsetY) / fit.renderedH * imagePixelH);
        }

        void PositionHandle(Handle handle)
        {
            var fit = GetFit(rootGrid.Width, rootGrid.Height);
            if (fit.renderedW <= 0 || fit.renderedH <= 0) return;

            double x1, y1, x2, y2;
            switch (handle.Kind)
            {
                case HandleKind.MainV:
                    x1 = x2 = (handle.Row >= 0 ? g.RowColEdges[handle.Row] : g.ColEdges)[handle.Index];
                    y1 = handle.Row >= 0 ? g.RowEdges[handle.Row] : 0;
                    y2 = handle.Row >= 0 ? g.RowEdges[handle.Row + 1] : g.RowEdges[g.MainRows];
                    handle.View.IsVisible = x1 >= 0 && x1 <= imagePixelW;
                    break;
                case HandleKind.MainH:
                    x1 = 0;
                    x2 = g.ColEdges[g.Cols];
                    y1 = y2 = g.RowEdges[handle.Index];
                    handle.View.IsVisible = y1 >= 0 && y1 <= imagePixelH;
                    break;
                case HandleKind.BottomH:
                    x1 = 0;
                    x2 = imagePixelW;
                    y1 = y2 = g.BottomTop;
                    handle.View.IsVisible = y1 >= 0 && y1 <= imagePixelH;
                    break;
                default:
                    x1 = x2 = g.BottomColEdges[handle.Index];
                    y1 = g.BottomTop;
                    y2 = imagePixelH;
                    handle.View.IsVisible = x1 >= 0 && x1 <= imagePixelW;
                    break;
            }

            if (!handle.View.IsVisible) return;
            var start = ImageToView(x1, y1);
            var end = ImageToView(x2, y2);
            if (handle.Kind is HandleKind.MainV or HandleKind.BottomV)
                AbsoluteLayout.SetLayoutBounds(handle.View,
                    new Rect(start.x - 2, Math.Min(start.y, end.y), 4,
                        Math.Max(4, Math.Abs(end.y - start.y))));
            else
                AbsoluteLayout.SetLayoutBounds(handle.View,
                    new Rect(Math.Min(start.x, end.x), start.y - 2,
                        Math.Max(4, Math.Abs(end.x - start.x)), 4));
        }

        void PositionHandles()
        {
            foreach (var handle in handles)
                PositionHandle(handle);
        }

        int redrawVersion = 0;
        bool viewerClosed = false;
        void Redraw()
        {
            if (viewerClosed) return;
            ++redrawVersion;
            gridDrawing.Geometry = g.Clone();
            displayOverlay.Invalidate();
        }
        closeBtn.Clicked += async (_, _) =>
        {
            if (viewerClosed) return;
            viewerClosed = true;
            await Navigation.PopAsync();
            onSelectionChanged?.Invoke(localSelected);
            onGeometryChanged?.Invoke(g.Clone());
        };
        displayOverlay.SizeChanged += (_, _) =>
        {
            if (displayOverlay.Width <= 0 || displayOverlay.Height <= 0) return;
            gridDrawing.Viewport = new Microsoft.Maui.Graphics.RectF(0, 0,
                (float)displayOverlay.Width, (float)displayOverlay.Height);
            displayOverlay.Invalidate();
            PositionHandles();
        };

#if WINDOWS
        Handle? activeHandle = null;
        var pointer = new PointerGestureRecognizer();
        pointer.PointerPressed += (_, e) =>
        {
            var pos = e.GetPosition(rootGrid);
            if (pos == null || !InImage(pos.Value.X, pos.Value.Y)) return;
            var fit = GetFit(rootGrid.Width, rootGrid.Height);

            double bestDistance = double.MaxValue;
            Handle? bestHandle = null;
            foreach (var handle in handles.Where(h => h.View.IsVisible))
            {
                var bounds = AbsoluteLayout.GetLayoutBounds(handle.View);
                bool vertical = handle.Kind is HandleKind.MainV or HandleKind.BottomV;
                double distance = vertical
                    ? Math.Abs(pos.Value.X - (bounds.X + bounds.Width / 2.0))
                    : Math.Abs(pos.Value.Y - (bounds.Y + bounds.Height / 2.0));
                bool withinSpan = vertical
                    ? pos.Value.Y >= bounds.Y - 14 && pos.Value.Y <= bounds.Bottom + 14
                    : pos.Value.X >= bounds.X - 14 && pos.Value.X <= bounds.Right + 14;
                if (withinSpan && distance <= 14 && distance < bestDistance)
                {
                    bestDistance = distance;
                    bestHandle = handle;
                }
            }

            if (bestHandle != null)
            {
                activeHandle = bestHandle;
            }
            else
            {
                HandleGridTap(pos.Value.X, pos.Value.Y, fit.renderedW, fit.renderedH,
                    fit.offsetX, fit.offsetY, imagePixelW, imagePixelH, g, localSelected);
                Redraw();
            }
        };
        pointer.PointerMoved += (_, e) =>
        {
            if (activeHandle == null) return;
            var pos = e.GetPosition(rootGrid);
            if (pos == null || !InImage(pos.Value.X, pos.Value.Y)) return;
            var imagePos = ViewToImage(pos.Value.X, pos.Value.Y);
            int x = Math.Clamp((int)Math.Round(imagePos.x), 0, imagePixelW);
            int y = Math.Clamp((int)Math.Round(imagePos.y), 0, imagePixelH);
            dragLabel.IsVisible = true;
            switch (activeHandle.Kind)
            {
                case HandleKind.MainV:
                {
                    int[] edges = activeHandle.Row >= 0 ? g.RowColEdges[activeHandle.Row] : g.ColEdges;
                    int min = edges[activeHandle.Index - 1] + 2;
                    int max = activeHandle.Index < edges.Length - 1
                        ? edges[activeHandle.Index + 1] - 2
                        : imagePixelW;
                    int value = Math.Clamp(x, min, Math.Max(min, max));
                    edges[activeHandle.Index] = value;
                    dragLabel.Text = $"x = {value} px (col {activeHandle.Index} width {value - edges[activeHandle.Index - 1]})";
                    break;
                }
                case HandleKind.MainH:
                {
                    int min = g.RowEdges[activeHandle.Index - 1] + 2;
                    int max = activeHandle.Index < g.MainRows
                        ? g.RowEdges[activeHandle.Index + 1] - 2
                        : imagePixelH;
                    int value = Math.Clamp(y, min, Math.Max(min, max));
                    g.RowEdges[activeHandle.Index] = value;
                    dragLabel.Text = $"y = {value} px (row {activeHandle.Index} height {value - g.RowEdges[activeHandle.Index - 1]})";
                    break;
                }
                case HandleKind.BottomH:
                {
                    int value = Math.Clamp(y, 1, Math.Max(1, imagePixelH - 2));
                    g.BottomTop = value;
                    dragLabel.Text = $"strip top = {value} px (height {imagePixelH - value})";
                    break;
                }
                case HandleKind.BottomV:
                {
                    int min = g.BottomColEdges[activeHandle.Index - 1] + 2;
                    int max = activeHandle.Index < g.BottomCols
                        ? g.BottomColEdges[activeHandle.Index + 1] - 2
                        : imagePixelW;
                    int value = Math.Clamp(x, min, Math.Max(min, max));
                    g.BottomColEdges[activeHandle.Index] = value;
                    dragLabel.Text = $"x = {value} px (col {activeHandle.Index} width {value - g.BottomColEdges[activeHandle.Index - 1]})";
                    break;
                }
            }
            PositionHandle(activeHandle);
            AbsoluteLayout.SetLayoutBounds(dragLabel,
                new Rect(Math.Clamp(pos.Value.X + 12, 0, Math.Max(0, rootGrid.Width - 160)),
                    Math.Clamp(pos.Value.Y + 12, 0, Math.Max(0, rootGrid.Height - 40)),
                    150, 34));
        };
        pointer.PointerReleased += (_, _) =>
        {
            if (activeHandle == null) return;
            activeHandle = null;
            dragLabel.IsVisible = false;
            Redraw();
            PositionHandles();
        };
        displayOverlay.GestureRecognizers.Add(pointer);
#else
        // Android / other platforms: tap to toggle, pan to drag handles
        Handle? activeHandle = null;

        var tap = new TapGestureRecognizer();
        tap.Tapped += (_, e) =>
        {
            // Only toggle if no drag is in progress
            if (activeHandle != null) return;
            var pos = e.GetPosition(rootGrid);
            if (pos == null || !InImage(pos.Value.X, pos.Value.Y)) return;
            var fit = GetFit(rootGrid.Width, rootGrid.Height);
            HandleGridTap(pos.Value.X, pos.Value.Y, fit.renderedW, fit.renderedH,
                fit.offsetX, fit.offsetY, imagePixelW, imagePixelH, g, localSelected);
            Redraw();
        };
        displayOverlay.GestureRecognizers.Add(tap);

        var pan = new PanGestureRecognizer();
        pan.PanUpdated += (_, e) =>
        {
            switch (e.StatusType)
            {
                case GestureStatus.Started:
                {
                    _panStartImageX = -1;
                    _panStartImageY = -1;
                    activeHandle = null;
                    break;
                }
                case GestureStatus.Running:
                {
                    break;
                }
                case GestureStatus.Completed:
                case GestureStatus.Canceled:
                    activeHandle = null;
                    break;
            }
        };

        Handle? selectedHandle = null;
        Button? nudgeA = null, nudgeB = null;

        var nudgeLeft = (new Button
        {
            Text = "◀", FontSize = 20, CornerRadius = 8, WidthRequest = 52, HeightRequest = 52,
            HorizontalOptions = LayoutOptions.Start, VerticalOptions = LayoutOptions.End,
            Margin = new Thickness(16, 0, 0, 80), IsVisible = false
        }).ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.ButtonPrimaryBackground).ThemeColor(Button.TextColorProperty, ThemeKey.ButtonPrimaryText);
        var nudgeRight = (new Button
        {
            Text = "▶", FontSize = 20, CornerRadius = 8, WidthRequest = 52, HeightRequest = 52,
            HorizontalOptions = LayoutOptions.Start, VerticalOptions = LayoutOptions.End,
            Margin = new Thickness(76, 0, 0, 80), IsVisible = false
        }).ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.ButtonPrimaryBackground).ThemeColor(Button.TextColorProperty, ThemeKey.ButtonPrimaryText);
        var nudgeUp = (new Button
        {
            Text = "▲", FontSize = 20, CornerRadius = 8, WidthRequest = 52, HeightRequest = 52,
            HorizontalOptions = LayoutOptions.Start, VerticalOptions = LayoutOptions.End,
            Margin = new Thickness(136, 0, 0, 80), IsVisible = false
        }).ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.WarningButtonBackground).ThemeColor(Button.TextColorProperty, ThemeKey.ButtonPrimaryText);
        var nudgeDown = (new Button
        {
            Text = "▼", FontSize = 20, CornerRadius = 8, WidthRequest = 52, HeightRequest = 52,
            HorizontalOptions = LayoutOptions.Start, VerticalOptions = LayoutOptions.End,
            Margin = new Thickness(196, 0, 0, 80), IsVisible = false
        }).ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.WarningButtonBackground).ThemeColor(Button.TextColorProperty, ThemeKey.ButtonPrimaryText);
        var nudgeLabel = (new Label
        {
            Text = "", FontSize = 12,             HorizontalOptions = LayoutOptions.Start, VerticalOptions = LayoutOptions.End,
            Margin = new Thickness(16, 0, 0, 140), IsVisible = false
        }).ThemeColor(Label.TextColorProperty, ThemeKey.ButtonPrimaryText, ThemeKey.PageText3, classifyPageText: true).ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.Overlay);
        var cancelBtn = (new Button
        {
            Text = "✕", FontSize = 16, CornerRadius = 8, WidthRequest = 52, HeightRequest = 52,
            HorizontalOptions = LayoutOptions.Start, VerticalOptions = LayoutOptions.End,
            Margin = new Thickness(256, 0, 0, 80), IsVisible = false
        }).ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.NeutralDarkButton).ThemeColor(Button.TextColorProperty, ThemeKey.ButtonPrimaryText);
        rootGrid.Children.Add(nudgeLeft);
        rootGrid.Children.Add(nudgeRight);
        rootGrid.Children.Add(nudgeUp);
        rootGrid.Children.Add(nudgeDown);
        rootGrid.Children.Add(nudgeLabel);
        rootGrid.Children.Add(cancelBtn);

        void ShowNudge(Handle h)
        {
            selectedHandle = h;
            bool isV = h.Kind is HandleKind.MainV or HandleKind.BottomV;
            nudgeLeft.IsVisible = isV;
            nudgeRight.IsVisible = isV;
            nudgeUp.IsVisible = !isV;
            nudgeDown.IsVisible = !isV;
            nudgeLabel.IsVisible = true;
            cancelBtn.IsVisible = true;
            nudgeLabel.Text = isV
                ? $"Col line {h.Index}: x = {(h.Kind == HandleKind.MainV ?
                    (h.Row >= 0 ? g.RowColEdges[h.Row] : g.ColEdges)[h.Index] :
                    g.BottomColEdges[h.Index])} px"
                : $"Row line {h.Index}: y = {(h.Kind == HandleKind.MainH ? g.RowEdges[h.Index] : g.BottomTop)} px";
        }

        void HideNudge()
        {
            selectedHandle = null;
            nudgeLeft.IsVisible = nudgeRight.IsVisible = nudgeUp.IsVisible =
                nudgeDown.IsVisible = nudgeLabel.IsVisible = cancelBtn.IsVisible = false;
        }

        void ApplyNudge(int dx, int dy)
        {
            if (selectedHandle == null) return;
            var h = selectedHandle;
            switch (h.Kind)
            {
                case HandleKind.MainV:
                {
                    int[] edges = h.Row >= 0 ? g.RowColEdges[h.Row] : g.ColEdges;
                    int min = edges[h.Index - 1] + 2;
                    int max = h.Index < edges.Length - 1 ? edges[h.Index + 1] - 2 : imagePixelW;
                    edges[h.Index] = Math.Clamp(edges[h.Index] + dx, min, Math.Max(min, max));
                    break;
                }
                case HandleKind.MainH:
                {
                    int min = g.RowEdges[h.Index - 1] + 2;
                    int max = h.Index < g.MainRows ? g.RowEdges[h.Index + 1] - 2 : imagePixelH;
                    g.RowEdges[h.Index] = Math.Clamp(g.RowEdges[h.Index] + dy, min, Math.Max(min, max));
                    break;
                }
                case HandleKind.BottomH:
                    g.BottomTop = Math.Clamp(g.BottomTop + dy, 1, imagePixelH - 2);
                    break;
                case HandleKind.BottomV:
                {
                    int min = g.BottomColEdges[h.Index - 1] + 2;
                    int max = h.Index < g.BottomCols ? g.BottomColEdges[h.Index + 1] - 2 : imagePixelW;
                    g.BottomColEdges[h.Index] = Math.Clamp(g.BottomColEdges[h.Index] + dx, min, Math.Max(min, max));
                    break;
                }
            }
            PositionHandle(h);
            Redraw();
            ShowNudge(h);
        }

        const int Step = 10;
        nudgeLeft.Clicked += (_, _) => ApplyNudge(-Step, 0);
        nudgeRight.Clicked += (_, _) => ApplyNudge(+Step, 0);
        nudgeUp.Clicked += (_, _) => ApplyNudge(0, -Step);
        nudgeDown.Clicked += (_, _) => ApplyNudge(0, +Step);
        cancelBtn.Clicked += (_, _) => HideNudge();

        displayOverlay.GestureRecognizers.Remove(tap);
        var tap2 = new TapGestureRecognizer();
        tap2.Tapped += (_, e) =>
        {
            var pos = e.GetPosition(rootGrid);
            if (pos == null || !InImage(pos.Value.X, pos.Value.Y)) return;

            double bestDist = double.MaxValue;
            Handle? bestH = null;
            foreach (var h in handles.Where(h => h.View.IsVisible))
            {
                var bounds = AbsoluteLayout.GetLayoutBounds(h.View);
                bool isV = h.Kind is HandleKind.MainV or HandleKind.BottomV;
                double dist = isV
                    ? Math.Abs(pos.Value.X - (bounds.X + bounds.Width / 2.0))
                    : Math.Abs(pos.Value.Y - (bounds.Y + bounds.Height / 2.0));
                bool inSpan = isV
                    ? pos.Value.Y >= bounds.Y - 20 && pos.Value.Y <= bounds.Bottom + 20
                    : pos.Value.X >= bounds.X - 20 && pos.Value.X <= bounds.Right + 20;
                if (inSpan && dist <= 22 && dist < bestDist)
                {
                    bestDist = dist;
                    bestH = h;
                }
            }

            if (bestH != null)
            {
                ShowNudge(bestH);
                return;
            }

            HideNudge();
            var fit = GetFit(rootGrid.Width, rootGrid.Height);
            HandleGridTap(pos.Value.X, pos.Value.Y, fit.renderedW, fit.renderedH,
                fit.offsetX, fit.offsetY, imagePixelW, imagePixelH, g, localSelected);
            Redraw();
        };
        displayOverlay.GestureRecognizers.Add(tap2);
#endif

        Content = rootGrid;
        Redraw();
    }

    private static void HandleGridTap(
        double tapX, double tapY,
        double renderedW, double renderedH,
        double offsetX, double offsetY,
        int imagePixelW, int imagePixelH,
        GridGeometry geometry,
        bool[,] selected)
    {
        if (renderedW <= 0 || renderedH <= 0) return;
        double relX = tapX - offsetX;
        double relY = tapY - offsetY;
        if (relX < 0 || relY < 0 || relX > renderedW || relY > renderedH) return;

        int ix = Math.Clamp((int)(relX / renderedW * imagePixelW), 0, imagePixelW - 1);
        int iy = Math.Clamp((int)(relY / renderedH * imagePixelH), 0, imagePixelH - 1);

        if (geometry.SeparateBottom && iy >= geometry.BottomTop)
        {
            for (int c = 0; c < geometry.BottomCols; c++)
            {
                if (geometry.BottomColEdges[c] <= ix && ix < geometry.BottomColEdges[c + 1])
                {
                    if (geometry.MainRows < selected.GetLength(0) && c < selected.GetLength(1))
                        selected[geometry.MainRows, c] = !selected[geometry.MainRows, c];
                    break;
                }
            }
            return;
        }

        int mainCol = -1;
        int mainRow = -1;
        for (int r = 0; r < geometry.MainRows; r++)
            if (geometry.RowEdges[r] <= iy && iy < geometry.RowEdges[r + 1])
            {
                mainRow = r;
                break;
            }
        if (mainRow >= 0)
        {
            int[] edges = geometry.RowColEdges.Length > mainRow
                ? geometry.RowColEdges[mainRow] : geometry.ColEdges;
            for (int c = 0; c + 1 < edges.Length; c++)
                if (edges[c] <= ix && ix < edges[c + 1])
                {
                    mainCol = c;
                    break;
                }
        }
        if (mainRow >= 0 && mainCol >= 0 && mainRow < selected.GetLength(0) &&
            mainCol < selected.GetLength(1))
            selected[mainRow, mainCol] = !selected[mainRow, mainCol];
    }

    private static void HandleGridTap(
        double tapX, double tapY,
        double viewW, double viewH,
        int imagePixelW, int imagePixelH,
        int rows, int cols,
        bool[,] selected)
    {
        if (viewW <= 0 || viewH <= 0) return;

        double imageAspect = (double)imagePixelW / imagePixelH;
        double viewAspect = viewW / viewH;

        double renderedW, renderedH, offsetX, offsetY;
        if (imageAspect > viewAspect)
        {
            renderedW = viewW;
            renderedH = viewW / imageAspect;
            offsetX = 0;
            offsetY = (viewH - renderedH) / 2.0;
        }
        else
        {
            renderedH = viewH;
            renderedW = viewH * imageAspect;
            offsetX = (viewW - renderedW) / 2.0;
            offsetY = 0;
        }

        double relX = tapX - offsetX;
        double relY = tapY - offsetY;

        if (relX < 0 || relY < 0 || relX > renderedW || relY > renderedH)
            return;

        int col = Math.Clamp((int)(relX / renderedW * cols), 0, cols - 1);
        int row = Math.Clamp((int)(relY / renderedH * rows), 0, rows - 1);

        selected[row, col] = !selected[row, col];
    }

    protected override bool OnBackButtonPressed()
    {
        Navigation.PopAsync();
        return true;
    }
}
