using System;
using System.Collections.Concurrent;
using ClientPlugin.Policy;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks;

namespace ClientPlugin.Game;

/// <summary>
/// What all grids share: the block offered by the G menu and the messages waiting to be shown on the HUD.
/// The build lists belong to the grids (GridPlan.List).
/// </summary>
internal static class PlanStore
{
    /// <summary>The block that was selected in the G menu when Ctrl+N was pressed; the window offers it with Add buttons. Count is unused.</summary>
    public static volatile PlannedEntry Offered;

    /// <summary>Messages for the player; shown by the UI thread as HUD notifications and always logged.</summary>
    public static readonly ConcurrentQueue<string> Messages = new();

    public static bool IsArmor(CubeBlockDefinition block) => block != null && PlanLimits.IsArmor(block.GetType().Name, block.ToString());

    public static void Say(string message)
    {
        // The same message again within a few seconds (a key held or pressed quickly, 2026-11-18 stream: 11 x "select
        // a block first" in 8 s) is shown and logged once.
        lock (SayGate)
        {
            var now = DateTime.Now;
            if (message == lastSaid && now - lastSaidAt < TimeSpan.FromSeconds(4))
            {
                lastSaidAt = now;
                return;
            }
            lastSaid = message;
            lastSaidAt = now;
        }
        PluginLog.Info("HUD: " + message);
        Messages.Enqueue(message);
    }

    private static readonly object SayGate = new();
    private static string lastSaid;
    private static DateTime lastSaidAt;

    /// <summary>First character of a queued message that asks for the game's "success" look and high priority (see HudNotify).</summary>
    public const char ImportantMark = '\u0001';

    /// <summary>A result the player is waiting for (orders done): shown as a success notification with high priority.</summary>
    public static void SayDone(string message)
    {
        PluginLog.Info("HUD (done): " + message);
        Messages.Enqueue(ImportantMark + message);
    }
}
