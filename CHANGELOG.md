# Changelog

Version scheme: STAGE.FEATURE.FIX.BUILD (0.1 = game alpha).

## Unreleased
- **Before you update:** let running orders finish. Lists and orders saved with an older version may not be carried over; then add the blueprint or blocks again and press Order missing.
- Which grid: the planner works for the ship you sit in, else for the grid with the nearest crafter within 1 km (before: the grid with the most crafters anywhere in the world, so an order on a ship could go to a base on a planet). None in range: "no grid with crafters found within 1 km". The window's title shows the grid.
- Grid selector at the top of the window: Auto (nearest: the ship's name), or one of your grids within 1 km with its distance and number of crafters, for example the big ship when a small one with a few crafters is parked on it. The selection also counts for the add key and blueprints, and goes back to Auto (with a message) when that grid is out of reach. It is saved with the world.
- Every message starts with the grid's name, and the Blueprint Details box shows the grid the blueprint goes to ("Goes to: ..."), so you know where blocks and blueprints are added without opening the window.
- Every grid has its own build list, blueprint and orders. All of them run at the same time and are saved with the world (one file per world; the files of 0.1.1.0 are still read).
- After a load, orders go back to the grid they were placed on (found by name and place), not to the one with the most crafters, which could make queued parts twice.
- Progress and "Ore missing" count only the grid with the orders and the grids linked to it by conveyor, not all your grids. A ship that docks with parts aboard is not taken for finished parts.
- A grid that is destroyed takes its list and orders with it (10 seconds after it is gone); other grids keep theirs.
- The Blueprint Details box no longer stops the frame on big blueprints: the blocks are counted on a worker thread, each block kind is named once (not once per block), and member lookups are cached (hub review of PR #42). Part names are looked up once per text type too (the Orders window names parts every few seconds).
- The box's ore lists show at most 8 / 4 / 3 lines and "+N" for the rest (a modded ore list pushed the screenshots down).
- A Workshop blueprint shows its title in the list and the messages ("UNSC INFINITY") instead of its id ("steam_ugc_3442183009"). Lists saved before keep the id until the blueprint is added again.
- Reading a blueprint may take up to 2 minutes (before: 30 seconds, which a ship of about 260,000 blocks nearly reached).
- On a multiplayer client the planner stays off: the keys say "LW Build Planner works in single player only" and the Blueprint Details box is not shown (before, they queued work that never ran).
- In creative mode the Blueprint Details box says "Creative: blocks are free, shown for planning" above the numbers.
- Version.Build.props matches the plugin version.

## 0.1.1.0 (released 2026-11-22, PluginHub-SE2 PR #42)
- **Whole blocks (M3).** An order never starts half a block. "Order missing": storage first covers whole blocks (most complex first), they leave the list at once; the rest is made smallest block first; short of ore, only the whole blocks the ore allows are made and the others wait in the list ("N wait for ore", red) instead of the order being blocked. A block leaves the list as soon as all its parts are handed to crafters; storage always counts as it is (parts taken for welding show up as missing again). Crafters get the parts in the order the blocks need them.
- **A crafter that is removed during an order gives its queued parts back:** they wait again and the other crafters make them (before, the lines were closed and the blocks that had already left the list ended up short). Logged as "Crafter 'X' is gone, its parts wait for the other crafters again". After a load the parts queued before it are one line, so a removed crafter's share cannot be told; the manual says to press Order missing again.
- Internal: the crafter calls and the HUD notification are typed game calls (no reflection for Crafting, TryEnqueueRecipe, the recipe lists and the notification); two non-public calls stay reflection.
- **Orders are saved with the world** (a second file next to the list) and go on after a load: the planner finds its batches in the crafters' queues again and hands out the parts that were still waiting. The blueprint heading shows "(in progress: Order all / Order missing)".
- A part another ordered part is made from, at any depth of its tree (parts -> sub-parts -> components -> ore), waits until that part is finished (Steel Plate for blocks waits for the Heavy-Duty Plate being made; the Assemblers took the blocks' plates from storage).
- Loading an older save of a world (autosave slot, reload after a disaster): a dialog (a few seconds after the world is on screen) says the build list and orders are from a later save: Keep list, or Stop orders and empty list (then add the blueprint again, Order missing). The list file keeps the world's game time of the save.
- A started blueprint's next rounds (Order what fits / Order missing) are made from ore only: storage parts belong to the earlier rounds' blocks. "Started" is saved with the list. After a load, parts saved as queued that no crafter has any more are made again (they were counted as made).
- Orders window: a crafter that is not crafting its line says why: "waits for ore: Iron" (Smelters, Refineries), "waits for Steel Plate" (Assemblers, Fabricators) "output full: free cargo" (cargo full, the crafter stopped) or "earlier jobs first"; parts the planner holds back show as "next", "after Heavy-Duty Plate".
- Ore short for the running orders: when a part shows "no progress" because ore ran out, the HUD says once "Build: running orders need 12,000 more Iron." (the three largest shortages, "+N" for more) instead of the plain "not progressing" text, and a red line under the Orders progress bar says "Ore missing: Iron 12,000" while it lasts. It counts what the stalled parts still need beyond the storage the crafters reach; if the look-up fails the old text stays.
- Blueprint lines have no -, + or X buttons (the blueprint changes only as a whole). The Parts box says "storage and running orders cover every part" when part of it is still on order, instead of "everything is in storage".
- A block leaves the list as soon as its own parts are handed out; parts earlier blocks still wait for stay theirs (blocks no longer wait in line behind a block short of one part).
- Fixed: a crafter counts as finished only when its queue is seen without the part twice in a row (one read once credited 306 Heavy-Duty Plate still being made, and the Steel Plate held for them was eaten); a part any crafter still has queued keeps its inputs held. After a load, parts queued before it stay one line ("queued before the load") until no crafter has them any more, instead of being split evenly over the crafters (that counted some as made too early).
- Fixed: while orders ran, parts already handed out for blocks that had left the list counted as free for new blocks ("Order what fits (27)" with no new iron); new blocks now get only storage the ordered blocks do not need.
- Fixed: while an order ran, the window counted the ore of the ordered blocks twice and showed a false ore deficit.
- **A blueprint short of ore is not ordered** (half a ship would float in space): its heading shows the missing ore; "Order what fits (N)" on its line orders the whole blocks the ore allows with one click, the rest waits. A partly made blueprint is removed only with a second click. HUD: "Blueprint X: every block is made or ordered".
- Whole blueprints: in the terminal's Blueprints tab the add key reads the selected blueprint (every block of every grid, armor included, counted per block kind) and puts it into the build list as the blueprint project — a heading with name, blocks and kinds, its own lines without a line limit, an X to remove it. One blueprint at a time (a new one replaces it; hand-picked lines stay). Same-name blocks get their size ("2.5 m"). Saved with the world (list file version 2; version 1 files are still read).
- Build Planner box in the game's Blueprint Details screen (in the free left column; the game's own buttons are not moved): blocks and kinds, the ore the whole blueprint costs from scratch (one ore per line), whether it can be built from current stock with Order missing (else the missing ore or the first problem), the ore Order all would lack, and an Add to Build Planner button (a second click confirms replacing another blueprint). Reads only until the button is pressed.
- Orders finish by the crafters' own queues: when a crafter no longer has the part's recipe in its queue, its batch counts as made, even when the parts left storage at once (welding while crafting used to leave a false "not progressing" and an order that never finished). Storage arrivals still drive the progress bar.
- Fixed: vanilla armor (e.g. Light Armor Cube) was taken for a working block and got the 50 limit and the small steps; armor is now told by the block definition's path, so it gets the armor limit (1000) and steps.
- The settings dialog (title, sections, labels, tips) is in the game's language, like the planner window. The label column is wider and long labels wrap (Russian, German); whole-number sliders show "50", not "50.00".
- The build list is written when the game saves the world (Save, Save as, autosave, the save when leaving), no longer after every change: after "exit without saving" or a crash the list matches the save the world goes back to. An empty list leaves no file. The manual explains what to do when a block misses a part after a load.
- Notes name the crafters that are not working (e.g. "Assembler 5 m (2), Smelter 2.5 m"), at most four names and "+N" for the rest.
- Less noise: "all crafters busy" is said once per order; the log writes order progress at most every 30 s per part and one line per picked block; batches queued for a part are logged together (first batch, then once a minute, and the last); quick changes of the list ([-] / [+] clicks) give one check, logged in one line (the full check with stock and cargo is logged for Check, the window opening and every order).
- The same HUD message is shown once when it repeats within 4 s (e.g. the add key pressed quickly with nothing selected).
- Planner window: when Order all is blocked, the Problems box also says whether Order missing would work (green) or is blocked too (red).
- Settings dialog (Pulsar's config button, or Settings in the planner window), saved in Config.xml in the plugin's data folder; built with the settings system of the client plugin template (CometWorks/client2-plugin-template, MIT):
  - Orders: keep the list when all orders are done (order the same build again), confirm Empty list / Stop orders with a second click, batch size, cargo warning %, "no progress" time.
  - Keys: add block (default +) and open planner (default Ctrl+N) can be changed.
  - Steps: Shift, Ctrl and the new Alt step sizes and the most blocks per line, for working blocks and for armor.
- The planner's logic reads the settings as plain values (Policy/PlannerSettings.cs, kept in range, tested); the defaults are the old behaviour.

## 0.1.0.1 (first test build, listed in PluginHub-SE2)
First test build.
- Hub review fixes (PR #41): HUD notifications show on time also while no terminal is open (they waited for the next G menu); the game's text lookups no longer take a lock until the first planner message; Pulsar's data folder is no longer created at start; SECURITY.md, CONTRIBUTING.md and the pull request template describe what the plugin really does (the per-world list file, the keys it reads); the built DLL is no longer kept in the repository (builds go to GitHub releases); the manual explains the one case where the game merges a planner batch into a part you queued by hand.
- Pick blocks in the G menu with `+` (Shift and Ctrl for bigger steps); limits per list line: armor 1000, other blocks 50.
- Planner window (Ctrl+N anywhere in a world, or the plugin's config button in Pulsar): build list, parts table, problems, orders. In the G menu only `+` and Ctrl+N are keys (Ctrl+B is the game's blueprint key); in the window every change is a button (no `-`, Home or End keys).
- Order all / Order missing; parts are queued only on free crafters and spread evenly; all crafter kinds (Smelter, Refinery, Assembler, Fabricator, Gearforge).
- Only top-level parts are queued; the game's crafters request sub-parts themselves.
- Checks: ore deficit, missing crafter kind, conveyor links (ported from LW Cargo Manager), storage.
- Notifications start with "Build:"; block names without the size; window buttons wrap onto a second row and the window shrinks to fit smaller screens.
- Order all / Order missing react to a single click (no button is switched off inside its own click any more); Check is off for an empty list; the Orders box button says "Remove orders" once all orders are finished.
- Buttons: the bottom row is Check / Order all / Order missing / Empty list; "Stop waiting" and "Clear orders" became one "Stop orders" button inside the Orders box. Button clicks are logged.
- No double orders from a quick second click: after an order click the order buttons wait for the answer; Order all always answers a click (a fresh check, then a notification when a problem is left or orders are still running); the window answers within 0.25 s; buttons with nothing to do are off.
- Ordering no longer empties the build list: it stays while the orders run, so it is still there after a restart. When all orders are done, the ordered blocks leave the list and the orders are removed (blocks added after the last order stay); "Stop orders" keeps the list.
- The build list is kept per world across save and restart (one small file per world in the plugin's own folder under the game's data folder); orders are not kept.
- Order tracking by parts arriving in stock; "no progress" after 60 s; HUD notifications.
- Texts in the game's 13 languages (en, cs, de, es, fr, it, pl, pt-BR, ru, sk, tr, uk, zh-CN), following the game's language (also when it is switched in a running game); HUD messages no longer cause a "LOCALIZATION WARNING" in the game log.
- `[NoMake]` in a crafter's name keeps the planner away from it; `[Make Ammo]` Gearforges are left to LW Cargo Manager.
- Every build list line has [-] count [+] [X] buttons (Shift and Ctrl for bigger steps); a line at 0 disappears. Order all stays off while the check finds an error.
- Cargo space check: the new parts must fit into the free capacity (by mass) of the storage the crafters reach, otherwise Order all is blocked.
- "All ordered parts are done" is shown as a high-priority success notification (green, with the game's notification sound).
- Orders show progress: per part made / ordered with a progress bar, a status (crafting, queued, waiting for a free crafter, done, no progress, stopped), what each crafter still has, oldest order first, and a clock. Finished orders clear themselves (Empty list also clears lines that can no longer run; running orders are not touched by it).
- Parts waiting for a crafter are handed out oldest order first, in batches (up to 10 crafts per crafter): every free crafter gets a batch and a crafter that becomes free gets the next one, so more crafters make a big build faster.
- Arrivals are credited to crafters that stopped working first; a crafter that holds a batch but waits for sub-parts is not given more; one that is idle for 30 s with a lost batch is given a new one.
- The storage limiter and the batch dispatch are pure code with tests (error / warning / no alert thresholds, incoming orders, unit scale, even spread, oldest part first).
- A new world session resets the build list, the check and the orders (nothing of the old world stays in memory).
- Window buttons do not fail on systems without the Windows key API (keys are Windows only; the window works everywhere).
- The window is made of boxes with short explanations and keeps its scroll position while it updates.
- README and user manual also in Russian (README.ru.md, Docs/UserManual.ru.md); manual has install and quick start sections.
- Compact window: smaller fonts and buttons, shorter box hints and tooltips, so it fits 1080p screens; the parts box shows only a short "nothing missing" line when everything is in storage.
- Smaller [-] [+] [X] buttons in the build list (the game's button style had a minimum size that made them big); "All orders finished (N made)" instead of "All 1 parts finished".

Known problem: order tracking counts parts arriving in stock, so with a mod that makes crafters output more than the recipe (seen with a "4x faster" crafter mod) "all ordered parts are done" comes too early.
