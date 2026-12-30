using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using ClientPlugin.Policy;
using Keen.Game2.Simulation.WorldObjects.CubeGrids;
using Keen.VRage.Core.Game.Data;
using Keen.VRage.Library.Mathematics;

namespace ClientPlugin.Game;

/// <summary>One line of the window's grid selector. Grid is only a key for the UI thread, never read there.</summary>
internal sealed record GridEntry(CubeGridComponent Grid, string Name, double Metres, int Crafters);

/// <summary>The window's grid selector: the grids in range, nearest first, the selected one (null: Auto), and the name of the one Auto takes.</summary>
internal sealed record GridMenu(IReadOnlyList<GridEntry> Grids, CubeGridComponent Selected, string AutoName);

/// <summary>
/// The plans of all grids (Lone 2026-12-30). All of them run at the same time; the player works with one, Current: the
/// grid selected in the window, else (Auto) the ship they sit in, else the grid with the nearest crafter, always within
/// 1 km (Policy/GridChoice). It is chosen when the player selects one in the window, and looked up again when the
/// player opens the window, presses Check, adds a block or a blueprint, or opens Blueprint Details; it never changes
/// under an open window. Game thread, except where noted.
/// </summary>
internal static class GridPlans
{
    private const double MarkSeconds = 5;
    private const double LostSeconds = 10;
    /// <summary>The client's ship and the server's are this close at most (the two run a moment apart).</summary>
    private const double SameShipMetres = 50;

    private static readonly object Gate = new();
    private static readonly List<GridPlan> Plans = new();
    private static readonly Stopwatch Clock = Stopwatch.StartNew();
    private static double markedAt;
    /// <summary>The grid selected in the window; null for Auto, or while it is not found again after a load. Game thread.</summary>
    private static CubeGridComponent selected;
    /// <summary>Its name and place, saved with the world (Lone 2026-12-30); null for Auto. The save reads it on any thread.</summary>
    private static volatile GridMark selectedMark;
    /// <summary>When the selection was read from the save (Clock, seconds): a world just loaded may need a moment.</summary>
    private static double selectedReadAt;

    /// <summary>For the world save: the selected grid, or null for Auto. Any thread.</summary>
    public static GridMark SelectedMark => selectedMark;

    /// <summary>Game thread, at a world load: the selection the save holds. The grid is found at the next look.</summary>
    public static void RestoreSelected(GridMark mark)
    {
        selected = null;
        selectedMark = mark;
        selectedReadAt = Clock.Elapsed.TotalSeconds;
        if (mark != null) PluginLog.Info($"Grid: '{mark.Name}' was selected at the save.");
    }

    /// <summary>The plan the window shows; null when no grid with crafters is near. Any thread reads it.</summary>
    public static volatile GridPlan Current;

    /// <summary>The grids to choose from, as of the last look; a new object every time. Null before the first. Any thread.</summary>
    public static volatile GridMenu Menu;

    /// <summary>The window asked for the nearest grid and the game thread has not answered yet. Any thread.</summary>
    public static volatile bool Looking;

    /// <summary>Any thread.</summary>
    public static List<GridPlan> All()
    {
        lock (Gate) return Plans.ToList();
    }

    /// <summary>A plan read back from the world's file; its grid is found at the next tick or choice.</summary>
    public static void Add(GridPlan plan)
    {
        lock (Gate) Plans.Add(plan);
    }

    /// <summary>A new world: nothing of the old one stays.</summary>
    public static void Clear()
    {
        lock (Gate) Plans.Clear();
        Current = null;
        Menu = null;
        selected = null;
        selectedMark = null;
        Looking = false;
    }

    /// <summary>"Stop orders and empty list" of the older-save dialog: for every grid, the whole save is an older one.</summary>
    public static void ResetAll()
    {
        foreach (var plan in All())
        {
            plan.List.Clear();
            plan.Orders.Reset();
        }
        DropEmpty();
    }

    public static string NameOf(CubeGridComponent grid) => GridFile.Clean(grid.DisplayName.EvaluateText());

    /// <summary>UI thread: a line of the window's grid selector was clicked; null is Auto. Shows that grid's plan.</summary>
    public static void Choose(GridEntry entry)
    {
        PluginLog.Info(entry == null ? "Window: grid selector set to Auto" : $"Window: grid '{entry.Name}' selected");
        PlannerEngine.Enqueue(_ =>
        {
            selected = entry?.Grid;
            selectedMark = entry == null ? null : new GridMark { Name = entry.Name };
            NoteSelected();
        });
        Look();
    }

    /// <summary>UI thread: the window opens or Check was pressed. Chooses the grid and checks its list.</summary>
    public static void Look()
    {
        Looking = true;
        PlannerEngine.Enqueue(c =>
        {
            try
            {
                var plan = Select(c);
                if (plan != null) PlanService.Check(plan, c, OrderMode.None);
            }
            finally { Looking = false; }
        });
    }

    /// <summary>
    /// Any thread: does something with the plan of the chosen grid; without one the player is told and nothing happens.
    /// </summary>
    public static void WithNearest(Action<GridPlan, PlannerContext> action) => PlannerEngine.Enqueue(c =>
    {
        var plan = Select(c);
        if (plan == null) PlanStore.Say(Tr.T("hud.noGridNear"));
        else action(plan, c);
    });

    /// <summary>Chooses the plan the player means and makes it Current; null when no grid is in range.</summary>
    public static GridPlan Select(PlannerContext context)
    {
        var grids = StockScan.Run(context);
        Bind(grids);
        var place = PlayerPlace.Last;
        var plans = All();
        GridPlan chosen = null;
        var entries = new List<GridEntry>();
        var autoName = "";
        if (place != null)
        {
            var aboard = AboardOf(place, grids.Keys);
            var options = new List<GridOption<CubeGridComponent>>();
            foreach (var scan in grids.Values)
            {
                // A grid whose crafters all stopped working stays reachable while it has a job.
                if (scan.Makers.Count == 0 && !plans.Any(p => ReferenceEquals(p.Grid, scan.Grid) && p.HasContent)) continue;
                var spots = scan.Makers.Count > 0 ? scan.Makers.Select(m => m.Entity) : new[] { scan.Grid.Entity };
                options.Add(new GridOption<CubeGridComponent>
                {
                    Grid = scan.Grid, Aboard = ReferenceEquals(scan.Grid, aboard), Selected = ReferenceEquals(scan.Grid, selected),
                    Distance = spots.Min(e => Vector3D.Distance(e.Data.GetWorldTransform().Position, place.Position)),
                });
            }
            entries.AddRange(GridChoice.InRange(options).Select(o => new GridEntry(o.Grid, NameOf(o.Grid), o.Distance, grids[o.Grid].Makers.Count)));
            if (GridChoice.Auto(options) is { } auto) autoName = NameOf(auto.Grid);
            var pick = GridChoice.Pick(options);
            if (pick?.Selected == true) NoteSelected();
            else if (selectedMark != null && (selected != null || Clock.Elapsed.TotalSeconds - selectedReadAt >= LostSeconds))
            {
                // Out of range, gone, or without a working crafter and a job: back to Auto, and the player is told.
                PluginLog.Info($"Grid: the selected '{selectedMark.Name}' is not in reach any more, back to Auto.");
                PlanStore.Say(Tr.T("hud.gridAuto", selectedMark.Name));
                selected = null;
                selectedMark = null;
            }
            if (pick != null)
            {
                chosen = plans.FirstOrDefault(p => ReferenceEquals(p.Grid, pick.Grid));
                if (chosen == null)
                {
                    chosen = new GridPlan { Grid = pick.Grid };
                    lock (Gate) Plans.Add(chosen);
                }
                chosen.Mark = MarkOf(pick.Grid);
            }
            if (!ReferenceEquals(chosen, Current))
                PluginLog.Info(pick == null
                    ? $"Grid: none with crafters within {GridChoice.RangeMetres:0} m ({options.Count} farther away)."
                    : $"Grid: '{chosen.Name}' ({(pick.Selected ? $"selected in the window, {pick.Distance:0} m away" : pick.Aboard ? "the player sits in it" : $"nearest crafter {pick.Distance:0} m away")}, {options.Count} grid(s) with crafters).");
        }
        else PluginLog.Info("Grid: the player's position is not known, none chosen.");
        Current = chosen;
        Menu = new GridMenu(entries, selected, autoName);
        DropEmpty();
        return chosen;
    }

    /// <summary>Orders to look after, or places to note (every few seconds while any grid has a job). Cheap.</summary>
    public static bool TickDue
    {
        get
        {
            lock (Gate) return Plans.Any(p => p.Orders.TickDue) || MarksDue && (selected != null || Plans.Any(p => p.HasContent));
        }
    }

    private static bool MarksDue => Clock.Elapsed.TotalSeconds - markedAt >= MarkSeconds;

    /// <summary>One pass over the orders of every grid.</summary>
    public static void Tick(PlannerContext context)
    {
        if (MarksDue)
        {
            markedAt = Clock.Elapsed.TotalSeconds;
            NoteMarks();
        }
        var due = All().Where(p => p.Orders.TickDue).ToList();
        if (due.Count == 0 && !All().Any(p => p.Grid == null && p.Mark != null)) return;
        var grids = StockScan.Run(context);
        Bind(grids);
        foreach (var plan in due)
        {
            try
            {
                if (plan.Grid == null || !grids.TryGetValue(plan.Grid, out var scan))
                {
                    plan.Orders.SkipTick(); // gone, or not found yet
                    continue;
                }
                if (plan.Orders.Tick(scan, grids)) PlanService.Check(plan, context, OrderMode.None, quiet: true); // the list changed: refresh the view
            }
            catch (Exception e) { PluginLog.Error($"Order tick of '{plan.Name}' failed: " + e); }
        }
    }

    /// <summary>
    /// No grid, no orders (Lone 2026-12-30): a plan whose grid is not found goes after a short wait (a world just loaded
    /// may need a moment), with its list and orders. They are never given to another grid. After Bind tried once more.
    /// </summary>
    private static void DropLost()
    {
        var now = Clock.Elapsed.TotalSeconds;
        foreach (var plan in All())
        {
            if (plan.Grid != null)
            {
                plan.MissingSince = -1;
                continue;
            }
            if (plan.Mark == null) continue; // a list from before grids had their own waits for the first grid with crafters
            if (plan.MissingSince < 0) plan.MissingSince = now;
            if (now - plan.MissingSince < LostSeconds) continue;
            lock (Gate) Plans.Remove(plan);
            if (ReferenceEquals(Current, plan)) Current = null;
            if (!plan.HasContent) continue;
            PluginLog.Info($"Grid '{plan.Name}' is gone: {plan.List.Count} list line(s) and its orders removed.");
            PlanStore.Say(Tr.T("hud.gridGone", plan.Name));
        }
    }

    /// <summary>Finds the grids of plans that have none (after a load); plans whose grid is gone for good go.</summary>
    private static void Bind(IReadOnlyDictionary<CubeGridComponent, GridStock> grids)
    {
        if (selected == null && selectedMark != null)
        {
            var all = grids.Values.Select(g => g.Grid).ToList();
            var at = selectedMark.FindIn(all.Select(MarkOf).ToList());
            if (at >= 0) selected = all[at];
        }
        var plans = All();
        foreach (var plan in plans.Where(p => p.Grid != null && !grids.ContainsKey(p.Grid)))
        {
            plan.Grid = null;
            plan.Orders.Suspend();
        }
        foreach (var plan in plans.Where(p => p.Grid == null))
        {
            var free = grids.Values.Where(g => plans.All(p => !ReferenceEquals(p.Grid, g.Grid))).ToList();
            GridStock found;
            if (plan.Mark == null)
                // A file from before grids had their own lists: the grid that version used, the one with the most crafters.
                found = free.Where(g => g.Makers.Count > 0).OrderByDescending(g => g.Makers.Count).FirstOrDefault();
            else
            {
                var index = plan.Mark.FindIn(free.Select(g => MarkOf(g.Grid)).ToList());
                found = index < 0 ? null : free[index];
            }
            if (found == null) continue;
            var was = plan.Mark;
            plan.Grid = found.Grid;
            plan.Mark = MarkOf(found.Grid);
            plan.MissingSince = -1;
            PluginLog.Info($"Grid '{plan.Name}' found again: {plan.List.Count} list line(s), orders {(plan.Orders.LedgerForCheck.Active ? "go on" : "none")}"
                           + (was == null ? " (from a list without a grid)." : $" ({was.DistanceTo(plan.Mark):0} m from its saved place)."));
        }
        DropLost();
    }

    /// <summary>The server's grid the player sits in, or null.</summary>
    private static CubeGridComponent AboardOf(PlayerPlace place, IEnumerable<CubeGridComponent> grids)
    {
        if (place.ShipName == null) return null;
        var near = grids.Where(g => NameOf(g) == place.ShipName)
            .Select(g => (Grid: g, Metres: Vector3D.Distance(g.Entity.Data.GetWorldTransform().Position, place.ShipPosition)))
            .OrderBy(g => g.Metres).FirstOrDefault();
        return near.Grid != null && near.Metres <= SameShipMetres ? near.Grid : null;
    }

    private static GridMark MarkOf(CubeGridComponent grid)
    {
        var at = grid.Entity.Data.GetWorldTransform().Position;
        return new GridMark { Name = NameOf(grid), X = at.X, Y = at.Y, Z = at.Z };
    }

    private static void NoteSelected()
    {
        if (selected == null) return;
        try { selectedMark = MarkOf(selected); }
        catch (Exception) { /* the grid was just removed: the last place stays, the next look goes back to Auto */ }
    }

    /// <summary>Name and place of the selected grid and of every grid with a job, for the next world save.</summary>
    private static void NoteMarks()
    {
        NoteSelected();
        foreach (var plan in All().Where(p => p.Grid != null && p.HasContent))
            try { plan.Mark = MarkOf(plan.Grid); }
            catch (Exception) { /* the grid was just removed: the last place stays */ }
    }

    /// <summary>Plans with nothing in them go, except the one on the screen.</summary>
    private static void DropEmpty()
    {
        lock (Gate) Plans.RemoveAll(p => !p.HasContent && !ReferenceEquals(p, Current));
    }

    /// <summary>Another grid with running orders shares storage with this one and makes the same part.</summary>
    public static bool MadeElsewhere(GridPlan plan, IReadOnlyCollection<GridStock> linked, string itemId)
        => All().Any(p => !ReferenceEquals(p, plan) && p.Grid != null && p.Orders.LedgerForCheck.QueuedOf(itemId) > 0
                          && linked.Any(g => ReferenceEquals(g.Grid, p.Grid)));
}
