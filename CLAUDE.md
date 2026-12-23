# Escapade

Dual-pane WinForms file manager (.NET 10, Windows only). `Plan.md` has the design and roadmap.

## Build and test

Escapade is often running while it's being worked on, which locks `bin/.../Escapade.exe` and fails a
normal build with MSB3021/MSB3027. Don't close it; build and test into a folder outside the repo:

    dotnet test tests/Escapade.Tests --artifacts-path <temp folder>

## Layout

- `src/Escapade/Core`: logic without UI, unit tested. Put new rules here where possible.
- `src/Escapade/UI`: forms and controls. `MainForm` owns workspaces, commands and the palette;
  `FilePane` is one pane (tabs, list, context menus); `TabStrip` only draws tabs and raises events.
- All git runs through `Core/GitRunner.cs`; the commands using it are in `UI/MainForm.Git.cs`. Tests use real
  repos made with `TempRepo`.
- Commands are declared in `Core/Commands.cs` and wired up in `MainForm.BuildCommands`.

## Gotchas

- `PaneTabs` is never empty: `Remove` and `Close` return null for the last tab. Use `Extract` to move
  tabs out; it leaves a fallback tab behind.
- The active tab's selection and scroll position live in the list control. Call `CaptureWorkspace` (or
  `CaptureActiveTab`) before changing which tabs a pane has.
- `GitRunner` must keep `--no-optional-locks` (or `git status` can write the index and set off the folder
  watcher) and `core.fsmonitor=false` (or browsing a repo can run a program named in its config). That closes one
  route, not all: a clean filter in the repo's config can still run.
- When files are dropped on a pane, we do the move ourselves and report no effect. Reporting `Move` can make
  the source app delete the originals.
- `ListBox.MouseClick` only fires while the list box has mouse capture, which it loses along with focus.
  Use `MouseUp` if focus can move during the click, as in `CommandPalette`.
