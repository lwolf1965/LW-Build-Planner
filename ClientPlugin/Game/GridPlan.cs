using System.Threading;
using ClientPlugin.Policy;
using Keen.Game2.Simulation.WorldObjects.CubeGrids;

namespace ClientPlugin.Game;

/// <summary>
/// The planner of one grid: its build list, its running orders and its last check (Lone 2026-12-30: a job on the base
/// goes on while another one is added on the ship). GridPlans holds them all.
/// </summary>
internal sealed class GridPlan
{
    public readonly BuildList List = new();
    public readonly OrderBook Orders;

    /// <summary>Last check, for the screen. Null before the first check.</summary>
    public volatile PlanView LastView;

    /// <summary>The grid, or null while it is not in the world (just loaded and not matched yet, or gone). Game thread.</summary>
    public CubeGridComponent Grid;

    /// <summary>How the grid is found again after a load; null for a list from a version before grids had their own.</summary>
    public volatile GridMark Mark;

    /// <summary>Since when the grid is not in the world (GridPlans' clock, seconds), or below 0.</summary>
    public double MissingSince = -1;

    private int refreshQueued;

    public GridPlan() => Orders = new OrderBook(this);

    public string Name => Mark?.Name ?? "";

    /// <summary>Something to keep: a list, running orders, or finished orders still shown.</summary>
    public bool HasContent => List.Count > 0 || Orders.LedgerForCheck.Active || Orders.Lines.Count > 0;

    /// <summary>
    /// A HUD message with the grid's name, always: when adding blocks or a blueprint without the window open it is the
    /// only sign where they go (Lone 2026-12-30).
    /// </summary>
    public string Label(string message) => Name.Length > 0 ? $"[{Name}] {message}" : message;

    public void Say(string message) => PlanStore.Say(Label(message));
    public void SayDone(string message) => PlanStore.SayDone(Label(message));

    /// <summary>
    /// The list changed (any thread): the window's check follows it. Quick changes (clicks on [-] / [+]) give one check,
    /// not one each: while a re-check waits in the queue no other is added, and it reads the list when it runs.
    /// </summary>
    public void Refresh()
    {
        if (Interlocked.Exchange(ref refreshQueued, 1) == 1) return;
        PlannerEngine.Enqueue(c =>
        {
            Interlocked.Exchange(ref refreshQueued, 0);
            PlanService.Check(this, c, OrderMode.None, quiet: true);
        });
    }
}
