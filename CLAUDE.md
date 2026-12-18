# CLAUDE.md — fishing-game

A multiplayer social fishing game in the spirit of WEBFISHING, built to be its modern successor.
Engine: **Godot 4.8 (.NET build)**. Language: **C# only**.

---

## Hard rules

1. **C# only.** Never create `.gd` files or GDScript snippets, even for "quick" tool scripts, autoloads or editor plugins. If an addon ships GDScript, use it as is. Do not port it or add to it in GDScript.
2. **Target Godot 4.8 / .NET 10 / C# 14.** Godot 4.8 needs the .NET 10 SDK at minimum. Do not lower the `TargetFramework` below `net10.0`. Do not suggest Visual Studio 2022, because .NET 10 needs VS 2026, Rider, or VS Code with C# Dev Kit.
3. **Your Godot knowledge may predate 4.8.** If you are unsure whether an API exists or was renamed, check the 4.8 docs (`https://docs.godotengine.org/en/4.8/`) or the 4.7→4.8 migration guide. Do not guess. Do not use Godot 3 APIs or names (`KinematicBody`, `Spatial`, `yield`, `export` keyword, `connect("signal", obj, "method")`, etc.).
4. **Never edit `.godot/`.** It is generated cache and is gitignored. If C# builds go strange, delete `.godot/mono/` and rebuild.
5. **Ask before** changing `project.godot` settings, the renderer, the physics engine, the `.csproj` target or any experimental feature.

---

## Current project configuration (from `project.godot`)

| Setting | Value | Notes |
|---|---|---|
| Renderer | `mobile` (Forward Mobile) | Chosen on purpose: stylized, low-poly look that runs on low-end machines. Some Forward+ features (SDFGI, volumetric fog, some screen-space effects) are unavailable or limited. Check before you use a rendering feature. |
| Windows driver | `d3d12` | |
| 3D physics | Jolt Physics | Write physics code for Jolt. Avoid relying on old GodotPhysics quirks. |
| Multi-bounce AO | enabled | A new 4.8 default. |
| Stretch | `canvas_items` / `expand` | UI must handle any aspect ratio. Use anchors and containers, not fixed pixel positions. |
| Focus strategy | Balloon (`gui/common/auto_focus_strategy=1`) | A new 4.8 default. Gamepad UI navigation depends on it. |
| Assembly name | `fishing-game` | The C# root namespace should be `FishingGame`. |

There is no `.csproj`/`.sln` yet. Godot makes them when the first C# script is created (or through **Project → Tools → C# → Create C# solution**). When they appear, commit them and apply the `.csproj` settings below.

### Recommended `.csproj` additions

```xml
<PropertyGroup>
  <TargetFramework>net10.0</TargetFramework>
  <LangVersion>14.0</LangVersion>
  <Nullable>enable</Nullable>
  <RootNamespace>FishingGame</RootNamespace>
  <EnableDynamicLoading>true</EnableDynamicLoading>
  <TreatWarningsAsErrors>false</TreatWarningsAsErrors>
</PropertyGroup>
```

Keep the `Sdk="Godot.NET.Sdk/4.8.x"` version that Godot writes. Do not change it by hand unless the engine is upgraded.

---

## Building, running, checking

```powershell
dotnet build                      # compile C#; run after every code change
dotnet format --verify-no-changes # style check (uses .editorconfig)
& $env:GODOT --headless --build-solutions --quit   # build via Godot (regenerates bindings)
& $env:GODOT --path . --headless --quit            # smoke test: project loads with no errors
& $env:GODOT --path .                              # run the game
```

`$env:GODOT` should point to the **.NET (mono)** Godot 4.8 executable. If it is unset, ask the user for the path. Do not search the disk for it.

- **Rebuild after adding or changing `[Export]` members, `[Signal]` delegates, `[Tool]` or `[GlobalClass]`.** The editor only sees them after a build.
- A change is not done until `dotnet build` passes with no new warnings.
- Hot reload keeps only exported values. Other runtime state is lost, so don't rely on it.

---

## C# + Godot rules (the gotchas that actually bite)

### Classes and files
- Every script class that inherits a Godot type is a **`public partial class`**. The source generators need `partial`.
- **The file name must match the class name** (`FishingRod.cs` → `class FishingRod`). Otherwise Godot reports "Cannot find class". One Godot script class per file.
- Use `[GlobalClass]` for custom `Resource` and `Node` types that should show up in the editor's "create" dialogs and typed exports (fish definitions, bait, loot tables, etc.).
- Godot creates **`.uid` sidecar files** (`Foo.cs.uid`). Commit them. When you move or rename a script, move its `.uid` too, or the scene references break. Prefer to rename and move files in the Godot editor, and tell the user when a move should be done there.

### Names and strings
- `Call`, `CallDeferred`, `Get`, `Set`, `Connect`, `EmitSignal`, `HasMethod` etc. take Godot's **snake_case** names, so `CallDeferred("AddChild")` fails. **Always use the generated constants** instead of strings: `MethodName.Foo`, `PropertyName.Bar`, `SignalName.Baz`. For engine methods, use the class's own constants, e.g. `Node.MethodName.AddChild`.
- Turning a `string` into a `StringName`/`NodePath` costs time on every call. For names used in hot paths (input actions, animation names, groups), cache them in `static readonly StringName` fields.

### Signals
- Declare signals as `[Signal] public delegate void FishCaughtEventHandler(FishData fish);`. The name **must end in `EventHandler`**, and the event is `FishCaught`.
- Subscribe with `+=` / `-=`. Emit with `EmitSignal(SignalName.FishCaught, fish)`. Never `.Invoke()` a Godot signal event.
- Signal arguments must be Variant-compatible. Custom payload classes must inherit `GodotObject` (or a `Resource`/`RefCounted`).
- **Auto-disconnect does not work for lambdas that capture variables, or for custom C# signals.** For these, keep the delegate in a field and `-=` it in `_ExitTree()`. Otherwise you get `ObjectDisposedException` on freed nodes. Use `Connect(..., (uint)ConnectFlags.OneShot)` only when you need connect flags.

### Exports
- Only Variant-compatible types can be exported. Prefer **exporting typed node references** (`[Export] private Camera3D _camera = null!;`) over `NodePath` strings or long `GetNode` paths.
- Exported `string`, arrays and `Godot.Collections.*` default to `null` unless you set a starting value.
- Group inspector fields with `[ExportGroup]` / `[ExportSubgroup]`. Avoid `[ExportCategory]`, which breaks the usual inheritance order.
- `[Tool]` scripts that change exported values must call `NotifyPropertyListChanged()`. `[ExportToolButton]` needs `[Tool]`.

### Structs and math
- `Vector3`, `Transform3D`, `Basis` etc. are structs, so `Position.X = 1f` will not compile (CS1612). Use `Position = Position with { X = 1f };` or copy, change, and assign back.
- `_Process(double delta)` / `_PhysicsProcess(double delta)` pass a `double`. Cast to `float` once at the top if needed.
- Use `Mathf`, not `System.Math`, for Godot types.

### Performance
- Each property access on a Godot object crosses native interop. **Read a property into a local once, work on the local, assign it back once.**
- Avoid allocations in `_Process`/`_PhysicsProcess`: no LINQ, no `new` collections, no string building, no boxing to `Variant`. Pool fish, splash effects and floating text.
- Use `System.Collections.Generic` inside game logic. Use `Godot.Collections.Array/Dictionary` only at engine boundaries (exports, signals, serialization), because each access to them crosses interop.
- Turn off `_Process` (`SetProcess(false)`) on nodes that are idle.
- For raycasts and shape queries, prefer the **4.8 typed, non-allocating query result classes** (for example `PhysicsIntersectRayResult3D`) over the old Dictionary-returning APIs when they are available in the C# API. Check the 4.8 API reference first.

### Lifetime and async
- Use `QueueFree()`, not `Free()`, unless you are sure nothing else touches the node this frame. Check freed references with `GodotObject.IsInstanceValid(obj)`.
- `await ToSignal(source, SignalName.X)` is the standard way to wait. Use `async void` only for top-level signal handlers. Elsewhere return `Task`. After every `await`, check `IsInstanceValid(this)`.
- Release native resources you own (`Image`, `RefCounted` you made by hand) with `using` / `Dispose()` when it matters.

---

## Godot 4.8 specifics to keep in mind

- **Alt+Enter fullscreen is built in** (`ui_toggle_fullscreen`). Do not write a custom fullscreen toggle. It can be turned off with `display/window/size/enable_toggle_fullscreen_shortcut`.
- **Gamepad gyro auto-calibration is on by default.** Turn it off per device only if a motion-control feature needs it.
- `Node3D._EnterWorld`/`_ExitWorld` were removed. Use `_Notification` with `NotificationEnterWorld`/`NotificationExitWorld`.
- `ClassDB.CanInstantiate` no longer resolves global class names. Use `ProjectSettings.GetGlobalClassList()`.
- **Trail3D** is new and built in. Use it for cast arcs, lure streaks and swimming-fish wakes instead of hand-made trail meshes.
- `Label`/`RichTextLabel` can size text to fit (`auto_font_size`, min/max font size). Use this for chat bubbles, name tags and fish names.
- UI **theme sound items** can play sounds on common UI events. Use them for button clicks instead of wiring sounds to each button.
- **Experimental, so ask before you use them:** texture streaming and symbol rename.
- **Platform limits:** C# projects **cannot export to Web**. Android/iOS C# support is still experimental. The main target is desktop (Windows/Linux/macOS through Steam).

---

## Architecture conventions

### Folder layout (create as needed)
```
res://
  scenes/        # .tscn grouped by feature: world/, player/, fishing/, ui/, props/
  scripts/       # .cs, same feature folders as scenes; namespaces follow folders
  resources/     # .tres data: fish/, bait/, rods/, cosmetics/, loot_tables/
  assets/        # art/audio sources: models/, textures/, audio/, fonts/, shaders/
  addons/        # third-party plugins (don't modify)
  tests/         # C# tests
```
Namespaces: `FishingGame.<Feature>` (e.g. `FishingGame.Fishing`, `FishingGame.Net`, `FishingGame.UI`).

### Patterns
- **Composition over inheritance.** Small, focused nodes (`Hookable`, `Interactable`, `Inventory`) that are put together in scenes. Deep class hierarchies are a smell.
- **Data lives in Resources.** Fish species, rarity, weight/size curves, biomes and bait are `[GlobalClass]` Resources edited in the inspector, not hard-coded tables.
- **Signals go up, calls go down.** Parents call methods on children. Children emit signals. Siblings talk through their parent or an event bus. They never reach across the tree with long `GetNode` paths.
- **Autoloads (singletons)** only for truly global services: `GameState`, `NetworkManager`, `SaveSystem`, `AudioManager`, `EventBus`. Keep them thin.
- Use `%UniqueName` nodes or exported references for scene-internal lookups. Cache them in `_Ready()`, never in `_Process`.
- Input goes through **Input Map actions**, never raw keycodes, so remapping and gamepad support work.
- Keep game rules (catch chance, minigame scoring, economy) in **plain C# classes with no Godot dependency** where you can, so you can unit test them without the engine.

### Multiplayer (core to the game)
- Lobby-based online play, like WEBFISHING. Design for **server/host authority**. Clients send intents (cast, reel, emote, chat), and the host checks them and replicates the results. Never trust client-reported catches or currency.
- Keep the transport **behind an interface** (`INetworkTransport`) so ENet (local/dev) and Steam can be swapped.
- **The Steam integration choice is still open. Ask before adding one.** C# options include the GodotSteam GDExtension with its C# bindings, Steamworks.NET, or Facepunch.Steamworks. Check that it works with Godot 4.8 / .NET 10 before you commit to it.
- Use `MultiplayerSynchronizer`/`MultiplayerSpawner` for replicated state where they fit. Keep RPC payloads small and Variant-compatible.
- Chat and user-generated text: plan for filtering, muting and moderation from the start.

### Scenes and resources
- Prefer building and changing scenes in the editor. Edit `.tscn`/`.tres` text only for small, clear changes (a property value, a script path). Keep `ext_resource` IDs/UIDs valid, and never invent UIDs.
- Save new resources as text (`.tres`/`.tscn`), not binary, so diffs are readable.

---

## Code style

Follows the official Godot C# style guide:
- PascalCase for types, methods, properties, constants, events. `_camelCase` private fields. camelCase locals/params. `I` prefix for interfaces.
- Two-letter acronyms are uppercase (`UI`), and `Id` is not an acronym.
- Allman braces, 4-space indent, LF line endings, UTF-8 without BOM, newline at end of file.
- Always write explicit access modifiers. Properties instead of non-private fields (except `[Export]` fields).
- Use `var` only when the type is obvious from the right-hand side.
- Aim for lines under about 100 characters.
- Turn on nullable reference types. Mark editor-assigned exports `= null!` and check them in `_Ready()` with a clear `GD.PushError`.
- Use `GD.Print`/`GD.PushWarning`/`GD.PushError` for logging, not `Console.WriteLine`.

---

## Testing

- Pure-logic classes: standard .NET unit tests (xUnit/NUnit) in a separate test project.
- Engine-dependent tests: **gdUnit4Net** (`gdUnit4.api` + `gdUnit4.test.adapter`). Check that the version supports Godot 4.8 / .NET 10 before you install it.
- Every bug fix to game rules should come with a test when it can.

---

## Working agreement

- Make small, focused changes. Build after each one. Say what to check in the editor, because you can't see the running game.
- When something needs editor work (assigning exports, setting up a scene, import settings), give the user short steps instead of trying to fake it in text files.
- If a task would add a dependency (NuGet package or addon), name it, its license, and why, and wait for approval.
