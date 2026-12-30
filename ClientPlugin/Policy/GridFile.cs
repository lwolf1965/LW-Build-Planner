using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

namespace ClientPlugin.Policy;

// Pure logic: no game, Harmony or Avalonia types here (compiled into tests/).

/// <summary>What the world's file keeps for one grid: its build list (PlanFile) and its running orders (OrderFile).</summary>
public sealed class GridSection
{
    /// <summary>Null: a file of an older version, written before lists belonged to grids.</summary>
    public GridMark Mark;
    public string List;
    /// <summary>Null when no orders run.</summary>
    public string Orders;
}

/// <summary>
/// The world's file, one section per grid (Lone 2026-12-30: jobs run and are saved for all grids). A section is a
/// "#grid" row (name and place), then the grid's list text and, after an "#orders" row, its orders text, both in their
/// own formats. Before them, a "#selected" row when a grid is selected in the window (Lone 2026-12-30: remembered after a
/// load). A file of version 0.1.1.0 or older holds one list only and reads as one section without a grid.
/// </summary>
public static class GridFile
{
    public const string Header = "LW Build Planner grids 1";
    private const string GridRow = "#grid";
    private const string SelectedRow = "#selected";
    private const string OrdersRow = "#orders";

    public static string Write(IEnumerable<GridSection> sections, GridMark selected = null)
    {
        var text = new StringBuilder().Append(Header).Append('\n');
        if (selected != null) text.Append(SelectedRow).Append(Place(selected)).Append('\n');
        foreach (var section in sections)
        {
            // A list from an older version whose grid was not found yet keeps "no grid".
            text.Append(GridRow);
            if (section.Mark != null) text.Append(Place(section.Mark));
            text.Append('\n').Append(Ended(section.List));
            if (section.Orders != null) text.Append(OrdersRow).Append('\n').Append(Ended(section.Orders));
        }
        return text.ToString();
    }

    public static List<GridSection> Read(string text) => Read(text, out _);

    /// <summary>selected: the grid selected in the window at the save, or null (Auto).</summary>
    public static List<GridSection> Read(string text, out GridMark selected)
    {
        selected = null;
        var sections = new List<GridSection>();
        if (string.IsNullOrEmpty(text)) return sections;
        var rows = text.Replace("\r\n", "\n").Split('\n');
        if (rows[0].Trim() != Header)
        {
            sections.Add(new GridSection { List = text });
            return sections;
        }
        var list = new StringBuilder();
        var orders = new StringBuilder();
        GridSection open = null;
        var inOrders = false;
        void Close()
        {
            if (open == null) return;
            open.List = list.ToString();
            open.Orders = orders.Length > 0 ? orders.ToString() : null;
            sections.Add(open);
            list.Clear();
            orders.Clear();
        }
        foreach (var row in rows.Skip(1))
        {
            var cells = row.Split('\t');
            if (cells[0] == SelectedRow) selected = PlaceOf(cells);
            else if (cells[0] == GridRow)
            {
                Close();
                inOrders = false;
                open = new GridSection { Mark = PlaceOf(cells) };
            }
            else if (cells[0] == OrdersRow) inOrders = true;
            else if (open != null && row.Length > 0) (inOrders ? orders : list).Append(row).Append('\n');
        }
        Close();
        return sections;
    }

    private static string Place(GridMark mark) => $"\t{Clean(mark.Name)}\t{N(mark.X)}\t{N(mark.Y)}\t{N(mark.Z)}";
    private static GridMark PlaceOf(string[] cells)
        => cells.Length >= 5 && D(cells[2], out var x) && D(cells[3], out var y) && D(cells[4], out var z)
            ? new GridMark { Name = cells[1], X = x, Y = y, Z = z } : null;
    private static string Ended(string text) => string.IsNullOrEmpty(text) || text.EndsWith('\n') ? text ?? "" : text + "\n";
    private static string N(double value) => value.ToString("0.##", CultureInfo.InvariantCulture);
    private static bool D(string text, out double value) => double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value);
    /// <summary>A name as the file keeps it; marks are compared by this form.</summary>
    public static string Clean(string value) => (value ?? "").Replace('\t', ' ').Replace('\r', ' ').Replace('\n', ' ').Trim();
}
