using SkiaSharp;

namespace Bannister.Services;

public sealed record GridCuttingSource(string Name, Func<Task<Stream>> OpenReadAsync,
    string? OriginalPath = null, string? ContentUri = null, string? SourceFolderId = null);

public enum GridSourceAfterCrop { MoveToCropped, Delete, Keep }
public enum GridSourceActionStatus { Moved, Deleted, Kept, Failed }
public sealed record GridSourceActionResult(GridCuttingSource Source,
    GridSourceActionStatus Status, string Detail = "");
public sealed record GridSourceFolder(string Name, string Id);
public sealed class GridSourceFolderAccessException(string message) : IOException(message);

public enum GridSourceDeleteStatus { Deleted, Declined, NotPossible }

public sealed record GridSourceDeleteResult(GridCuttingSource Source,
    GridSourceDeleteStatus Status, string Detail = "");

public sealed record GridCutPanel(int Row, int Column, string FileName, byte[] Bytes, SKRectI Rect);

public sealed record GridCuttingResult(GridCuttingSource Source, byte[] OriginalBytes,
    GridGeometry Geometry, IReadOnlyList<GridCutPanel> Panels);

public sealed record GridPanelSaveFailure(string FileName, string Error);

public sealed record GridPanelSaveOutcome(int Saved, IReadOnlyList<GridPanelSaveFailure> Failures);

public static class GridPanelOutput
{
    public static string Destination(GridCuttingSource source, string fallbackBase) =>
        Path.Combine(Path.GetDirectoryName(source.OriginalPath) ?? fallbackBase, "cropped_panels");

    public static Task<string> SaveAsync(IPanelSaver saver, GridCuttingResult output,
        string fallbackBase) =>
        saver.SavePanelsAsync(output.Panels.Select(panel => (panel.FileName, panel.Bytes)).ToList(),
            Destination(output.Source, fallbackBase));

    public static async Task<GridPanelSaveOutcome> SaveBestEffortAsync(IPanelSaver saver,
        GridCuttingResult output, string fallbackBase)
    {
        var failed = new List<GridPanelSaveFailure>();
        int saved = 0;
        string destination = Destination(output.Source, fallbackBase);
        foreach (var panel in output.Panels)
        {
            try
            {
                await saver.SavePanelsAsync([(panel.FileName, panel.Bytes)], destination);
                saved++;
            }
            catch (Exception ex)
            {
                failed.Add(new GridPanelSaveFailure(panel.FileName, ex.Message));
            }
        }
        return new GridPanelSaveOutcome(saved, failed);
    }
}

public sealed class GridGeometry
{
    public int Cols;
    public int Rows;
    public int CellW;
    public int CellH;
    public int Margin;
    public int Gutter;
    public bool SeparateBottom;
    public int BottomCols;
    public int BottomCellW;
    public int BottomCellH;
    public int[] ColEdges = [];
    public int[][] RowColEdges = [];
    public int[] RowEdges = [];
    public int BottomTop;
    public int[] BottomColEdges = [];
    public int MainRows => SeparateBottom ? Math.Max(1, Rows - 1) : Rows;

    public void EnsureEdges(int imgW, int imgH)
    {
        if (ColEdges.Length != Cols + 1)
            ColEdges = Enumerable.Range(0, Cols + 1).Select(i =>
                Margin + i * CellW + (i == 0 ? 0 : (i - 1) * Gutter +
                    (i == Cols ? 0 : Gutter / 2))).ToArray();
        if (RowEdges.Length != MainRows + 1)
            RowEdges = Enumerable.Range(0, MainRows + 1).Select(i =>
                Margin + i * CellH + (i == 0 ? 0 : (i - 1) * Gutter +
                    (i == MainRows ? 0 : Gutter / 2))).ToArray();
        if (SeparateBottom)
        {
            if (BottomTop <= 0) BottomTop = Math.Max(0, imgH - BottomCellH);
            if (BottomColEdges.Length != BottomCols + 1)
                BottomColEdges = Enumerable.Range(0, BottomCols + 1)
                    .Select(i => i * BottomCellW).ToArray();
        }
    }

    public SKRectI MainCellRect(int row, int col, int imageW, int imageH)
    {
        if (RowColEdges.Length > row && RowColEdges[row].Length <= col + 1)
            return new SKRectI(0, 0, 0, 0);
        int[] edges = RowColEdges.Length > row ? RowColEdges[row] : ColEdges;
        int left = Math.Clamp(edges[col] + (col == 0 ? 0 : Gutter - Gutter / 2), 0, imageW);
        int right = Math.Clamp(edges[col + 1] - (col == Cols - 1 ? 0 : Gutter / 2), 0, imageW);
        int top = Math.Clamp(RowEdges[row] + (row == 0 ? 0 : Gutter - Gutter / 2), 0, imageH);
        int bottom = Math.Clamp(RowEdges[row + 1] - (row == MainRows - 1 ? 0 : Gutter / 2), 0, imageH);
        return new SKRectI(left, top, right, bottom);
    }

    public GridGeometry Clone()
    {
        var clone = (GridGeometry)MemberwiseClone();
        clone.ColEdges = (int[])ColEdges.Clone();
        clone.RowColEdges = RowColEdges.Select(edges => (int[])edges.Clone()).ToArray();
        clone.RowEdges = (int[])RowEdges.Clone();
        clone.BottomColEdges = (int[])BottomColEdges.Clone();
        return clone;
    }
}
