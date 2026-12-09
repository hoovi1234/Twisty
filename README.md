# Twisty

A client-side player checker for Gorilla Tag (BepInEx 5). It shows nametags above every player, flags signs of cheating, and adds a hand tablet in a translucent red "liquid glass" style. The tablet also lets you force the time of day and the weather, for you only.

Twisty only reads data unless you act. It sends no RPCs and no custom properties, and it adds no colliders to the world. Two things do reach the network, both through the game's own systems:

- **Report** and **Mute** on the Inspect page send exactly what the stump scoreboard buttons send. Nothing is sent until you press them.
- **Joined** looks up the selected player's account creation date with PlayFab's `GetAccountInfo`, once per player per session.

## Features

- **Nametags** above every remote player, showing:
  - the player's name and colour swatch;
  - their platform (Steam / Oculus PC / Quest);
  - their reported FPS (red at 60 or below, which is bannable; amber from 61 to 71; green at 72 or above. Both thresholds are configurable);
  - a suspicion badge with the number of active flags.
- **Cheat heuristics**: low, zero or spoofed FPS, non-vanilla network packets, teleports, speed, long arms, long-distance tags, the game's own anti-cheat reports, and more (see below).
- **Hand tablet** with five pages:
  - **Players**: everyone in the room at a glance.
  - **Inspect**: one player's platform, account creation date ("joined", with its age, e.g. `2021-03-14 (4Y)`), FPS (now / average / 10 s minimum), ping, master client, and the top 4 active flags by severity with their reasons (a count shows when there are more). **DETAILS** shows every active flag one at a time (`<` / `>`), with its full reason and an explanation of what it means. Also **MUTE** and **REPORT** for that player (see below).
  - **World**: time of day and weather.
  - **Settings**.
  - **Theme**: accent colour (12 presets plus a fine hue stepper in 15° steps) and text weight (normal / bold / heavy). Changes apply instantly and are saved.
- **Bold text** by default, for readability. Set the weight on the Theme page.
- **Selection laser**: point at a player and pull the trigger to inspect them.
- **Time & weather override**: pick any time-of-day slot and clear skies or rain. Only your own view changes, and turning the override off returns to normal server time.

## Controls (Quest Touch controllers, SteamVR bindings)

| Input | Action |
|---|---|
| **Y** (left controller) | Open the tablet on the left hand. Press again to close it. If the tablet is on the right hand, Y moves it to the left. |
| **B** (right controller) | Same as Y, for the right hand. |
| Fingertip of the other hand | Tap tablet buttons. You feel a short vibration when a press registers. |
| **LASER** button in the tablet header | Turns the selection laser on or off. The laser comes from the hand that isn't holding the tablet. |
| **Trigger** on the laser hand | Selects the player the laser is pointing at and opens their Inspect page. |

## Report and mute

Open a player on the Inspect page (tap them on PLAYERS, or laser + trigger).

- **MUTE** mutes their voice for you, and **MUTED** unmutes them. The game remembers this across sessions, the same as a scoreboard mute, and any stump scoreboard shows the same state.
- **REPORT** opens a menu with **CHEATING**, **TOXICITY** and **HATE SPEECH**. Each one sends the game's own report once per player per room, and then reads **SENT**. Reports made on a stump scoreboard count too, so the same category is never sent twice.

Twisty uses the player's line on a loaded scoreboard when there is one, so the result matches pressing the scoreboard buttons. On maps without a scoreboard, it calls the game's own report and mute code directly.

A flag on its own is not proof (see below). Report what you saw the player do.

## Detection heuristics, and their limits

Everything a remote client sends is under that client's control. A flag is a **signal, not proof**. Lag, a weak headset, or other harmless mods can trigger some of them. Look at the reasons, and never report someone because of a flag alone.

Each flag has a severity: **Likely**, **Suspicious**, or **Info**. A player's overall level is their worst active flag, and the badge counts the flags.

| Flag | Severity | What it means |
|---|---|---|
| Bannable FPS | Likely | Reported FPS stays at or below 60 (configurable `BannableFpsThreshold`) for the configured time (default 4 s). Running Gorilla Tag at 60 FPS or below is bannable. A weak or overheating headset can still trigger this. |
| Zero FPS | Likely | Packets keep arriving while reporting 0 FPS for at least 2 s. The vanilla game cannot do this, so it points to a spoofed or broken serializer. |
| Modded packet | Likely | Bits the vanilla game never sets are set in the rig packet: unused flag bits, impossible turn settings, or unused player-stats bits. Stays on for 30 s. A future game update could start using these bits. |
| Game report | Likely | The game's own anti-cheat (`MonkeAgent`) reported this player. You see these only when your client makes the report itself, for example as master client. |
| Low FPS | Suspicious | Reported FPS stays below the threshold (default 72) for the configured time (default 4 s). Lag switches and FPS limiters cause this, and so do weak or overheating headsets. |
| FPS mismatch | Suspicious | For 5 s or more, the per-packet FPS and the averaged FPS statistic disagree by more than 60. This suggests one of the two values is faked. |
| Teleport | Suspicious | At least 2 position jumps within 30 s that are longer than 6 m (scaled) and come without the game's teleport or portal marker. Severe packet loss can cause false positives. |
| Speed | Suspicious | Synced velocity above 25 m/s (scaled) for 3 or more packets in a row. Ropes, hoverboards, moving surfaces, and being carried don't count. |
| Long arms | Suspicious | A hand is more than 1.45× the normal reach from the head (scale-corrected) for 1.5 s or more. |
| Far tag | Suspicious | The master accepted a tag from more than about 6 m away, after allowing for latency. Checked from the tag broadcast every client receives. |
| Tag spam | Suspicious | 4 tags within 1.5 s, the pattern of tag-aura and tag-all mods. Stays on for 30 s. |
| Name spam | Suspicious | 3 name changes within 60 s, typical of mod-menu name changers. Stays on for 60 s. |
| Colour spam | Suspicious | 10 colour changes within 3 s, typical of rainbow mods. The colour buttons on the computer are much slower. Stays on for 30 s. |
| Mod properties | Info | The player's Photon custom properties contain keys the vanilla game never uses. These usually come from other (often harmless) mods. You can turn this check off. |
| Odd name | Info | The raw nickname is longer than 12 characters or has characters that aren't letters or digits, which the vanilla name entry can't produce. |
| No user ID | Info | The player has no PlayFab user ID in the room. |

### Platform detection

1. **Photon `platform` property.** The server stamps this on each player for the current session. It is the most reliable source, but a modded client can overwrite it. The tag shows the platform without a `?`, for example `STEAM`.
2. **Account inventory markers**, used when the property is missing. `S. FIRST LOGIN` means Steam, and `FIRST LOGIN` or `game-purchase` means Oculus PC. These describe the **account's history**, not the current session: a Steam account playing on Quest still shows as Steam. The tag shows a `?`, for example `STEAM?`.
3. **Weak hints**: the platform queue of a ranked room, FPS above 125 (PC), and ranked tiers. If none of them applies, the player is assumed to be on Quest, shown as `QUEST?`.

**Pico players look the same as Quest players.** Twisty shows Pico only if the session property says so. A Quest build sideloaded on a Pico headset reports itself as Quest.

## Install

1. Install [BepInEx 5.4.x (x64)](https://github.com/BepInEx/BepInEx/releases) into your Gorilla Tag folder, then run the game once.
2. Download `Twisty-vX.Y.Z.dll` from [Releases](https://github.com/hoovi1234/Twisty/releases) and copy it into `Gorilla Tag/BepInEx/plugins/`. When updating, delete the older `Twisty*.dll` first, so only one copy is loaded.
3. Start the game.

## Configuration

The settings file is `BepInEx/config/com.hoovi1234.twisty.cfg`, created on first launch. The tablet changes most of these settings in game. They cover:

- **Nametags**: on/off, platform, FPS and flags shown, maximum distance, scale.
- **Detection**: low-FPS threshold (default 72; also on the tablet's Settings page in steps of 4), bannable-FPS threshold (default 60), how long FPS must stay low, and the mod-properties check. Configs from 1.0.0 that still have the old default of 45 move to 72 automatically.
- **Environment**: forced time slot and forced weather. These are remembered between sessions.
- **Tablet**: tablet scale and haptics.
- **Theme**: `AccentColor` (`#RRGGBB`, default `#EB2B36`) and `TextWeight` (0 normal, 1 bold, 2 heavy; default 1).

## Building

You need the .NET SDK (any version that can build `net472` projects; the reference assemblies come from NuGet).

```sh
dotnet build -c Release
```

`GamePath` sets where the build looks for the game's assemblies (`Gorilla Tag_Data/Managed`). By default it is the standard Steam install path on Linux or Windows. To use a different install:

```sh
dotnet build -c Release -p:GamePath="/path/to/Gorilla Tag"
```

The built DLL is copied to `Build/Twisty-vX.Y.Z.dll`, using the version in `PluginInfo.cs`. If `BepInEx/plugins` exists under `GamePath`, the DLL is also installed there as `BepInEx/plugins/Twisty/Twisty.dll`. That name has no version, so each build replaces the last one.

## License

[MIT](LICENSE). Twisty started from [GorillaTagModTemplate](https://github.com/sirkingbinx/GorillaTagModTemplate) (also MIT).
