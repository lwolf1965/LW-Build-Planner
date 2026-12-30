using Keen.VRage.Input;
using Keen.VRage.Core.Input;
using Keen.VRage.Core.Game.Components;
using Keen.Game2.Client.UI.InGame;
using System;
using Keen.Game2.Client.GameSystems.PlayerControl;
using Keen.Game2.Simulation.WorldObjects.CubeGrids;
using Keen.VRage.Core.Game.Data;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.DCS.Components;
using Keen.VRage.Library.Mathematics;

namespace ClientPlugin.Game;

/// <summary>
/// Where the local player is: what they control right now (their character, or the seat they sit in) and, when seated,
/// the ship. Read from the client's session in its own update; the game thread's choice of a grid uses the last value.
/// </summary>
internal sealed class PlayerPlace
{
    public Vector3D Position;
    /// <summary>The ship the player sits in: name and place (the client's grid is another object than the server's). Null on foot.</summary>
    public string ShipName;
    public Vector3D ShipPosition;

    /// <summary>The newest value, or null (no world, player dead).</summary>
    public static volatile PlayerPlace Last;
    private static bool warned;

    /// <summary>Session.Update postfix; does nothing for the server's session.</summary>
    public static void OnSessionUpdate(Session session)
    {
        try
        {
            var players = session.TryGet<ClientPlayersSessionComponent>();
            if (players == null) return;
            var body = players.LocalPlayerController?.GetTopControllable()?.Entity;
            if (body == null)
            {
                Last = null;
                return;
            }
            var place = new PlayerPlace { Position = body.Data.GetWorldTransform().Position };
            var root = body.GetTopLevelParent();
            var ship = root?.TryGet<CubeGridComponent>();
            if (ship != null)
            {
                place.ShipName = GridPlans.NameOf(ship);
                place.ShipPosition = root.Data.GetWorldTransform().Position;
            }
            Last = place;
        }
        catch (Exception e)
        {
            Last = null;
            if (warned) return;
            warned = true;
            PluginLog.Warn("Player position not available, no grid can be chosen: " + e);
        }
    }
}
