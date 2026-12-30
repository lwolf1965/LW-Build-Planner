using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Threading;
using ClientPlugin.Policy;
using Keen.Game2.Client.UI.Shared.UGC.Blueprint;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks;
using Keen.VRage.Library.Definitions;

namespace ClientPlugin.Game;

/// <summary>
/// Reads blueprints: for the add key in the terminal's Blueprints tab (the selected blueprint goes into the build list as
/// the blueprint project, BuildList.SetProject; one blueprint at a time, it replaces the previous one) and for the Build
/// Planner box in the game's Blueprint Details screen (BlueprintPanel: read, checked, added only on its button).
/// How a blueprint is read (found with the blueprint probe, 2026-11-17):
///   - the Blueprints tab is TerminalScreenViewModel._selectedSubScreen._content (TerminalBlueprintsScreenViewModel);
///   - SelectedBlueprint is a BlueprintViewModel: BlueprintID is the name, Metadata.BlockCount the number of blocks;
///   - Model.TryLoadGridAsync(lifetime) with the screen's _toolbarInputHandler as lifetime (as the game's own
///     "Place blueprint") returns the game's own Task&lt;BlueprintEntityBundle&gt; (a struct): polled every frame,
///     IsCompleted, then TryGetResult;
///   - BlueprintEntityBundle.Bundle.Builders: EntityObjectBuilders { Definition, ObjectBuilders, DebugName }. A grid's
///     HierarchyComponentObjectBuilder.Children holds every block of that grid (armor included) as an EntityObjectBuilder
///     whose Definition is the block's EntityCompositeDefinition (its Definitions hold the CubeBlockDefinition). The
///     working blocks also appear as top-level builders; they are not counted twice.
/// Runs on the UI thread (terminal hook, the box's timer), except the walk over the loaded blocks: that runs on a worker
/// thread (it only reads the loaded object builders, which belong to this read), so a ship of tens of thousands of blocks
/// does not stop the frame (hub review of PR #42). Names are made on the UI thread, once per block kind.
/// Reads only: nothing is placed.
/// </summary>
internal static class BlueprintRead
{
    private const BindingFlags Flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

    /// <summary>A started read: the game's load task, polled until it has finished.</summary>
    private sealed class Load
    {
        public object Task;
        public DateTime Since;
        public string Name;
        public int Expected;
        public bool FromKey;
        public Action<List<PlannedEntry>> Done;
        public Action Failed;
    }

    /// <summary>
    /// A read that takes longer is given up. Nearly all of the time is the game's own load: a 263,447-block ship took
    /// it 27 s (2026-12-30), counting the blocks 0.2 s.
    /// </summary>
    private const double ReadSeconds = 120;

    private static readonly List<Load> Loads = new();
    /// <summary>Key reads whose blocks are being counted on the worker thread (a second key press waits for them).</summary>
    private static int countingFromKey;
    private static WeakReference<object> lastScreen = new(null);
    private static long lastScreenLook;

    /// <summary>
    /// The toolbar input handler of the Blueprints tab the terminal showed last (the lifetime the game's "Place" loads
    /// with), for the Blueprint Details screen when its own action handler has none. Null when there was none.
    /// </summary>
    public static object LastLifetime => lastScreen.TryGetTarget(out var screen) ? Value(screen, "_toolbarInputHandler") : null;

    /// <summary>The Blueprints tab's view model while that tab is the open one, else null.</summary>
    public static object OpenScreen(object terminal)
    {
        foreach (var member in new[] { "_selectedSubScreen", "_activeSubScreen" })
        {
            var content = Value(Value(terminal, member), "_content");
            if (content?.GetType().Name == "TerminalBlueprintsScreenViewModel") return content;
        }
        return null;
    }

    /// <summary>In the id of a subscribed blueprint ("steam_ugc_3442183009").</summary>
    private const string WorkshopId = "_ugc_";

    /// <summary>
    /// The blueprint's name: its id in the blueprint list, for a Workshop one its title (the id is only a number there).
    /// "?" when it has none.
    /// </summary>
    public static string NameOf(object blueprint)
    {
        var name = Convert.ToString(Value(blueprint, "BlueprintID"));
        if (name != null && name.Contains(WorkshopId) && blueprint is BlueprintViewModel item)
        {
            var title = BlueprintNames.Title(item.Name.EvaluateText());
            if (title.Length > 0) return title; // empty while the game has not read it yet: the id
        }
        if (string.IsNullOrWhiteSpace(name)) name = GPick.Text(Value(Value(blueprint, "Metadata"), "DisplayName"));
        return string.IsNullOrWhiteSpace(name) ? "?" : name;
    }

    /// <summary>
    /// The add key in the terminal. Returns true when the Blueprints tab is open: then the key belongs to the blueprint
    /// (it is read, or the player is told why not) and must not add a G menu block.
    /// </summary>
    public static bool TryStart(object terminal)
    {
        var screen = OpenScreen(terminal);
        if (screen == null) return false;
        GameLanguage.Refresh();
        bool busy;
        lock (Loads) busy = Loads.Any(l => l.FromKey) || Volatile.Read(ref countingFromKey) > 0;
        if (busy)
        {
            PlanStore.Say(Tr.T("hud.bpBusy"));
            return true;
        }
        var selected = Value(screen, "SelectedBlueprint") ?? Value(screen, "_selectedBlueprint");
        if (selected == null)
        {
            PlanStore.Say(Tr.T("hud.bpSelect"));
            return true;
        }
        var name = NameOf(selected);
        if (!Start(selected, Value(screen, "_toolbarInputHandler"), lines => AddProject(name, lines),
                () => PlanStore.Say(Tr.T("hud.bpFailed", name)), fromKey: true))
            PlanStore.Say(Tr.T("hud.bpFailed", name));
        return true;
    }

    /// <summary>
    /// Starts reading a blueprint (a BlueprintViewModel). lifetime: the game's toolbar input handler, as for the game's
    /// own "Place". done gets the counted block lines (never empty), failed is called when it could not be read.
    /// Both are called from Poll. False when the read could not even start (logged).
    /// </summary>
    public static bool Start(object blueprint, object lifetime, Action<List<PlannedEntry>> done, Action failed, bool fromKey = false)
    {
        var name = NameOf(blueprint);
        var expected = 0;
        try { expected = Convert.ToInt32(Value(Value(blueprint, "Metadata"), "BlockCount") ?? 0); }
        catch (Exception) { /* not a number */ }

        try
        {
            if (lifetime == null) throw new InvalidOperationException("no toolbar input handler to load with");
            var model = Value(blueprint, "Model");
            var load = model?.GetType().GetMethods(Flags).FirstOrDefault(m => m.Name == "TryLoadGridAsync");
            if (load == null) throw new MissingMethodException("Blueprint.TryLoadGridAsync not found");
            var args = load.GetParameters().Select(p =>
                p.ParameterType.IsInstanceOfType(lifetime) || p.ParameterType == typeof(object) ? lifetime
                : p.HasDefaultValue ? p.DefaultValue
                : p.ParameterType.IsValueType ? Activator.CreateInstance(p.ParameterType) : null).ToArray();
            var task = load.Invoke(model, args);
            if (task == null) throw new InvalidOperationException("the load returned nothing");
            lock (Loads)
                Loads.Add(new Load
                {
                    Task = task, Since = DateTime.Now, Name = name, Expected = expected, FromKey = fromKey,
                    Done = done, Failed = failed,
                });
            PluginLog.Info($"Blueprint '{name}': reading ({expected} blocks){(fromKey ? "" : " for the details screen")}.");
            return true;
        }
        catch (Exception e)
        {
            PluginLog.Error($"Blueprint '{name}' could not be read: {e}");
            return false;
        }
    }

    /// <summary>Terminal hook and the box's timer: finished reads are counted and handed to their callers.</summary>
    public static void Poll(object terminal = null)
    {
        if (terminal != null && Environment.TickCount64 - lastScreenLook > 500)
        {
            lastScreenLook = Environment.TickCount64;
            var screen = OpenScreen(terminal);
            if (screen != null) lastScreen = new WeakReference<object>(screen);
        }
        List<Load> finished;
        lock (Loads)
        {
            if (Loads.Count == 0) return;
            finished = Loads.Where(l => Finished(l) || DateTime.Now - l.Since > TimeSpan.FromSeconds(ReadSeconds)).ToList();
            foreach (var load in finished) Loads.Remove(load);
        }
        foreach (var load in finished) Finish(load);
    }

    private static bool Finished(Load load)
    {
        try { return load.Task.GetType().GetProperty("IsCompleted")?.GetValue(load.Task) as bool? ?? true; }
        catch (Exception) { return true; }
    }

    private static void Finish(Load load)
    {
        object bundle;
        try
        {
            var task = load.Task;
            var type = task.GetType();
            var done = type.GetProperty("IsCompleted")?.GetValue(task) as bool? ?? true;
            if (!done) throw new TimeoutException($"not read within {ReadSeconds:0} s, given up");

            bundle = null;
            var tryGet = type.GetMethods().FirstOrDefault(m => m.Name == "TryGetResult" && m.GetParameters().Length == 1);
            if (tryGet != null)
            {
                var outArgs = new object[1];
                if (tryGet.Invoke(task, outArgs) is true) bundle = outArgs[0];
            }
            if (bundle == null)
            {
                var awaiter = type.GetMethod("GetAwaiter", Type.EmptyTypes)?.Invoke(task, null);
                bundle = awaiter?.GetType().GetMethod("GetResult", Type.EmptyTypes)?.Invoke(awaiter, null);
            }
            if (bundle == null) throw new InvalidOperationException("the load gave no result");
        }
        catch (Exception e)
        {
            PluginLog.Error($"Blueprint '{load.Name}' could not be read: {e}");
            Deliver(load, null);
            return;
        }

        if (load.FromKey) Interlocked.Increment(ref countingFromKey);
        Task.Run(() => Walk(bundle)).ContinueWith(walk => Dispatcher.UIThread.Post(() =>
        {
            if (load.FromKey) Interlocked.Decrement(ref countingFromKey);
            List<PlannedEntry> lines = null;
            try
            {
                if (walk.IsFaulted) throw walk.Exception.GetBaseException();
                lines = Lines(load.Name, walk.Result, load.Expected);
                if (lines.Count == 0) throw new InvalidOperationException("no blocks found");
            }
            catch (Exception e)
            {
                PluginLog.Error($"Blueprint '{load.Name}' could not be read: {e}");
                lines = null;
            }
            Deliver(load, lines);
        }));
    }

    private static void Deliver(Load load, List<PlannedEntry> lines)
    {
        try
        {
            if (lines == null) load.Failed?.Invoke();
            else load.Done?.Invoke(lines);
        }
        catch (Exception e) { PluginLog.Error($"Blueprint '{load.Name}': the reader's caller failed: {e}"); }
    }

    /// <summary>
    /// Makes the lines the blueprint project of the nearest grid's list (it replaces another one there) and says so.
    /// added: called on the UI thread afterwards.
    /// </summary>
    public static void AddProject(string name, List<PlannedEntry> lines, Action added = null) => GridPlans.WithNearest((plan, context) =>
    {
        var previous = plan.List.SetProject(name, lines);
        var total = lines.Sum(l => l.Count);
        plan.Say(previous == null || previous == name
            ? Tr.T("hud.bpAdded", name, total, lines.Count)
            : Tr.T("hud.bpReplaced", name, previous, total, lines.Count));
        PlanService.Check(plan, context, OrderMode.None); // the parts table follows the new list
        if (added != null) Dispatcher.UIThread.Post(added);
    });

    /// <summary>What the walk over a loaded blueprint found: blocks per definition (in the order met) and their blocks.</summary>
    private sealed class Tally
    {
        public readonly Dictionary<Definition, int> Counts = new(ReferenceEqualityComparer.Instance);
        public readonly Dictionary<Definition, CubeBlockDefinition> Blocks = new(ReferenceEqualityComparer.Instance);
        public int Grids;
        public int Unknown;
    }

    /// <summary>
    /// Counts the blocks of every grid in the bundle (worker thread: reads only, no names, no game calls besides
    /// property reads). Each definition is looked at once (block or not), not once per block.
    /// </summary>
    private static Tally Walk(object bundle)
    {
        var tally = new Tally();
        var notBlocks = new HashSet<Definition>(ReferenceEqualityComparer.Instance);
        var seen = new HashSet<object>(ReferenceEqualityComparer.Instance);

        CubeBlockDefinition CubeOf(Definition definition)
        {
            if (definition == null || notBlocks.Contains(definition)) return null;
            if (tally.Blocks.TryGetValue(definition, out var known)) return known;
            var cube = Cube(definition);
            if (cube == null) notBlocks.Add(definition);
            else tally.Blocks[definition] = cube;
            return cube;
        }

        void Visit(object entity)
        {
            if (entity == null || !seen.Add(entity)) return;
            tally.Grids++;
            foreach (var component in Items(Value(entity, "ObjectBuilders") as IEnumerable))
            {
                if (component?.GetType().Name != "HierarchyComponentObjectBuilder") continue;
                foreach (var child in Items(Value(component, "Children") as IEnumerable))
                {
                    var definition = Value(child, "Definition") as Definition;
                    if (CubeOf(definition) == null)
                    {
                        if (definition == null) tally.Unknown++;
                        else Visit(child); // a grid inside (subgrid)
                        continue;
                    }
                    tally.Counts[definition] = tally.Counts.GetValueOrDefault(definition) + 1;
                    // A block can carry a subgrid in its own hierarchy (rotor, piston, hinge tops).
                    foreach (var sub in Items(Value(child, "ObjectBuilders") as IEnumerable))
                        if (sub?.GetType().Name == "HierarchyComponentObjectBuilder")
                            foreach (var inner in Items(Value(sub, "Children") as IEnumerable))
                                if (Value(inner, "Definition") is Definition innerDefinition && CubeOf(innerDefinition) == null) Visit(inner);
                }
            }
        }

        // Every top-level builder that is not a block is a grid; its hierarchy holds its blocks (and maybe subgrids).
        var builders = Items(Value(Value(bundle, "Bundle") ?? bundle, "Builders") as IEnumerable);
        foreach (var builder in builders)
            if (CubeOf(Value(builder, "Definition") as Definition) == null) Visit(builder);
        return tally;
    }

    /// <summary>The counted blocks as build list lines of the blueprint project (UI thread: names once per kind).</summary>
    private static List<PlannedEntry> Lines(string name, Tally tally, int expected)
    {
        var kinds = tally.Counts.Select(c => new BlueprintKind<object>
        {
            Key = c.Key, Name = GPick.NameOf(tally.Blocks[c.Key]), Path = c.Key.ToString(), Count = c.Value,
        });
        var lines = BlueprintNames.Lines(kinds).Select(k => new PlannedEntry
        {
            Key = new ProjectKey((Definition)k.Key), Name = k.Name, Block = tally.Blocks[(Definition)k.Key], Count = k.Count,
            Armor = PlanStore.IsArmor(tally.Blocks[(Definition)k.Key]), Project = true,
        }).ToList();
        var total = lines.Sum(l => l.Count);
        PluginLog.Info($"Blueprint '{name}': {total} blocks in {lines.Count} kinds on {tally.Grids} grid(s)"
                       + (tally.Unknown > 0 ? $", {tally.Unknown} entries without a definition skipped" : "")
                       + (expected > 0 && expected != total ? $" (the blueprint says {expected} blocks)" : "")
                       + ": " + string.Join(", ", lines.OrderByDescending(l => l.Count).Take(12).Select(l => $"{l.Count} x {l.Name}")));
        return lines;
    }

    private static CubeBlockDefinition Cube(Definition definition)
    {
        if (definition == null) return null;
        if (definition is CubeBlockDefinition block) return block;
        try
        {
            if (Value(definition, "Definitions") is IEnumerable parts)
                foreach (var part in parts)
                    if (part is CubeBlockDefinition cube) return cube;
        }
        catch (Exception) { /* not a composite */ }
        return null;
    }

    /// <summary>Items of a collection; KeyValuePair items give their Value. Never throws (some game readers do).</summary>
    private static List<object> Items(IEnumerable items)
    {
        var result = new List<object>();
        if (items == null) return result;
        try
        {
            foreach (var item in items)
            {
                if (item != null && item.GetType().Name.StartsWith("KeyValuePair"))
                    result.Add(item.GetType().GetProperty("Value")?.GetValue(item));
                else result.Add(item);
            }
        }
        catch (Exception e) { PluginLog.Warn("Blueprint: a list could not be read to the end: " + e.GetType().Name); }
        return result;
    }

    private static object Value(object target, string member)
    {
        if (target == null) return null;
        try { return Reflect.Get(Reflect.Member(target.GetType(), member), target); }
        catch (Exception) { return null; }
    }
}
