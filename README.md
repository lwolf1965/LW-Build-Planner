# LW Build Planner

English | [Русский](README.ru.md)

Space Engineers 2 client plugin: pick blocks in the G menu, see the parts they need against your storage, and order those parts from your crafters in one go.

Status: **0.1.1.0**, listed in PluginHub-SE2. Single player only. Works alongside [LW Cargo Manager](https://github.com/lwolf1965/LW-Cargo-Manager), which collects the finished parts into `[Parts]`.

## What it does
- **Pick** a block variant and size in the G menu and press `+` to add it to a build list (Shift / Ctrl for bigger steps).
- **Whole blueprints**: in the terminal's Blueprints tab select a blueprint and press `+`: all its blocks (armor included) go into the list as one blueprint project. The game's Blueprint Details screen gets a Build Planner box: the ore the whole blueprint costs, whether your stock is enough (else the missing ore) and an **Add to Build Planner** button.
- **Every grid has its own planner**: a base and a ship each have their own list, blueprint and orders, and all orders run at the same time, also while you are away. By default (Auto) the planner picks the grid by itself: the ship you sit in, or the grid with the nearest crafter within 1 km. Or select one of the grids within 1 km at the top of the window.
- **Planner window**: build list, parts (need, in storage, on order, missing), problems, running orders.
- **Order all** or **Order missing**: whole blocks only (never half a block): storage covers blocks first, the rest is made smallest block first, and short of ore **Order missing** makes the blocks the ore allows while the others wait. A blueprint short of ore waits as a whole (half a ship would float) unless you press **Order what fits** on its line. Parts are queued in batches on the crafters that are free; a crafter that finishes gets the next batch. Build as many crafters as you can: more crafters make a big build faster. The game's crafters request the sub-parts from smaller crafters themselves.
- **Exact crafting**: a part used inside another ordered part (at any depth: Steel Plate in Heavy-Duty Plate) is made after it, so no crafter eats the parts meant for the blocks; complex parts come first. The Orders box says why a crafter waits ("waits for ore: Iron", "waits for Steel Plate", "next: after Heavy-Duty Plate").
- **Rounds**: a started blueprint's next rounds (**Order what fits**) are made from ore only, so mine, press, mine, press until the ship is done.
- **Saved with the world**: the build lists and running orders of all grids are written at every save and go on after a load; parts lost from crafter queues are made again. Loading an older save opens a dialog: keep the list, or stop the orders and empty it.
- **Checks** before ordering: ore deficit, missing crafter kind, no conveyor link, no storage, not enough cargo space (blocks the order; warning above 80 % of the free capacity). Crafters that are not working (unfinished, damaged, no power) are named in the notes.
- **Follows the orders**: tells you when all crafters of a kind are busy, when an order makes no progress, and when everything is done. Then the ordered blocks leave the build list and the orders are cleared, so a finished build is not ordered twice.
- Block costs and recipes are read from the game every time a world loads, so mods and game updates are picked up.
- **In the game's 13 languages**: window, notifications and problem texts (`ClientPlugin/Policy/TrTable.cs`; corrections welcome).

## How to use it
1. Open the G menu, select a block (group, variant, size) and press `+`. Repeat for every block you want to build.
2. Press **Ctrl+N** to open the planner window, within 1 km of the grid whose crafters should work. The Parts box shows what is missing; problems (ore, crafters, conveyors, cargo space) are listed before you order.
3. Press **Order missing** (only what you do not have) or **Order all** (everything again). For a blueprint short of ore press **Order what fits (N)** on its heading; after mining press it again.
4. Blocks leave the list as soon as all their parts are handed to crafters. Watch the Orders box; when the last part arrives you get a green notification.

Manual: [Docs/UserManual.md](Docs/UserManual.md) ([русский](Docs/UserManual.ru.md)). Changes: [CHANGELOG.md](CHANGELOG.md).

## Keys
| Key | Action |
|---|---|
| `+` (also numpad `+`) | add the selected block; Shift, Ctrl and Alt for bigger steps |
| Ctrl+N | open the planner window (anywhere in a world) |

Both keys, the step sizes and the order options can be changed in the settings (Pulsar's config button, or **Settings** in the planner window).

Everything else (remove, clear, order) is a button in the window, so no stray key press takes blocks off the list or starts crafters.

## Install
**Players:** the plugin is listed in the PluginHub: open the plugin list in Pulsar, enable **LW Build Planner** and restart the game.

**Development build:**
1. Copy `Directory.Build.props.user.example` to `Directory.Build.props.user`, set `Game2` (folder with `SpaceEngineers2.exe`) and `Pulsar` (for example `$(APPDATA)\Pulsar`).
2. `dotnet build`: the DLL is copied to `<Pulsar>\Modern\Local`.
3. Start the game through Pulsar and enable **LwBuildPlanner** in the plugin list.

`dotnet run --project tests` runs the logic checks (must end with `ALL PASSED`).
`dotnet build -c Release` also copies the DLL to `Release\`.

## Known limits
- Parts already inside a crafter cannot be cancelled from the planner yet.
- Ordered blocks leave the list as their parts are handed to crafters (the setting **Keep list when done** keeps them for the next order).
- The build list is saved with the world: written at every game save (also autosave), so after "exit without saving" or a crash it matches the save. Running orders are saved too and go on after a load. The files belong to the newest save; loading an older one opens a dialog.
- **After a plugin update** the lists and running orders saved with an older version may not be carried over. This is normal and only concerns the planner's own data: your world and the parts in storage are not touched. Best let running orders finish before you update. If something is missing afterwards, add the blueprint or blocks again and press **Order missing**: what is already in storage is not made again.
- An order goes to the crafters of one grid: the one selected in the window, or with Auto the ship you sit in, else the grid with the nearest crafter (within 1 km). Every grid has its own list and orders, and all of them run at the same time. Storage on other grids counts when those crafters reach it by conveyor.
- All parts of a blueprint must fit into the free cargo space the crafters reach, otherwise it cannot be ordered, not even in rounds (**Order what fits** looks at the ore only). Before a big blueprint: add containers, keep some space free for ore, save the world.
- What you carry is not counted, only storage on the conveyor network.
- `+` in the G menu is read with a Windows call; Ctrl+N uses the game's own input and works everywhere.

## For contributors
Rules: [CONTRIBUTING.md](CONTRIBUTING.md). `ClientPlugin/Policy` is pure logic (no game types) and is compiled into `tests/`. Everything that touches the world runs on the game thread through `PlannerEngine.Enqueue`.

License: MIT.
