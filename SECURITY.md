# Security Policy

## Supported versions

Only the latest version is supported. See the [changelog](CHANGELOG.md).

## What the plugin does and does not do

- It runs inside the game as a Pulsar plugin, compiled from this source on your machine.
- It makes **no network connections**, starts no programs and loads no other code.
- It writes **two kinds of files**:
  - the build lists and running orders of each world's grids, one small text file per world in the game's data folder
    (usually `%AppData%\SpaceEngineers2\LwBuildPlanner\Worlds\<world>.txt`). The file name is made from the world's
    save name with only letters, digits, `-` and `_`, so it cannot leave that folder. It is written when the game
    saves the world, and removed at a save when nothing is listed or ordered. Version 0.1.1.0 kept the orders in a
    second file next to it (`<world>.orders.txt`): it is read, and removed at the next save (the plugin deletes no
    other file);
  - its settings, `Config.xml` in the plugin's own Pulsar data folder.

  Its messages go to the game log.
- It reads your blueprints (block lists) only when you open one in the game's blueprint screen or press the add key
  in the Blueprints tab. It never changes or places a blueprint.
- It asks Windows for the state of its own keys (the add key, default `+` on the main keyboard and the numpad, the
  open key, default Ctrl+N, and Shift, Ctrl, Alt; both keys can be changed in the settings), only while a terminal
  screen (which also hosts the G menu) is open and the game window is in front. It does not record or store key
  presses. The open key anywhere in a world comes from the game's own input.
- It only changes the world on your own crafters, on the in-process game server (single player), by queueing
  recipes the same way the game's production screen does.

A change that breaks any of these points is a security problem. Please report it.

## Reporting a vulnerability

Please do **not** open a public issue for a security problem.

Use GitHub's private reporting: the **Security** tab of this repository, then **Report a vulnerability**.
Include the plugin version, what you found, and how to reproduce it.

This is a hobby project with one maintainer. Expect a first answer within about a week.
