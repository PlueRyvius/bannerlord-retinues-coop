# Bannerlord Coop support on Retinues 2.0: port plan

Retinues is bolaft's mod. This branch (`coop-2.0`, from `upstream/unstable` at v2.0.0.16) ports the Bannerlord Coop
support from the PlueRyvius fork of the 1.x line (`upstream-coop`, on v1.5.14.35) onto the 2.0 rewrite, so it can
later be offered to bolaft as a PR against `unstable`. This file is a working plan; it leaves the branch before any
upstream PR.

## The 1.x design, in one paragraph

Each clan and kingdom owns its troops. The Coop server owns every troop and runs all of Retinues' campaign logic. A
player's game changes nothing itself: its editor relays each edit to the server, which runs it as that player
(`Player.ActAs(hero)`) after checking the player may edit that faction, then sends the faction's troops back as a
snapshot. Coop-specific networking lives in a separate assembly, `Retinues.Coop.dll`, that references Coop and is
loaded by hand only when Coop is in the game. Off in co-op: doctrines and feats, the global editor, timed edits and
import/export.

## Where 2.0 keeps things

| Concern | 1.x | 2.0 |
|---|---|---|
| Troop ownership | `WFaction` with troop fields; only `Player.Clan` / `Player.Kingdom` were kept | Custom roots, retinues, militia, caravan and villager troops are `MAttribute`s on **every** `WClan` / `WKingdom` (`Domain/Factions/Base/BaseMapFaction.cs`). |
| Saving | `FactionBehavior` with one `FactionSaveData` per slot | `Framework/Model/Persistence/MPersistenceBehavior` saves the attributes of **all** wrappers (clans, kingdoms, characters, items) as one gzip XML blob. |
| Old saves | n/a | `Migration/` reads 1.x partitions through read-only shims (`Shims/FactionBehavior.cs` and others) and `LegacyMigrationCoordinator` rebuilds 2.0 state. Only the 1.x keys `Retinues_ClanTroops` / `Retinues_KingdomTroops` are read, and they are wired to `Clan.PlayerClan`. |
| "The player" | `Player` (static) on `Hero.MainHero` | Same: `Domain/Player.cs`, about 170 call sites. |
| Editor edits | Manager methods (`EquipmentManager`, `SkillManager`...) | Named `ControllerAction<TArg>` instances on controllers (`Editor/MVC/**/Controllers`), about 55 of them, all run through `ControllerAction.Execute`. Conditions in `.AddCondition(...)` check limits and costs against `EditorState`. |
| Daily ticks and events | Each behaviour subscribes itself | `Framework/Behaviors/BaseCampaignBehavior` wires every event and calls the handlers through one `SafeInvoke`. |
| Troop creation (first fief, kingdom) | `TroopBuilder` | `Behaviors/Troops/TroopUnlockerBehavior*` clones culture trees for `Player.Clan` / `Player.Kingdom`. |
| Retinues | `AutoJoinBehavior` | `Behaviors/Retinues/RetinuesBehavior*` for the player, plus **`AIClanRetinuesBehavior`**, which gives every clan except `Clan.PlayerClan` AI retinues. |
| Recruitment | Volunteer swap patches | `Domain/Settlements/Wrappers/WSettlement.Troops.cs` picks roots from `Player.Clan` / `Player.Kingdom`; `Behaviors/Volunteers`, `Behaviors/Troops/TroopSwapBehavior`. |
| Unlocks and stocks | `UnlocksBehavior` (global) | `MAttribute`s on `WItem` (`Domain/Equipments/Wrappers/WItem.Unlocks.cs`), plus `Behaviors/Unlocks`. Still global. |
| Settings | MCM | In-editor settings (`Settings/ConfigurationManager`). No MCM dependency, so the 1.x "no MCM on the dedicated server" problem goes away. |
| Troop stubs | 5000 in the fork, 1000 upstream | 1000 (`xml/Retinues/stubs.xml`). AI clan retinues now draw on them too. |

## What 2.0 already gives us

- **Per-faction troops and saving.** Every clan and kingdom keeps its own troops, and all of them are saved. The 1.x
  fork's registry, `FactionId` field and per-faction save lists are not needed.
- **A text codec for troops.** `MBase.Serialize` / `SerializeAll` / `Deserialize` turn any wrapper into XML and back.
  The library import (`Exports/CharacterImporter.cs`) already applies such XML to a live troop at runtime. That
  replaces the fork's reflective `SaveDataCodec` and makes snapshots short: serialize the faction and its troops on
  the server, deserialize on the player's game.
- **One place for editor edits.** Relaying `ControllerAction.Execute` covers every edit, and the server re-checks
  the action's own conditions. The fork had 17 hand-written ops that each repeated a manager call.
- **One place for campaign logic.** A client guard in `BaseCampaignBehavior.SafeInvoke` stops campaign logic on players'
  games, where 1.x needed a guard in each behaviour.
- **A migration system** that can read the fork's per-faction save keys with a few lines more.

## What needs doing, in order

### 1. The Coop adapter assembly (`src/Retinues.Coop`)

- New project, built only where Coop's DLLs are found (`CoopBin`, Workshop item 3770450698 or `Modules\Coop`);
  `build.sh` and the solution skip it otherwise.
- Messages (`RtHello`, `RtHelloReply`, `RtAction`, `RtActionResult`, `RtSnapshot`, `RtSnapshotRequest`) and handlers
  ported from 1.x with no changes to how they work. Coop derives wire ids from type names, so the names stay.
  Raise the protocol to 6, because the payloads differ from 1.x.
- Main assembly, `Compatibility/Coop/`: `CoopState` (reads Coop by reflection), `CoopModule` (loads the adapter, ticks
  it), `CoopBridge` (what the adapter calls). It is hooked from `SubModule` on the main menu and on the first
  application tick (the dedicated server never shows a main menu).

### 2. Per-clan and per-kingdom ownership, with migration of old saves

- `Domain/TroopOwners.cs`: which clans and kingdoms own player troops (single player: the main hero's clan and the
  kingdom they rule; co-op: every player hero's). This is the 1.x class with the same hook (`IsPlayerHeroOverride`).
- `Player.ActAs(hero)`: every `Player` member resolves to the acting hero inside the scope. This is how the server
  runs a player's edit.
- `TroopUnlockerBehavior`: unlock clan and kingdom troops for every owner, not only `Player.Clan`.
- `AIClanRetinuesBehavior` (and its looting and upgrade parts): skip every owner clan, not only `Clan.PlayerClan`.
  Otherwise other players' clans get AI retinues.
- `BaseCampaignBehavior.SafeInvoke`: skip campaign events on a Coop player's game.
- Stubs: 1000 to 5000 (several players plus AI clans). A save made with the 1.x fork can reference stubs up to 4999.
- Migration: the legacy shim also reads `Retinues_ClanTroopsByFaction` / `Retinues_KingdomTroopsByFaction`
  (fork saves, `FactionSaveData.FactionId` at field 100), and the coordinator applies each one to the faction it
  names.

### 3. The server-owned edit relay and snapshots

- `ControllerAction`: a static hook before `Execute`. On a Coop player's game it hands the action's name, its
  argument and the editor context (faction, troop, equipment set, slot, batch modifiers) to `CoopBridge`, which
  sends it and skips the local execution.
- Server: `CoopActions.Run(hero, ...)` checks `TroopOwners.CanEdit(hero, faction)`, builds a Player-mode `EditorState`
  for that faction and troop, and runs the named action inside `Player.ActAs(hero)`. The action's own `Allow` checks
  decide whether it runs. Confirm pop-ups answer yes on the server, and batch input comes from the relayed modifiers.
- A table of actions: relayed (edits), local (selection, preview, clipboard copy, manual, statistics) or off
  (doctrines, presets, purge, export, library import).
- Snapshots: after an edit, and when a player joins, the server sends each owner faction's `SerializeAll()` with its
  troops' `SerializeAll()`. The player's game deserializes them, releases stubs the faction no longer uses,
  invalidates the troop caches, and fires the editor's `UIEvent.Faction` and `UIEvent.Character`.

### 4. Later (after the first three build and pass in game)

- **Recruitment:** `WSettlement.Troops` and the volunteer swap should resolve the owner from the settlement or party
  (`TroopOwners.PlayerClanOver`), not `Player.Clan`. Recruit Anywhere in co-op hooks Coop's recruitment like
  1.x's `CoopRecruits`.
- **Retinues:** `RetinuesBehavior` (default retinue, auto-join, conversion, rank-up) per owner clan; join limits in
  snapshots.
- **Unlocks and stocks:** these stay global. Send changed `WItem`s to players and show unlock pop-ups there. Relay
  kill and discard counts from players' games (1.x `CoopDiscardPatch`).
- **Skill points:** `WCharacter.SkillPoints` travels in the snapshot. The shared pool
  (`SharedSkillPoolBehavior.SharedSkillPoints`) is global: send it, or make it per player.
- **Settings:** the server's options win. Send them in the hello reply (1.x `SettingsForJoin`) and lock the Settings
  page on players' games. Force the universal editor off there.
- **Off in co-op v1, with a message:** doctrines (global in 2.0), presets, purge, library import and export.
- **Confirm pop-ups on players' games:** actions that ask before changing anything (reset skills, the first skill
  decrease, remove troop) skip the question when relayed. Ask on the player's game first.
- **Strings** for the co-op messages in `loc/`, a short README section, and in-game tests.

## Testing

ModderLords' in-game harness on EtherCat:
`ModderLords.Cli test --profile Coop018-Retinues --modules retinues` (Coop) and `--single-player`. The harness's
Retinues steps (`ModderLords.Tests.Retinues`) call the 1.x API (`WFaction`, managers) and need rewriting for 2.0
(`WClan`, `ControllerAction`s).

## Status

See the end of this file; it is updated as the steps land.
