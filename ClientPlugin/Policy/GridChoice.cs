using System;
using System.Collections.Generic;
using System.Linq;

namespace ClientPlugin.Policy;

// Pure logic: no game, Harmony or Avalonia types here (compiled into tests/).

/// <summary>A grid the planner could work for, as seen from the player.</summary>
public sealed class GridOption<T>
{
    public T Grid;
    /// <summary>Metres from the player to the nearest crafter of the grid.</summary>
    public double Distance;
    /// <summary>The player sits in this grid (cockpit, seat).</summary>
    public bool Aboard;
    /// <summary>The player selected it in the window.</summary>
    public bool Selected;
}

/// <summary>
/// Which grid's planner the player means (Lone 2026-12-30: "auto select nearest accessible grid only", "range limit
/// 1 km or else no grid with crafters found"): the grid selected in the window (a small ship with a few crafters can be
/// parked on the big one that should do the work), else the ship the player sits in, else the grid with the nearest crafter.
/// </summary>
public static class GridChoice
{
    public const double RangeMetres = 1000;

    /// <summary>The grids the player can choose from, nearest first.</summary>
    public static List<GridOption<T>> InRange<T>(IEnumerable<GridOption<T>> options)
        => options.Where(o => o.Distance <= RangeMetres).OrderBy(o => o.Distance).ToList();

    /// <summary>What Auto means right now, whatever is selected; null when no grid is in range.</summary>
    public static GridOption<T> Auto<T>(IEnumerable<GridOption<T>> options)
    {
        var inRange = InRange(options);
        return inRange.FirstOrDefault(o => o.Aboard) ?? inRange.FirstOrDefault();
    }

    /// <summary>The chosen option, or null when no grid is in range.</summary>
    public static GridOption<T> Pick<T>(IReadOnlyCollection<GridOption<T>> options)
        => InRange(options).FirstOrDefault(o => o.Selected) ?? Auto(options);
}

/// <summary>
/// How a grid is recognised after a load. The game gives grids new ids at every start, so the name and the place in
/// the world at the save are all there is.
/// </summary>
public sealed class GridMark
{
    public string Name = "";
    public double X, Y, Z;

    /// <summary>Two grids with the same name: the one this close to the saved place is meant (a flying ship's place is up to 5 s old).</summary>
    public const double SameNameMetres = 2000;
    /// <summary>A renamed grid (an older save with the old name) is recognised only when it is where it was.</summary>
    public const double SamePlaceMetres = 5;

    public double DistanceTo(GridMark other)
    {
        double dx = X - other.X, dy = Y - other.Y, dz = Z - other.Z;
        return Math.Sqrt(dx * dx + dy * dy + dz * dz);
    }

    /// <summary>
    /// Index of the candidate this mark means, or -1: the only grid with the name (wherever it flew to), the nearest of
    /// several with the name, else a grid at the very place. Never a guess: a wrong grid would get the orders twice.
    /// </summary>
    public int FindIn(IReadOnlyList<GridMark> candidates)
    {
        var all = candidates.Select((mark, index) => (Index: index, mark.Name, Metres: DistanceTo(mark))).OrderBy(c => c.Metres).ToList();
        var named = all.Where(c => c.Name == Name).ToList();
        if (named.Count == 1) return named[0].Index;
        if (named.Count > 1) return named[0].Metres <= SameNameMetres ? named[0].Index : -1;
        return all.Count > 0 && all[0].Metres <= SamePlaceMetres ? all[0].Index : -1;
    }
}
