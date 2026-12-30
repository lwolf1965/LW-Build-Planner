using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using ClientPlugin.Policy;
using Keen.Game2.Game.SessionComponents;
using Keen.Game2.Simulation.GameSystems.GameTimes;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks;
using Keen.Game2.Simulation.WorldObjects.Items;
using Keen.VRage.Core;
using Keen.VRage.Library.Definitions;
using Keen.VRage.Library.Utils;

namespace ClientPlugin.Game;

/// <summary>
/// Keeps the build lists and running orders of each world's grids across save and restart: one small file per world in
/// the plugin's own folder under the game's user-data folder (Singleton&lt;VRageCore&gt;.Instance.AppDataPath
/// \LwBuildPlanner\Worlds), named after the world's save id (WorldSessionComponent.SaveContainerId), one section per grid
/// (Policy/GridFile). Written when the game saves the world (every kind of save, see WorldSavePatch), so the file always
/// belongs to the save the world goes back to: after "exit without saving" or a crash the lists are the ones of the last
/// save, not ones with changes the world never saw. The grid selected in the window is kept too. Nothing listed, ordered or selected leaves no file (an old one is removed).
/// Read when a world loads. Save as / a new world's first save get their own file.
/// Versions up to 0.1.1.0 kept one list, and the orders in a second file ("&lt;id&gt;.orders.txt"): both are still read, and
/// the second file is removed at the next save, when its orders are in the first.
/// Blocks are found again by their definition Guid (DefinitionManager.TryGetDefinition); a block the game no longer
/// knows (mod removed) is dropped with a log line. Any file error is logged and never stops the game.
/// </summary>
internal static class PlanSave
{
    private static readonly object Gate = new();
    private static WeakReference<WorldSessionComponent> world;
    private static string lastId;
    // What the file holds now (null: no file), so an autosave with an unchanged list writes nothing.
    private static string writtenPath;
    private static string writtenText;

    /// <summary>A list line's key as the files write it: the picked definition's Guid (a blueprint line's composite).</summary>
    public static string KeyText(object key) => ((key as ProjectKey)?.Composite ?? key as Definition)?.Guid.ToString();

    /// <summary>The world's game time (saved with the world, runs while playing), in ticks; 0 when not found.</summary>
    private static long GameTimeOf(WorldSessionComponent world)
    {
        try { return world?.OwnedSession?.SessionComponents?.TryGet<GameTimeSessionComponent>()?.CurrentGameTime.Ticks ?? 0; }
        catch { return 0; }
    }

    /// <summary>The orders file of version 0.1.1.0.</summary>
    private static string OldOrdersPath(string listPath) => Path.ChangeExtension(listPath, ".orders.txt");

    private static string Folder => Path.Combine(Singleton<VRageCore>.Instance.AppDataPath, "LwBuildPlanner", "Worlds");

    /// <summary>A world is being left or loaded: stop writing until the new world's list is read.</summary>
    public static void Detach()
    {
        lock (Gate) world = null;
    }

    /// <summary>Game thread, right after a world loaded (GridPlans is already empty): reads that world's lists and orders.</summary>
    public static void Attach(WorldSessionComponent loaded)
    {
        try
        {
            var path = PathOf(loaded);
            var text = path != null && File.Exists(path) ? File.ReadAllText(path) : null;
            lock (Gate)
            {
                writtenPath = path;
                writtenText = text;
            }
            var sections = GridFile.Read(text, out var selected);
            GridPlans.RestoreSelected(selected);
            if (sections.Count == 1 && sections[0].Mark == null && sections[0].Orders == null && File.Exists(OldOrdersPath(path)))
                sections[0].Orders = File.ReadAllText(OldOrdersPath(path));
            long savedAt = 0;
            foreach (var section in sections) savedAt = Math.Max(savedAt, Restore(section));
            WarnIfOlder(loaded, savedAt);
            PluginLog.Info(path == null
                ? "Build list: this world has no save id yet; the lists are written from its first save on."
                : $"Build list: {sections.Count} grid(s) read ({Path.GetFileName(path)}).");
        }
        catch (Exception e)
        {
            PluginLog.Warn("Build list: reading the saved lists failed: " + e);
        }
        lock (Gate) world = new WeakReference<WorldSessionComponent>(loaded);
    }

    /// <summary>
    /// An older save of this world (autosave slot, backup, a reload after a disaster): the file is from the newest save.
    /// Says so and what to do (Lone 2026-11-20: "it warns the player and shows ways").
    /// </summary>
    private static void WarnIfOlder(WorldSessionComponent loaded, long savedAt)
    {
        var now = GameTimeOf(loaded);
        if (savedAt <= 0 || now <= 0 || now + TimeSpan.TicksPerMinute >= savedAt) return;
        PluginLog.Info($"Build list: this save is older than the list file ({TimeSpan.FromTicks(savedAt - now):%h}h {TimeSpan.FromTicks(savedAt - now):%m}m of game time); a dialog asks the player once the world is on screen.");
        PlannerEngine.AskAboutOlderSave(); // a HUD line now is lost under the loading screen
    }

    /// <summary>One grid's list and orders become a plan. Returns the game time the list was saved at (0: unknown).</summary>
    private static long Restore(GridSection section)
    {
        var plan = new GridPlan { Mark = section.Mark };
        var manager = Singleton<DefinitionManager>.Instance;
        var dropped = 0;
        var lines = PlanFile.Read(section.List, out var project, out var started, out var savedAt);
        foreach (var line in lines)
        {
            if (!Guid.TryParse(line.Block, out var blockId) || !manager.TryGetDefinition(blockId, out CubeBlockDefinition block))
            {
                dropped++;
                PluginLog.Warn($"Build list: '{line.Name}' is not in the game any more (mod removed?), dropped.");
                continue;
            }
            Definition picked = block;
            if (line.Key != line.Block && Guid.TryParse(line.Key, out var keyId) && manager.TryGetDefinition(keyId, out Definition keyDefinition)) picked = keyDefinition;
            var armor = PlanStore.IsArmor(block);
            plan.List.Restore(new PlannedEntry
            {
                // Blueprint project lines get their own key and no line limit (see BuildList.SetProject).
                Key = line.Project ? new ProjectKey(picked) : picked, Block = block, Armor = armor, Project = line.Project,
                Name = string.IsNullOrWhiteSpace(line.Name) ? GPick.NameOf(block) : line.Name,
                Count = line.Project ? line.Count : Math.Min(line.Count, PlanLimits.Max(armor)),
            });
        }
        plan.List.RestoreProject(project);
        plan.List.ProjectStarted = started && plan.List.ProjectName != null;
        PluginLog.Info($"Build list of '{plan.Name}': {plan.List.Count} line(s) restored{(dropped > 0 ? $", {dropped} dropped" : "")}"
                       + (plan.List.ProjectName != null ? $", blueprint '{plan.List.ProjectName}'" : "") + ".");
        RestoreOrders(plan, OrderFile.Read(section.Orders));
        if (plan.HasContent) GridPlans.Add(plan);
        return savedAt;
    }

    /// <summary>The orders saved with the list go on (OrderBook.Restore).</summary>
    private static void RestoreOrders(GridPlan plan, SavedOrders saved)
    {
        if (saved == null) return;
        var manager = Singleton<DefinitionManager>.Instance;
        var items = new Dictionary<string, ItemDefinition>();
        foreach (var id in saved.Parts.Select(p => p.Item).Concat(saved.HandedOut.Keys).Concat(saved.Groups.SelectMany(g => g.Parts.Keys)).Distinct())
            if (Guid.TryParse(id, out var itemId) && manager.TryGetDefinition(itemId, out ItemDefinition item)) items[id] = item;
            else PluginLog.Warn($"Orders: part '{id}' is not in the game any more (mod removed?), dropped.");
        plan.Orders.Restore(saved, plan.List.Snapshot(), items);
    }

    /// <summary>
    /// The game is saving this world (any thread; called by WorldSavePatch before the world's state is captured): the
    /// lists and orders of all grids go to the file of the save being written; nothing to keep removes the file.
    /// Another session's save (not the attached world) is ignored. Never throws: a file error is logged only.
    /// </summary>
    public static void WorldSaving(WorldSessionComponent saving)
    {
        lock (Gate)
        {
            if (world == null || !world.TryGetTarget(out var current) || !ReferenceEquals(current, saving)) return;
            try
            {
                var path = PathOf(current);
                if (path == null) return; // no save id: nothing to name the file by
                var time = GameTimeOf(current);
                var sections = GridPlans.All().Select(plan => SectionOf(plan, time)).Where(section => section != null).ToList();
                var selected = GridPlans.SelectedMark;
                if (sections.Count == 0 && selected == null)
                {
                    if (File.Exists(path))
                    {
                        File.Delete(path);
                        PluginLog.Info($"Build list: nothing listed or ordered at the world save, {Path.GetFileName(path)} removed.");
                    }
                    writtenPath = path;
                    writtenText = null;
                }
                else
                {
                    var text = GridFile.Write(sections, selected);
                    if (path != writtenPath || text != writtenText || !File.Exists(path)) Write(path, text, sections);
                }
                var old = OldOrdersPath(path);
                if (File.Exists(old)) File.Delete(old); // its orders are in the new file
            }
            catch (Exception e)
            {
                PluginLog.Warn("Build list: saving failed: " + e.Message);
            }
        }
    }

    private static void Write(string path, string text, List<GridSection> sections)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temp = path + ".tmp";
        File.WriteAllText(temp, text);
        File.Move(temp, path, true); // replace in one step: a crash never leaves half a file
        writtenPath = path;
        writtenText = text;
        PluginLog.Info($"Build list: {sections.Count} grid(s), {sections.Count(s => s.Orders != null)} with orders, written with the world save ({Path.GetFileName(path)}).");
    }

    /// <summary>What the file keeps of a plan; null when it has neither a list nor running orders.</summary>
    private static GridSection SectionOf(GridPlan plan, long time)
    {
        var entries = plan.List.Snapshot();
        var orders = plan.Orders.SavedText;
        if (entries.Count == 0 && orders == null) return null;
        var lines = entries.Select(e => new PlanLine
        {
            Key = KeyText(e.Key) ?? e.Block.Guid.ToString(),
            Block = e.Block.Guid.ToString(), Count = e.Count, Name = e.Name, Project = e.Project,
        });
        return new GridSection { Mark = plan.Mark, List = PlanFile.Write(lines, plan.List.ProjectName, plan.List.ProjectStarted, time), Orders = orders };
    }

    private static string PathOf(WorldSessionComponent loaded)
    {
        var id = Convert.ToString(loaded?.SaveContainerId);
        var name = PlanFile.FileName(id);
        if (id != lastId)
        {
            lastId = id;
            PluginLog.Info($"Build list: world save id '{id}'" + (name == null ? " (none yet)" : ""));
        }
        return name == null ? null : Path.Combine(Folder, name);
    }
}
