using PadX.Core;

namespace PadX.App.ViewModels;

[Flags]
internal enum ZoneEdges { None = 0, Left = 1, Top = 2, Right = 4, Bottom = 8 }

internal static class ZoneEditorGeometry
{
    public const double MinimumSize = .02;
    private const double PreferredSize = .2;

    public static bool IsValid(Zone candidate, Zone previous) =>
        ValidAxis(candidate.X, candidate.Width, previous.Width) &&
        ValidAxis(candidate.Y, candidate.Height, previous.Height);

    private static bool ValidAxis(double start, double length, double previousLength) =>
        start >= 0 && length >= Math.Min(previousLength, MinimumSize) && start + length <= 1;

    public static Zone Move(Zone start, double dx, double dy) => start with
    {
        X = Math.Clamp(start.X + dx, 0, 1 - start.Width),
        Y = Math.Clamp(start.Y + dy, 0, 1 - start.Height)
    };

    public static Zone Resize(Zone start, ZoneEdges edges, double dx, double dy)
    {
        var x = ResizeAxis(start.X, start.Width, dx, edges.HasFlag(ZoneEdges.Left), edges.HasFlag(ZoneEdges.Right));
        var y = ResizeAxis(start.Y, start.Height, dy, edges.HasFlag(ZoneEdges.Top), edges.HasFlag(ZoneEdges.Bottom));
        return start with { X = x.Origin, Width = x.Length, Y = y.Origin, Height = y.Length };
    }

    private static (double Origin, double Length) ResizeAxis(double origin, double length, double delta, bool near, bool far)
    {
        if (delta == 0 || (!near && !far))
            return (origin, length);

        var minimum = Math.Min(length, MinimumSize);
        var end = origin + length;
        if (near)
        {
            var next = Math.Clamp(origin + delta, 0, Math.Max(0, end - minimum));
            return next == origin ? (origin, length) : (next, Math.Max(minimum, end - next));
        }

        return (origin, Math.Clamp(length + delta, minimum, Math.Max(minimum, 1 - origin)));
    }

    public static bool Overlaps(Zone a, Zone b) =>
        a.X < b.X + b.Width && b.X < a.X + a.Width &&
        a.Y < b.Y + b.Height && b.Y < a.Y + a.Height;

    // Sweep one axis at a time so fast pointer updates cannot skip a thin neighbor.
    public static Zone Constrain(Zone from, Zone target, IEnumerable<Zone> neighbors)
    {
        var horizontal = Limit(from.X, from.Width, target.X, target.Width,
            neighbors.Where(z => z.Y < from.Y + from.Height && from.Y < z.Y + z.Height)
                     .Select(z => (z.X, z.Width)));
        var vertical = Limit(from.Y, from.Height, target.Y, target.Height,
            neighbors.Where(z => z.X < horizontal.Position + horizontal.Size && horizontal.Position < z.X + z.Width)
                     .Select(z => (z.Y, z.Height)));
        return target with { X = horizontal.Position, Width = horizontal.Size,
                             Y = vertical.Position, Height = vertical.Size };
    }

    private static (double Position, double Size) Limit(double start, double size, double position, double length,
        IEnumerable<(double Start, double Size)> obstacles)
    {
        double min = 0, max = 1;
        foreach (var edge in obstacles)
        {
            if (edge.Start >= start + size)
                max = Math.Min(max, edge.Start);
            else if (edge.Start + edge.Size <= start)
                min = Math.Max(min, edge.Start + edge.Size);
            // Existing overlaps in imported layouts can still be separated.
        }
        if (position >= min && position + length <= max)
            return (position, length);

        if (size == length)
        {
            double x = Math.Max(min, Math.Min(position, max - size));
            if (x + size > max)
                x = Math.BitDecrement(x);
            return x < min ? (start, size) : (x, size);
        }

        double end = Math.Min(position + length, max);
        position = Math.Max(position, min);
        length = end - position;
        if (position + length > max)
            length = Math.BitDecrement(length);
        return length < Math.Min(size, MinimumSize) ? (start, size) : (position, length);
    }

    public static Zone? FindPlacement(string id, IReadOnlyList<Zone> existing)
    {
        var startsX = existing.Select(zone => zone.X + zone.Width).Prepend(0).Distinct().Order().ToArray();
        var startsY = existing.Select(zone => zone.Y + zone.Height).Prepend(0).Distinct().Order().ToArray();
        foreach (var (width, height) in new[]
                 {
                     (PreferredSize, PreferredSize), (PreferredSize, MinimumSize),
                     (MinimumSize, PreferredSize), (MinimumSize, MinimumSize)
                 })
        {
            foreach (var y in startsY.Where(y => y + height <= 1))
            foreach (var x in startsX.Where(x => x + width <= 1))
            {
                var candidate = new Zone(id, x, y, width, height);
                if (!existing.Any(zone => Overlaps(candidate, zone)))
                    return candidate;
            }
        }

        return null;
    }
}
