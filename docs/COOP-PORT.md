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

- `ControllerAction`: a static hook around `Execute`. Many actions ask for input in pop-ups inside `Execute`
  (rename, culture and race lists, confirmations), so the hook can't relay before `Execute`. On a Coop player's game
  the action runs as usual while `Inquiries` records the pop-up answers. Then the action's name, argument, the
  editor context (faction, troop, equipment set, slot, batch size) and the answers go to the server.
- Server: `CoopActions.Run(hero, ...)` checks `TroopOwners.CanEdit(hero, faction)`, builds a Player-mode `EditorState`
  for that faction and troop, and runs the named action inside `Player.ActAs(hero)`, replaying the answers. The
  action's own conditions decide whether it runs, and batch input comes from the relayed modifiers.
- A table of actions: relayed (edits), local (selection, preview, clipboard copy, statistics, export, the troop
  library) or off (presets, purge).
- Snapshots: after an edit, and when a player joins, the server sends each owner faction's `SerializeAll()` with its
  troops' `SerializeAll()`. The player's game deserializes them, releases stubs the faction no longer uses,
  invalidates the troop caches, and fires the editor's `UIEvent.Faction` and `UIEvent.Character`.

### 4. Later (after the first three build and pass in game)

- **Recruitment. Done (2026-11-30).** A player's game swaps volunteers for that player's troops, and Coop hires on
  the server against the notable's slot. `Compatibility/Coop/CoopRecruits` hooks Coop's hire handler and applies the
  same deterministic swap as the hiring player (`Player.ActAs`), then restores the slots. Checks that meant "the
  player" (`IsMainParty`) use `TroopOwners.IsPlayerParty`. With `Player.ActAs`, `WSettlement.Troops` already resolves
  the hiring player's clan and kingdom, so `PlayerClanOver` was not needed there. In game, a hire in the clan's own
  town joins as the clan's troop on both sides.
- **Retinues. Done for `RetinuesBehavior` (2026-11-30).** Default retinues, unlock progress and unlocked cultures
  are per player clan (`Player.ActAs` for each of `TroopOwners.PlayerHeroes`). A joining player's clan gets its default
  retinue when the player first asks for troops. Progress keys stay bare culture ids for the main hero's clan, so
  single-player saves are unchanged. Quests don't count in co-op yet (the server doesn't know which player a quest
  was for). Conversion into retinues works in co-op (tested 2026-12-01): it runs in the party screen on the
  player's game, and the server applies it as an upgrade (`SkillLevelingManager.OnUpgradeTroops`), with the
  retinue as the target; the harness's feats suite converts troops and sees Raise the Vanguard count on both sides.
  Progress messages and the new retinue
  pop-up reach the player whose clan earned them (`Compatibility/Coop/CoopNotices`, snapshot key `retinues:notice`,
  shown in the player's own language; protocol 9). 2.0 has no auto-join or rank-up of its own.
- **Unlocks and stocks. Done (2026-11-30).** They stay global. `Compatibility/Coop/CoopItems` sends every item with
  unlock progress or stock to players' games (snapshot key `retinues:items`, at join and within 5 s of a change),
  and players' games announce new unlocks. Kills and discards add progress through `UnlockProgress`, which on a
  player's game sends it to the server (op `coop.unlockProgress`); `CoopDiscardPatch` reads discards before Coop's
  inventory Done, as in 1.x. In game, an item the campaign unlocks and an item discarded ten times are unlocked on
  both sides. Protocol 7.
  **Unlock Sharing (2026-12-16, Andy's call: server, clan or player).** The host picks who shares unlocks and stocks
  (`Configuration.UnlockSharing`, default Server, so earlier servers are unchanged). `Domain/Equipments/UnlockScopes`
  keeps clan (`c:id`) and player (`p:id`) pools on the server; `WItem.UnlockProgress` and `Stock` read and write the
  acting player's pool (`Player.ActAs`), so every path that already runs as the player credits and checks the right
  one. The server's own pool stays on the items (`RawUnlockProgress`, `RawStock`), so single player is unchanged. A new
  pool starts as a copy of the server's (the starting unlocks). Changing the choice re-keys the pools: to Server every
  pool merges in (highest progress, largest stock); to Clan each clan takes the best of its players'; to Player each
  player starts from their clan's. Pools are saved as one string (`Retinues_UnlockPools`). `CoopItems` sends the
  server pool and every clan or player pool; a player's game takes its own when the server keeps one, else the
  server's. Workshop unlocks now run for every player's workshops as that player (before, only the server's own
  hero's counted). Protocol 15. Suite `retinues/unlock-sharing`.
- **Shared clans (2026-12-16, Andy's call).** Coop lets players join each other's clans. Only the clan's leader edits
  its troops and acquires its doctrines: `TroopOwners.CanEdit` needs the hero to lead the clan, and on a player's game
  `ControllerActions.Gate` (set by `CoopActions.Gate`) greys the editor's edits out with the reason. Untested in game:
  it needs a Coop build with clan joining.
- **Skill points. Done (2026-11-30); a pool per player clan (2026-12-01, Andy's call).** `WCharacter.SkillPoints`
  travels in the troop snapshot. With the shared pool on, each player clan has its own pool (`SharedSkillPoolBehavior`
  keys it by the acting player's clan; this game's own clan keeps the old save fields, so single player is
  unchanged). On the server, skill XP runs as the player who owns the party (`Player.ActAs`), so a player's troops
  earn into their clan's pool (or their own points) and the "earned a skill point" message goes to that player's
  game (`CoopNotices` kind `skillPoints`). Before, XP on the server counted only for the server's own hero, so
  players' troops earned nothing there. The server spends from the pool of the player whose edit it runs.
  `Compatibility/Coop/CoopPool` sends every player clan's pool to players' games (snapshot key `retinues:pool`, one
  `clanId=points` line each, at join and within a second of a change). Protocol 11.
- **Settings. Done (2026-11-30):** see gap 4 below.
- **Presets: the host's (2026-12-02, Andy's call).** A preset rewrites every setting, and in co-op the server's
  settings are every player's rules, so players' preset buttons stay off and say the host sets the rules. The host
  applies Default, Freeform or Realistic on the server from ModderLords' Host tab, which calls
  `Settings/HostPresets.Apply(name)` by reflection; the settings sync sends the result to every player within a
  second. A dedicated server answers the new-campaign preset prompt itself with "Keep current settings" (nobody
  can answer it there, and troop unlocks wait for it). Single player is unchanged: the prompt and the preset
  buttons work as before.
- **Off in co-op, with a message:** purge.
- **Library import (2026-12-01, Andy's call: limits and costs).** The player picks the file and target as in single
  player; the file's contents travel in the action's argument place, and the server imports them as that player
  from a temporary file. With several players `Editor/MVC/Pages/Library/Services/ImportRules` then checks every troop
  the import changed against the editor's limits (skill caps and totals, item unlocks, tiers, skills, civilian sets,
  weight and value) and charges what the editor would for the difference from the troop it replaced: a skill point
  per raised level (a point back per lowered one) when points must be earned, and gold for items beyond what the
  roster had, after stock. A troop over a limit, or a cost the player can't pay, undoes the whole import, and the
  server sends the reason back. Export stays local (it writes this game's own library). Single player is unchanged:
  imports bypass the rules there, as the confirmation says.
- **Doctrines and feats per player clan (2026-12-01, Andy's call).** `Doctrine` and `Feat` read and write the acting
  player's clan (`Behaviors/Doctrines/DoctrineStates`); this game's own clan keeps the old fields and save keys, so
  single player is unchanged, and other clans are saved under `ret_doctrineClans`. Acquiring is relayed: the server
  runs it as that player and charges their gold and influence. `Compatibility/Coop/CoopDoctrines` sends every player
  clan's state (snapshot key `retinues:doctrines`, at join and within a second of a change), and a player's game
  takes its own clan's. Daily feats run once per player on the server; a completed feat's notice goes to that
  player's game (`CoopNotices` kind `featCompleted`). Effects that act on a party or settlement (caravan, militia and
  villager troops, militia, the Bound by Honor morale bonus) use the owning player clan's doctrines
  (`Doctrine.IsAcquiredBy`). Protocol 12.
  Feats on the server (2026-12-01, Andy's call; `Compatibility/Coop/CoopFeats`). Coop 0.1.8 fights a battle on
  one player's game but keeps the map event on the server: the battle host reports every casualty and every hit
  (attacker, victim, weapon, fatal), and the server finishes the battle with real casualties. So the server takes
  each player's start-of-battle snapshot, records fatal hits (`SkillLevelingManager.OnCombatHit`), and at the end
  gives each player's battle feats the kills list a mission would have: killed or knocked out from the parties'
  died rosters, sides and parties from the map event. The killer's gear is the troop's first battle set (the host
  sends no gear). Recruits (Coop hires on the server: `CoopRecruits` diffs the roster), upgrades
  (`SkillLevelingManager.OnUpgradeTroops`), tournaments and hideouts go to the player concerned. Auto-resolved
  battles don't count, as in single player. Immortals runs on the server at the battle's end, on the player's
  roster. Every game keeps every player clan's doctrines, and Indomitable and Captains, which act inside the
  battle on the host's game, use the troop's own clan's (`Doctrine.IsAcquiredFor`). Off in co-op: Brawler (the
  arena is fought only on the player's game) and the five quest feats (Coop 0.1.8 turns quests off).
  Single player is unchanged: all of this runs only on the co-op server or with several players, and single player
  keeps the upstream feat paths (missions and the game's own player events).
- **Strings and README. Done (2026-11-30).** Every co-op message a player sees goes through `L.S`, and
  `loc/strings.py` adds them to `strings.json` (other languages fall back to English). A server's refusal and
  results are in the server's language. The README has a short Coop section.

## Testing

ModderLords' in-game harness on EtherCat:
`ModderLords.Cli test --profile Coop018-Retinues --modules retinues` (Coop) and `--single-player`. The harness's
Retinues steps (`ModderLords.Tests.Retinues`) call the 1.x API (`WFaction`, managers) and need rewriting for 2.0
(`WClan`, `ControllerAction`s).

## Status (2026-12-02)

Steps 1 to 4 run in game. ModderLords' harness runs every Retinues suite on EtherCat, against Coop 0.1.8 (one
server and one player) and in single player, and they pass: edits, refused edits, paste, settings, recruits,
retinues, unlocks and stocks, the skill pool, doctrines, feats, library import, mounts, presets, gold and the
snapshot cost. Two players at once pass too (2026-12-02, the harness's retinues/two-players suite, one server and
two players' games): each player's clan gets its own troops, each renames its own and both names hold on all three
sides, a purchase charges only the player who made it, and both clans' troops read the same everywhere. Coop runs
need a Release build: a Debug build of Retinues fails to load on the Coop dedicated server.

Written 2026-11-29, before any of it ran:

- **Step 1, done:** `src/Retinues.Coop` (messages, handlers, protocol 6), `Compatibility/Coop/{CoopState,
  CoopModule,CoopBridge}`, hooks in `SubModule`, `build.sh` and the solution.
- **Step 2, done:** `Domain/TroopOwners`, `Player.ActAs`. Troop unlocks run per player and AI retinues skip player
  clans. Campaign events don't run on players' games. Stubs raised to 5000. Fork saves migrate per faction (the
  contract test freezes field 100).
- **Step 3, done in this form:** `ControllerActions` (registry and relay hook), `Inquiries` record and replay,
  `InputHelper.Force`, `Compatibility/Coop/{CoopActions,CoopSnapshots}`. The relay is **optimistic**: the player's
  game runs the edit (which is how its pop-ups get answered), and the server's snapshot then replaces the local
  result.

### Known gaps in steps 1 to 3 (check in game first)

1. **Coop's blocked constructors. Fixed for skills (2026-11-30).** Coop skips `MBCharacterSkills`' constructor on
   players' games, so a troop cloned there (Add upgrade) had no skill table, and the server's snapshot could not set
   its skills. `WCharacter.EnsureSkillTable` fills it in, as 1.x did; in game the new troop's skills now match the
   server's. Coop 0.1.8 blocks only `MBBodyProperty`'s StringId setter, not its constructor.
   Equipment rosters too: Coop also syncs a troop's `_equipmentRoster` field and creates the server's new rosters on
   players' games without their list. `WCharacter.EquipmentRoster` follows a swapped roster and moves the troop's
   equipment onto it, and `CoopRosterPatch` gives a list-less roster an empty list before the game reads it.
   Shared skill containers (fixed 2026-12-02): on a player's game a custom troop can still hold its vanilla
   source's skill container, shared with the other custom troops cloned from that source, although cloning detaches
   it on the server. Applying the server's troops one after another then wrote each troop's skills over the one
   before (a retinue maxed to 230 on the server read 90, its sibling's values), and changed the vanilla troop's
   skills too. `CoopSkillContainers.Separate` gives each such custom troop a fresh container before a snapshot is
   applied; the vanilla troop keeps the old one.
2. **Local side effects of a refused edit. Fixed (2026-12-02).** The player's game runs an edit before the server
   does, so an edit the server refuses could leave its local costs behind. After a refusal the player's game asks
   for every faction whole (protocol 10), and that reply also carries item stocks and unlocks (whole: an item the
   server doesn't list is set to nothing), every clan's skill pool and every clan's doctrines, so those come back.
   Gold and influence did not: Coop sends them only when the server's value changes, so a refused edit's charge
   stayed until the next change there (and Coop logged "Client updated managed Hero.Gold"). Now a player's game
   never changes gold or influence itself (`Player.ChangeGold`, `ChangeInfluence`); the server charges the edit
   and Coop brings the result. Retinue rank-up charged `Hero.MainHero`, which on the server is the server's own
   hero; it now charges the player whose edit runs (`Player`).
3. **Paste. Fixed (2026-11-30).** The player's game sends its clipboard in the paste action's argument place, and
   the server uses it for that action only (`ClipboardController.UseClipboard`). In game a pasted set reaches the
   server.
4. **Settings. Fixed (2026-11-30).** Each option takes a session value (`IOption.SetSessionValue`) that wins over
   the stored one, is never saved, and shows the option as disabled on the Settings page. The server sends every
   option in the hello reply and again within a second of a change (snapshot key `retinues:settings`). The
   universal editor is forced off on every game in a session.
5. **Campaign behaviours that should still run on players' games** (UI-only work, encyclopedia visibility, the
   map-bar hotkeys if any go through campaign events) are now skipped there. Mark them `RunsOnCoopClient`
   once testing shows which ones. Reviewed 2026-11-30: `DependencyBehavior` runs there now (it only checks this
   game's modules and warns), and the item unlock notifier and kills already did. Custom events (crafting, option
   changes) were never skipped. The rest change campaign state, which is the server's. As of 2026-12-02 no Coop
   suite has shown a player's game missing one; none is marked yet.
6. **Stale attributes on reused stubs. None found (2026-12-02).** The worry was that a stub freed and then reused
   keeps, on the player's game, anything the server's copy doesn't serialize. The harness's retinues/stub-reuse
   suite removes a distinctive troop (renamed, female, mounted with a horse requirement, skills at their cap) and
   creates a plain one that reuses its stub, then reads the new troop's CharacterObject on both sides: name, level,
   tier, formation, gender, culture, encyclopedia visibility, upgrade category and targets, every equipment set,
   every skill and whether its skill container is shared. Nothing of the removed troop survives, in Coop or in
   single player.
7. **Formatting. Done for coop-2.0 (2026-11-30).** Upstream pins no csharpier version and isn't fully formatted by
   any (1.4.2, 1.0.3 and 0.30.6 each reformat 135 to 156 of its 544 files), so the port uses 0.30.6, the closest.
   Our new files are formatted whole; in upstream files we edited, only our own lines are, so upstream's code keeps
   its layout. Open PRs format their own lines when they are next updated.
8. **Snapshot cost. Measured and reduced (2026-11-30).** Measured with one server and one player on EtherCat
   (harness suite `retinues/cost`), for a clan of 18 troops, then 38:
   - Server capture: 5.0 / 16.2 ms. The 5 s check (nothing changed) cost the same per owner faction, all in one
     frame.
   - Payload: 91 / 188 KB (about 4.9 KB a troop), sent whole to every player on each change.
   - Player's game, applying one snapshot: 223 / 761 ms (about 20 ms a troop).
   - Items: 1.2 ms and 1.7 KB. Settings: 0.01 ms and 2.5 KB.
   Extrapolated, not measured: with 8 players of 38 troops each, the 5 s check would cost one server frame about
   130 ms, and every edit by anyone would stall every player's game for about 0.75 s.
   Fixes: the server's check now looks at one faction per tick (at most one capture, about 17 ms, in a frame).
   A player's game applies only troops whose XML differs from the troop as it is there, and redraws the editor
   only when something changed. Comparing with the troop as it is (not with what was last applied) means anything
   the player's game changed by itself, such as an edit the server refused or the encyclopedia visibility an
   option change sets, is undone by the server's next snapshot of that faction. A one-troop edit should then cost a
   player's game about 20 ms plus parsing, an estimate the harness checks.
   Changed troops only (protocol 10, 2026-12-01): a joining player gets each faction whole; after that the
   server sends the faction if it changed, the troops that changed and the ids of all the faction's troops. A
   one-troop edit sends about 6 KB instead of about 190 KB. A player's game keeps the server's latest XML of each
   troop and still compares every troop of the faction with it, so a troop it changed by itself is put back even
   when the server doesn't send it again. After a refused edit it asks for every faction whole (at most every 2 s).

### Audit of everything the mod does (2026-12-12)

The port above followed what players do (the editor, recruits, doctrines, feats). It never listed what the mod does by
itself, so AI clans' retinues were missed for two weeks. This audit lists every campaign behaviour, Harmony patch and
event handler in `src/Retinues`, where it runs in Coop and whether players' games get its result. Redo it whenever
upstream is merged, and add a row for every new behaviour or patch.

Every `BaseCampaignBehavior` skips itself on a player's game unless it sets `RunsOnCoopClient`
(`SkipsCampaignLogicHere`), so most campaign logic runs on the server only. What matters is whether its result is
sent.

**Gaps**

| # | What | Status |
|---|---|---|
| A1 | AI clans' retinues (`AIClanRetinuesBehavior`: House Guard, House Champion, King's/Queen's Guard; daily promotions and gear upgrades) were made on the server and never sent: players' games held empty stubs. | Fixed: snapshots send every clan, kingdom and culture with custom troops (`SyncedFactions`). Suite `retinues/npc-troops`. |
| A2 | Other server-side changes to non-player custom troops (culture troops, extra-root trees, `StagedItemProgressBehavior` gear for NPC troops). | Fixed by the same change for troops in a culture's or clan's rosters. Extra-root trees outside any faction roster are not sent yet (unchecked). |
| A3 | Roster-swap patches with no Coop check (`PartySwapPatches`, `AddMilitiaPatch`, `QuestPartySwapPatches`, `RebellionGarrisonPatch`, `VolunteerSwapForAIPatch`). | Left: they run where the vanilla method runs; the server's rosters win. A guard on `AddMilitiaPatch` would make players' games add vanilla militia instead, which is worse. |
| A4 | `TournamentParticipantPatch` runs on both sides. | Harmless: participants are picked only on the game that runs the tournament, by the synced setting and troop flags; results reach the server through `CoopFeats.Tournament`. |
| A5 | `PlayerVolunteersBehavior` restores swapped volunteers only on the server. | Fixed: `PlayerVolunteersBehavior` runs on players' games too (`RunsOnCoopClient`); it only touches that game's state. |
| A6 | `PrisonBreakFeatPatch` adds feat progress with `Feat.Add` directly, not through `CoopFeats`. | Fixed: the prison break ends on the player's game, which relays it (`coop.prisonBreak`) to the server, which counts it as that player. `IsAlliedLord` read `Clan.PlayerClan` (the server's own clan), so Rescue Mission never counted in Coop, battles included; it reads the acting player now. Suite `retinues/rescue`. |
| A7 | Settings-driven patches (tier caps, XP rules) read settings on both sides. | Fine while host settings reach players (the settings sync); worth a check at launch. |
| A8 | Ruler capture ("reveal the secrets"): the conversation runs on the player's game and unlocked the culture's vassal reward items there only; the server's next item sync locked them again. | Fixed: `VassalRewardSecretsPatch.UnlockVassalRewards` also relays `coop.vassalSecrets`, and the server unlocks them. Suite `retinues/vassal-secrets`. |
| A9 | `RetinueAIUpgradeFilterPatch` treats every party but `PartyBase.MainParty` as AI; on the server that includes players' parties. | Harmless: the auto upgrader must never turn players' troops into retinues; players convert on their own party screen. |
| A10 | Retinues patched `VillagerPartyComponent.CreateVillagerParty` and `MilitiaPartyComponent.CreateMilitiaParty` with Harmony postfixes. Their small constructors got inlined into the patched copies, skipping Coop's constructor patches, so Coop never registered the new component: 528 "Failed to get network handle" errors in one run, and players' games showed new villager parties as "unnamedMobileParty". | Fixed: the swap runs on `CampaignEvents.MobilePartyCreated` (`TroopSwapBehavior.OnMobilePartyCreated`), and the two patches are gone. Same save, 5 days, new villagers spawned near Danustica: 235 nameless parties before, 0 after; 0 without Retinues. Suite `world/party-names`. |
| A11 | `TroopUnlockerBehavior` unlocks clan and kingdom troops at character creation, game load, a new fief or kingdom, or a settings change. A Coop player's hero appears after the server has loaded, so with "Always Unlocked" (Freeform) set before launch their clan never got troops. | Fixed: `CoopJoinUnlock` runs the unlock on the server when a new player's hero (with its clan) appears. Probe on EtherCat: AlwaysUnlocked in the server settings.ini before launch, a fresh player joins, `retinues.ensureTroops` on the player; failed before, passes after. |
| A12 | The server checked an edited troop against the faction's rosters, and a captain variant is in none, so it refused every edit of a captain ("That troop is not one of yours on the server"): enabling it, its gear, its skills. Also, the player's game and the server could make the captain from different stubs, leaving the editor on one the server does not know. | Fixed: a captain counts as the faction's when it is the captain of a troop that is (`CoopActions.IsTroopOf`), and a snapshot moves the editor to the server's captain. Suite `retinues/captains`. |
| A13 | Timed work (training, equipping) went by the server's own hero: work of a player's troops did not follow that player's visits to a town. | Fixed: `StagedWorkSites` follows the owning player, and `CoopNotices` tells their game. Suites `retinues/timed-work`, `retinues/timed-work-two`. |
| A14 | Editor buttons that only change this game's view (preview, manual, crafted filter, showing an existing captain) were sent to the server, and edits cancelled in a pop-up were sent too. | Fixed: they stay on the player's game (`CoopActions`). Suite `retinues/editor-local-state`. |
| A15 | A player crowned during a session got no kingdom troops, and a ruler or player could create clan troops on their own game only. | Fixed: a new ruler gets kingdom troops from the server; troop creation from a player's game is blocked with a message. Suites `retinues/kingdom-crown`, `retinues/kingdom-ruler`, `retinues/kingdom-vassal-clan`. |
| A16 | Coop spawns battle troops itself, so captains never appeared; auto-resolved battles and shared hideouts gave no troop XP; other players' retinues could join the bodyguard formation. | Fixed: `CoopCaptains`, `CoopBattles`. Suites `retinues/captains-battle`, `retinues/auto-resolve-xp`. Two players in one battle and hideouts are not tested. |
| A17 | Workshop unlock notices were raised on the server, which has no screen. | Fixed: `CoopNotices` sends them to the owner's game, and battle results on a player's game list the items its kills unlock. Suites `retinues/workshops`, `retinues/workshops-sharing`, `retinues/kill-unlocks`. |
| A18 | 1.x saves were migrated after AI clans got their retinues, so an AI clan could take a player's troops. | Fixed on the server: migration runs first. Suites `retinues/migrate-hosted`, `retinues/migrate-fork`. Single player has the same order and is unchanged. |
| A19 | Moving retinues between parties, and the retinue cap, are decided on the player's party screen; the server applies the result without rechecking. | No change. Suite `retinues/retinue-transfer`. |
| A20 | The server built a character model to accept a species change, and a failure was remembered until restart. | Fixed: the server checks only for a matching template troop. Suite `retinues/species` (needs TAOM). |
| A21 | War Sails (mariner, naval set). | No change needed from reading. Suite `retinues/war-sails` (needs War Sails). |
| A22 | Adonnay's Troop Changer: a player's game read its own clan as ATC's `player_clan`, so an offer could differ from the server's. | Fixed: read as the server does; `player_clan` and `player_faction` rules do not apply to Coop players. Not tested with ATC. |
| A23 | Whether an upgrade into a mounted retinue takes a horse: a player's game worked it out itself and could disagree with the server. | Fixed: the server works it out before each send; players' games keep its answer. Suite `retinues/kingdom-ruler`. |

**Covered:** troops of player-owned clans and kingdoms (`CoopSnapshots`, `CoopPending`); editor edits in Player mode
(`CoopActions`); skill-point pools (`CoopPool`); doctrines and feats (`CoopDoctrines`, `CoopFeats`, including battle
feats and Immortals); item unlocks and stocks (`CoopItems`, `CoopDiscardPatch`); hiring swapped volunteers
(`CoopRecruits`); notices (`CoopNotices`); Coop's empty equipment rosters and shared skill containers
(`CoopRosterPatch`, `CoopSkillContainers`).

**Harmless:** mission-local code (spawn resolver, formations, health and morale bonuses, combat
and battle reports); party-screen patches the server repeats; local caches, version and dependency checks, save
diagnostics and migration shims.

### What's next

Every gap in the audit is fixed or judged harmless. Feats that read the game's own player (`Clan.PlayerClan`, `Hero.MainHero`) instead of `Player` are wrong on the server: check new feats for that.

### Decided by the maintainer (2026-12-22)

- **Vassal clans:** a ruler cannot edit or create another clan's troops in Coop.
- **Troops no player owns:** their timed work always advances.
- **Clans shared by several players:** timed work and its messages follow the clan's leader only.
- **Starter items:** a player who joins gets the full number of their own culture's items per slot, whatever is already
  unlocked on the server; culture-neutral items only make up for a culture that has too few.
- **New clan or kingdom troops:** the player who leads the clan or kingdom gets the single-player pop-up
  (`CoopNotices.TroopsUnlocked`).
- **Kill credit** (single player too): kills by the player's own troops counted as an ally's, so they gave no item
  unlocks, and some doctrine feats and Immortals never saw those troops. Fixed in `MAgent.ResolvePartyBase`. Suite
  `retinues/kill-unlocks`.
- **Bugs single player has too** (gear sets, 1.x migration order, donating retinues to an ally's garrison):
  left as the original author has them.
