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

    public static Zone FindPlacement(string id, IReadOnlyList<Zone> existing)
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

        return new Zone(id, .4, .4, PreferredSize, PreferredSize);
    }
}
