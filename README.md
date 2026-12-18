# Retinues

Retinues is a custom troop mod for **Mount & Blade II: Bannerlord**.  
It adds flexible troop customization and supporting mechanics designed to fit seamlessly into any playthrough.

[**→ Player Manual**](https://bolaft.github.io/bannerlord-retinues/)
[**→ Nexus Mods**](https://www.nexusmods.com/mountandblade2bannerlord/mods/8847)
[**→ Steam Workshop**](https://steamcommunity.com/sharedfiles/filedetails/?id=3592533567)

---

## Bannerlord Coop

Retinues works with [Bannerlord Coop](https://steamcommunity.com/sharedfiles/filedetails/?id=3770450698) v0.1.8 and
later. Coop is optional: without it, Retinues plays exactly as in single player.

- **Every player has their own troops.** Custom troops belong to a clan or kingdom, so each player's clan and kingdom
  get their own retinues, regular troops and kingdom troops, and their own retinue unlock progress.
- **The server owns every troop.** The editor on a player's game makes each edit there and sends it to the server,
  which checks that the troop is that player's and makes the same edit. The server then sends the changed troops back
  to the players.
- **Item unlocks and stocks are shared as the host chooses** (Unlock Sharing (Co-op), under Equipment Unlocks):
  by the whole server (the default), by clan, or by player. The server keeps them and sends each player theirs.
  Changing the choice mid-campaign loses no unlock.
- **Players can share a clan.** Only the clan's leader edits its troops and acquires its doctrines; other members see
  the editor's buttons greyed out.
- **The server's Retinues settings apply** to every player for the session, and the universal editor is off.
- **Each player clan has its own doctrines.** Feats are tracked on the server, and a troop library import is checked
  and charged there.
- **Off in co-op:** players' own preset buttons (the host's presets apply) and Purge Custom Troop Data.
- **Install the same Retinues on the server and on every player's game.** The server refuses a game whose co-op
  protocol differs, and that game's troop edits stay off.

### Changing settings

Every setting lives in a plain text file, `Documents\Retinues\settings.ini`, on each machine that runs Retinues. Each
setting has a comment saying what it does. Retinues reads the file when the game starts and writes it whenever a
setting changes.

- **Single player:** use the Settings tab in the troop editor (the [R] hotkey opens the editor), or edit the file with
  the game closed.
- **Co-op host:** the server's settings are the ones that count. Edit `settings.ini` in the Documents folder of the
  Windows user that runs the dedicated server, then start the server. With ModderLords, the Mod settings tab lists
  every setting and changes it live; its Host tab applies the presets.
- **Co-op player:** your own file doesn't matter in co-op. The server's values replace it for the session, so the
  Settings tab shows them and your changes there don't stick.

Tools can read and change the settings through `Retinues.Settings.HostSettings` (`Keys`, `Describe`, `Get`, `Set`)
and apply presets through `Retinues.Settings.HostPresets`, by reflection, without referencing Retinues.

The Coop adapter (`src/Retinues.Coop`, shipped as `Retinues.Coop.dll`) compiles against Coop's own DLLs.
`build.sh` builds it only when it finds Coop installed; pass `-p:CoopBin=<Coop's bin\Win64_Shipping_Client>` to point
at another copy.

---

## Build Instructions

See **[BUILD.md](BUILD.md)** for complete setup and usage.

- Quick build (bash / Git Bash):
  ```bash
  ./build.sh -v 12
  ```

---

## Contributing

- **Fork the repository** and create a feature branch.
- **Test your changes** in-game before submitting a pull request.
- **Format your code** with `csharpier`.
- **Describe your changes** clearly in the PR and reference related issues if applicable.

> Please keep commits focused and include a short rationale in the message body.

---

## Support

- **Bug Reports:** open an issue on GitHub or report on the Nexus Mods page.  
- **Feature Requests:** use the Nexus Mods page.

If you’re reporting a bug, please include:
- Game and mod version
- A short reproduction path
- Relevant logs (if available)
