using Bannister.Services;
using Microsoft.Maui.Graphics;
using IGraphicsImage = Microsoft.Maui.Graphics.IImage;

namespace Bannister.Views;

// Draws a retained source image and changing cut geometry without replacing an Image.Source.
internal sealed class GridCutPreviewDrawable : IDrawable
{
    public IGraphicsImage? Image { get; set; }
    public float PixelWidth { get; set; }
    public float PixelHeight { get; set; }
    // Drawing may receive a partial dirty rect; fitting must use the view's full bounds.
    public RectF? Viewport { get; set; }
    public GridGeometry? Geometry { get; set; }
    public bool[,]? Selection { get; set; }
    public bool CellOnly { get; set; }
    public bool ShowSelection { get; set; }
    public Action? DrawCompleted { get; set; }

    public void Draw(ICanvas canvas, RectF dirtyRect)
    {
        var image = Image;
        var g = Geometry;
        float imgW = image?.Width ?? PixelWidth;
        float imgH = image?.Height ?? PixelHeight;
        var bounds = Viewport ?? dirtyRect;
        if (g == null || imgW <= 0 || imgH <= 0 ||
            bounds.Width <= 0 || bounds.Height <= 0) return;

        var cell = g.MainCellRect(0, 0, (int)imgW, (int)imgH);
        float sourceW = CellOnly ? cell.Width : imgW;
        float sourceH = CellOnly ? cell.Height : imgH;
        if (sourceW <= 0 || sourceH <= 0) return;
        float scale = Math.Min(bounds.Width / sourceW, bounds.Height / sourceH);
        if (!float.IsFinite(scale) || scale <= 0) return;
        float x = bounds.Left + (bounds.Width - sourceW * scale) / 2;
        float y = bounds.Top + (bounds.Height - sourceH * scale) / 2;
        canvas.SaveState();
        canvas.ClipRectangle(x, y, sourceW * scale, sourceH * scale);
        if (CellOnly)
        {
            // Clip the full image to the selected cell; no new native bitmap is created.
            if (image != null)
                canvas.DrawImage(image, x - cell.Left * scale, y - cell.Top * scale,
                    imgW * scale, imgH * scale);
            canvas.RestoreState();
            DrawCompleted?.Invoke();
            return;
        }

        if (image != null) canvas.DrawImage(image, x, y, imgW * scale, imgH * scale);
        canvas.Translate(x, y);
        canvas.Scale(scale, scale);
        float stroke = Math.Max(1, 2 / scale);
        canvas.StrokeSize = stroke;
        canvas.StrokeColor = AppColors.Get(ThemeKey.ButtonPrimaryText).WithAlpha(0.8f);
        int mainRows = g.MainRows;

        if (ShowSelection && Selection is { } selected)
        {
            canvas.FillColor = AppColors.Get(ThemeKey.InfoButtonBackground).WithAlpha(0.43f);
            canvas.StrokeColor = AppColors.Get(ThemeKey.InfoButtonBackground);
            canvas.StrokeSize = stroke * 2;
            for (int row = 0; row < mainRows && row < selected.GetLength(0); row++)
                for (int col = 0; col < g.Cols && col < selected.GetLength(1); col++)
                {
                    if (!selected[row, col]) continue;
                    var rect = g.MainCellRect(row, col, (int)imgW, (int)imgH);
                    if (rect.Width <= 0 || rect.Height <= 0) continue;
                    canvas.FillRectangle(rect.Left, rect.Top, rect.Width, rect.Height);
                    canvas.DrawRectangle(rect.Left, rect.Top, rect.Width, rect.Height);
                }
            if (g.SeparateBottom && mainRows < selected.GetLength(0))
                for (int col = 0; col < g.BottomCols && col < selected.GetLength(1); col++)
                {
                    if (!selected[mainRows, col]) continue;
                    float left = g.BottomColEdges[col];
                    float width = g.BottomColEdges[col + 1] - left;
                    canvas.FillRectangle(left, g.BottomTop, width, imgH - g.BottomTop);
                    canvas.DrawRectangle(left, g.BottomTop, width, imgH - g.BottomTop);
                }
        }

        canvas.StrokeColor = AppColors.Get(ThemeKey.ButtonPrimaryText).WithAlpha(0.8f);
        canvas.StrokeSize = stroke;
        for (int row = 0; row < mainRows; row++)
        {
            int[] edges = g.RowColEdges.Length > row ? g.RowColEdges[row] : g.ColEdges;
            for (int col = 1; col < edges.Length; col++)
                canvas.DrawLine(edges[col], g.RowEdges[row], edges[col], g.RowEdges[row + 1]);
        }
        for (int row = 1; row <= mainRows; row++)
            canvas.DrawLine(0, g.RowEdges[row], g.ColEdges[g.Cols], g.RowEdges[row]);
        if (g.SeparateBottom)
        {
            canvas.StrokeColor = AppColors.Get(ThemeKey.WarningButtonBackground);
            canvas.StrokeSize = stroke * 1.5f;
            canvas.DrawLine(0, g.BottomTop, imgW, g.BottomTop);
            for (int col = 1; col <= g.BottomCols; col++)
                canvas.DrawLine(g.BottomColEdges[col], g.BottomTop,
                    g.BottomColEdges[col], imgH);
        }

        float fontSize = Math.Max(20, (g.ColEdges[1] - g.ColEdges[0]) / 8f);
        canvas.FontSize = fontSize;
        canvas.FontColor = AppColors.Get(ThemeKey.ButtonPrimaryText);
        for (int row = 0; row < mainRows; row++)
            for (int col = 0; col < g.Cols; col++)
            {
                var rect = g.MainCellRect(row, col, (int)imgW, (int)imgH);
                if (rect.Width <= 0 || rect.Height <= 0) continue;
                float left = rect.Left, top = rect.Top;
                float width = rect.Width, height = rect.Height;
                canvas.DrawString((row * g.Cols + col + 1).ToString(),
                    left + width * 0.08f, top + height * 0.05f,
                    Math.Max(1, width), fontSize * 1.5f, HorizontalAlignment.Left, VerticalAlignment.Top);
            }
        if (g.SeparateBottom)
            for (int col = 0; col < g.BottomCols; col++)
            {
                float left = g.BottomColEdges[col], width = g.BottomColEdges[col + 1] - left;
                canvas.DrawString((mainRows * g.Cols + col + 1).ToString(),
                    left + width * 0.08f, g.BottomTop,
                    Math.Max(1, width), fontSize * 1.5f, HorizontalAlignment.Left, VerticalAlignment.Top);
            }
        canvas.RestoreState();
        DrawCompleted?.Invoke();
    }
}
