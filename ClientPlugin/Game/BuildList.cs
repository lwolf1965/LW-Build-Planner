using System;
using System.Collections.Generic;
using System.Linq;
using ClientPlugin.Policy;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks;
using Keen.VRage.Library.Definitions;

namespace ClientPlugin.Game;

/// <summary>One line of the build list: a block variant as picked in the G menu.</summary>
internal sealed class PlannedEntry
{
    /// <summary>The G menu tile this line came from; the key the window's +/- buttons change it by.</summary>
    public object Key;
    /// <summary>Name as the G menu shows it (variant, e.g. "Mk3 200").</summary>
    public string Name;
    /// <summary>The cost comes from here (CubeBlockDefinition.Items).</summary>
    public CubeBlockDefinition Block;
    public int Count;
    /// <summary>Armor goes by the hundred (limit 1000 per line), working blocks by the handful (limit 50).</summary>
    public bool Armor;
    /// <summary>The line belongs to the blueprint project (key: ProjectKey; no line limit).</summary>
    public bool Project;

    public PlannedEntry With(int count) => new() { Key = Key, Name = Name, Block = Block, Count = count, Armor = Armor, Project = Project };
}

/// <summary>
/// Key of a blueprint project line: the block's composite definition, wrapped so a project line never merges with a
/// hand-picked line of the same block (the two stay separate lines).
/// </summary>
internal sealed class ProjectKey
{
    public readonly Definition Composite;
    public ProjectKey(Definition composite) => Composite = composite;
    public override string ToString() => "project " + Composite;
}

/// <summary>
/// The build list of one grid (GridPlan.List).
/// Filled from the UI thread (G menu keys, the window's +/- buttons), read on the game thread (order): guarded by a lock.
/// Lines are kept per picked variant (the G menu tile's definition), because several variants can share one cost.
/// A line that reaches 0 leaves the list. entries are never changed in place: every change stores a new entry, so a
/// snapshot taken for the screen stays consistent.
/// Saved per world by PlanSave when the game saves the world (see there).
/// </summary>
internal sealed class BuildList
{
    private readonly object gate = new();
    private readonly Dictionary<object, PlannedEntry> entries = new(ReferenceEqualityComparer.Instance);

    /// <summary>Name of the blueprint project in the list (one at a time), null when there is none.</summary>
    public string ProjectName { get; private set; }

    /// <summary>
    /// Part of the blueprint was ordered or made already: removing it then needs a second click (Lone 2026-11-19), even
    /// with "Confirm clearing" off; its next rounds are made from ore only, storage parts belong to the earlier rounds
    /// (Lone 2026-11-20). Saved with the list.
    /// </summary>
    public volatile bool ProjectStarted;

    /// <summary>Inside the lock: a new blueprint, or none: its choices start over.</summary>
    private void NewProject()
    {
        ProjectStarted = false;
    }

    /// <summary>
    /// A blueprint was read: its lines replace the project lines in the list (only one blueprint at a time); hand-picked
    /// lines stay. Returns the name of the project it replaced, or null.
    /// </summary>
    public string SetProject(string name, IReadOnlyCollection<PlannedEntry> lines)
    {
        string previous;
        lock (gate)
        {
            previous = ProjectName;
            foreach (var key in entries.Where(p => p.Value.Project).Select(p => p.Key).ToList()) entries.Remove(key);
            foreach (var line in lines) entries[line.Key] = line;
            ProjectName = lines.Count > 0 ? name : null;
            NewProject();
        }
        return previous;
    }

    /// <summary>Takes the blueprint project and all its lines out of the list.</summary>
    public void RemoveProject()
    {
        lock (gate)
        {
            foreach (var key in entries.Where(p => p.Value.Project).Select(p => p.Key).ToList()) entries.Remove(key);
            ProjectName = null;
            NewProject();
        }
    }

    /// <summary>The project's name read back from the world's file (PlanSave).</summary>
    public void RestoreProject(string name)
    {
        lock (gate) ProjectName = entries.Values.Any(e => e.Project) ? name : null;
    }

    /// <summary>Inside the lock: a project with no lines left is over.</summary>
    private void ForgetEmptyProject()
    {
        if (ProjectName != null && !entries.Values.Any(e => e.Project))
        {
            ProjectName = null;
            NewProject();
        }
    }

    /// <summary>Adds blocks of the offered block, kept within the line's limit. Returns how many were really added.</summary>
    public int AddOffered(PlannedEntry offered, int count)
    {
        int added;
        lock (gate)
        {
            var before = entries.TryGetValue(offered.Key, out var entry) ? entry.Count : 0;
            var after = PlanLimits.Apply(before, count, offered.Armor);
            if (after != before)
                entries[offered.Key] = new PlannedEntry { Key = offered.Key, Name = offered.Name, Block = offered.Block, Count = after, Armor = offered.Armor };
            added = after - before;
        }
        return added;
    }

    /// <summary>A line read back from the world's file (PlanSave); not written again.</summary>
    public void Restore(PlannedEntry entry)
    {
        lock (gate) entries[entry.Key] = entry;
    }

    /// <summary>Adds (or with a negative count removes) blocks; returns the new count of that line.</summary>
    public int Add(object variantKey, string name, CubeBlockDefinition block, int count)
    {
        int now;
        lock (gate)
        {
            entries.TryGetValue(variantKey, out var entry);
            now = Math.Max(0, (entry?.Count ?? 0) + count);
            if (now == 0) entries.Remove(variantKey);
            else entries[variantKey] = new PlannedEntry { Key = variantKey, Name = name, Block = block, Count = now, Armor = PlanStore.IsArmor(block) };
        }
        return now;
    }

    /// <summary>
    /// The window's +/- buttons: changes a line by delta blocks, kept between 0 and the line's limit; at 0 the line is
    /// removed. Returns the new count (0 for a line that is not in the list any more).
    /// </summary>
    public int Change(object variantKey, int delta)
    {
        int now;
        lock (gate)
        {
            if (!entries.TryGetValue(variantKey, out var entry)) return 0;
            // Project lines come from the blueprint: no line limit (the blueprint may need 2000 armor blocks).
            now = entry.Project ? Math.Max(0, entry.Count + delta) : PlanLimits.Apply(entry.Count, delta, entry.Armor);
            if (now == 0) entries.Remove(variantKey);
            else entries[variantKey] = entry.With(now);
            ForgetEmptyProject();
        }
        return now;
    }

    /// <summary>Takes a whole line out of the list.</summary>
    public void Remove(object variantKey)
    {
        lock (gate)
        {
            entries.Remove(variantKey);
            ForgetEmptyProject();
        }
    }

    public int CountOf(object variantKey)
    {
        lock (gate) return entries.TryGetValue(variantKey, out var entry) ? entry.Count : 0;
    }

    /// <summary>Empties the list (Clear list button, or a world change). The file follows at the next world save.</summary>
    public void Clear()
    {
        lock (gate)
        {
            entries.Clear();
            ProjectName = null;
            NewProject();
        }
    }

    /// <summary>
    /// M3: blocks whose parts are all handed out (or were in storage already) leave their line. Returns how many were
    /// taken (fewer when the player lowered the line meanwhile) and, when this took the blueprint's last block, its name.
    /// </summary>
    public (int Taken, string FinishedProject) TakeBlocks(object key, int count)
    {
        lock (gate)
        {
            if (count <= 0 || !entries.TryGetValue(key, out var entry)) return (0, null);
            var take = Math.Min(count, entry.Count);
            if (take == entry.Count) entries.Remove(key);
            else entries[key] = entry.With(entry.Count - take);
            var project = ProjectName;
            if (entry.Project) ProjectStarted = true;
            ForgetEmptyProject();
            return (take, entry.Project && project != null && ProjectName == null ? project : null);
        }
    }

    /// <summary>Number of lines.</summary>
    public int Count
    {
        get { lock (gate) return entries.Count; }
    }

    public List<PlannedEntry> Snapshot()
    {
        lock (gate) return entries.Values.ToList();
    }
}
