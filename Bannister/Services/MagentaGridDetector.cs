using SkiaSharp;

namespace Bannister.Services;

// Rectangles are measured on the original bitmap; the small bitmap is used only to find candidates.
internal static class MagentaGridDetector
{
    internal sealed record Result(IReadOnlyList<IReadOnlyList<SKRectI>> Rows,
        IReadOnlyList<(int Start, int End)> HorizontalLines,
        IReadOnlyList<IReadOnlyList<(int Start, int End)>> VerticalLines)
    {
        public int CellCount => Rows.Sum(row => row.Count);
    }

    private static bool IsSeparator(SKColor color) =>
        color.Red > 180 && color.Blue > 180 && color.Green < 90 && color.Alpha > 180;

    // Anti-aliased separator pixels are pale pink and fail IsSeparator.
    private static bool IsMagentaTint(SKColor color) => color.Alpha > 150 &&
        color.Red > 105 && color.Blue > 105 &&
        color.Red - color.Green > 25 && color.Blue - color.Green > 25;

    public static Result Detect(SKBitmap source)
    {
        int smallW = Math.Min(source.Width, 800);
        int smallH = Math.Min(source.Height, 800);
        using var small = source.Resize(new SKImageInfo(smallW, smallH), SKFilterQuality.None)
            ?? throw new InvalidOperationException("Could not scan the grid image.");
        var horizontal = Refine(source, small, FindLines(small, horizontal: true, 0, small.Height), true);
        horizontal = ExpandSoftEdges(source, horizontal, true, 0, source.Width);
        var rowBands = Bands(source.Height, horizontal);
        var rows = new List<IReadOnlyList<SKRectI>>();
        var verticalByRow = new List<IReadOnlyList<(int Start, int End)>>();
        bool foundLine = horizontal.Count > 0;
        foreach (var (top, bottom) in rowBands)
        {
            int smallTop = Math.Clamp(top * small.Height / source.Height, 0, small.Height - 1);
            int smallBottom = Math.Clamp((int)Math.Ceiling(bottom * (double)small.Height / source.Height),
                smallTop + 1, small.Height);
            var vertical = Refine(source, small,
                FindLines(small, horizontal: false, smallTop, smallBottom),
                false, top, bottom);
            vertical = ExpandSoftEdges(source, vertical, false, top, bottom);
            foundLine |= vertical.Count > 0;
            verticalByRow.Add(vertical);
            var cells = new List<SKRectI>();
            foreach (var (left, right) in Bands(source.Width, vertical))
                if (right - left >= 8 && bottom - top >= 8)
                    cells.Add(new SKRectI(left, top, right, bottom));
            rows.Add(cells);
        }
        if (!foundLine) return new Result([], [], []);
        return new Result(rows, horizontal, verticalByRow);
    }

    private static List<(int Start, int End)> FindLines(SKBitmap bitmap, bool horizontal,
        int bandStart, int bandEnd)
    {
        int axisLength = horizontal ? bitmap.Height : bitmap.Width;
        int crossLength = horizontal ? bitmap.Width : bandEnd - bandStart;
        if (crossLength <= 0) return [];
        var marked = new bool[axisLength];
        for (int axis = 0; axis < axisLength; axis++)
        {
            int hits = 0;
            for (int cross = 0; cross < crossLength; cross++)
            {
                int x = horizontal ? cross : axis;
                int y = horizontal ? axis : bandStart + cross;
                if (IsSeparator(bitmap.GetPixel(x, y))) hits++;
            }
            marked[axis] = hits >= Math.Ceiling(crossLength * 0.60);
        }
        var lines = new List<(int Start, int End)>();
        for (int index = 0; index < marked.Length;)
        {
            if (!marked[index]) { index++; continue; }
            int start = index++;
            int last = start;
            while (index < marked.Length)
            {
                if (marked[index]) last = index;
                else if (index - last > 2) break;
                index++;
            }
            if (last - start + 1 >= 2) lines.Add((start, last + 1));
        }
        return lines;
    }

    private static List<(int Start, int End)> Refine(SKBitmap source, SKBitmap small,
        IReadOnlyList<(int Start, int End)> candidates, bool horizontal,
        int bandTop = 0, int bandBottom = 0)
    {
        int fullLength = horizontal ? source.Height : source.Width;
        int smallLength = horizontal ? small.Height : small.Width;
        int span = Math.Max(3, (int)Math.Ceiling(fullLength / (double)smallLength) * 3);
        var result = new List<(int Start, int End)>();
        foreach (var (start, end) in candidates)
        {
            int from = Math.Max(0, start * fullLength / smallLength - span);
            int to = Math.Min(fullLength, (int)Math.Ceiling(end * (double)fullLength / smallLength) + span);
            var marked = new List<int>();
            int crossStart = horizontal ? 0 : bandTop;
            int crossEnd = horizontal ? source.Width : bandBottom;
            for (int axis = from; axis < to; axis++)
            {
                int hits = 0;
                for (int cross = crossStart; cross < crossEnd; cross++)
                    if (IsSeparator(source.GetPixel(horizontal ? cross : axis,
                            horizontal ? axis : cross))) hits++;
                if (hits >= Math.Ceiling((crossEnd - crossStart) * 0.60)) marked.Add(axis);
            }
            if (marked.Count >= 2)
                result.Add((marked[0], marked[^1] + 1));
        }
        return result.OrderBy(line => line.Start)
            .Aggregate(new List<(int Start, int End)>(), (merged, line) =>
            {
                if (merged.Count > 0 && line.Start <= merged[^1].End + 2)
                    merged[^1] = (merged[^1].Start, Math.Max(merged[^1].End, line.End));
                else merged.Add(line);
                return merged;
            });
    }

    private static List<(int Start, int End)> ExpandSoftEdges(SKBitmap bitmap,
        IReadOnlyList<(int Start, int End)> lines, bool horizontal, int crossStart, int crossEnd)
    {
        int length = horizontal ? bitmap.Height : bitmap.Width;
        bool PredominantlyTinted(int axis)
        {
            int hits = 0;
            for (int cross = crossStart; cross < crossEnd; cross++)
                if (IsMagentaTint(bitmap.GetPixel(horizontal ? cross : axis,
                        horizontal ? axis : cross))) hits++;
            return hits >= Math.Ceiling((crossEnd - crossStart) * 0.50);
        }
        var expanded = new List<(int Start, int End)>();
        foreach (var line in lines)
        {
            int start = line.Start, end = line.End;
            int limit = Math.Max(12, (line.End - line.Start) * 2);
            for (int step = 0; step < limit && start > 0 && PredominantlyTinted(start - 1); step++)
                start--;
            for (int step = 0; step < limit && end < length && PredominantlyTinted(end); step++)
                end++;
            expanded.Add((start, end));
        }
        return expanded;
    }

    private static List<(int Start, int End)> Bands(int length,
        IReadOnlyList<(int Start, int End)> lines)
    {
        var bands = new List<(int Start, int End)>();
        const int safetyInset = 3;
        int position = Math.Min(length, safetyInset);
        foreach (var line in lines)
        {
            int beforeLine = Math.Max(position, line.Start - safetyInset);
            if (beforeLine - position >= 8) bands.Add((position, beforeLine));
            position = Math.Max(position, Math.Min(length, line.End + safetyInset));
        }
        int last = Math.Max(position, length - safetyInset);
        if (last - position >= 8) bands.Add((position, last));
        return bands;
    }
}
