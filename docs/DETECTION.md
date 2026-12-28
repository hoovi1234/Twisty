[← Twisty](../README.md)

# Detection, and its limits

<p align="center"><img src="images/nametags.webp" alt="Nametags in the three themes: clean, suspicious (amber, with a flag count) and likely cheating (red)" width="100%"></p>

Everything a remote client sends is under that client's control. A flag is a **signal, not proof**. Lag, a weak headset, or other harmless mods can trigger some of them. Look at the reasons, and never report someone because of a flag alone.

Each flag has a severity: **Likely**, **Suspicious**, or **Info**. A player's overall level is their worst active flag, and the badge counts the flags.

| Flag | Severity | What it means |
|---|---|---|
| Bannable FPS | Likely | Reported FPS stays at or below 60 (configurable `BannableFpsThreshold`) for the configured time (default 4 s). Running Gorilla Tag at 60 FPS or below is bannable. A weak or overheating headset can still trigger this. |
| Zero FPS | Likely | Packets keep arriving while reporting 0 FPS for at least 2 s. The vanilla game cannot do this, so it points to a spoofed or broken serializer. |
| Modded packet | Likely | Bits the vanilla game never sets are set in the rig packet: unused flag bits, impossible turn settings, or unused player-stats bits. Stays on for 30 s. A future game update could start using these bits. |
| Menu event | Likely | The player sent a Photon event that only mod menus use: the admin console (code 68), friend system (53), Patreon system (63) or networked platforms (69) of Pixelyth, Seralyth and other menus built on the same code. The reason names the console or friend command when there is one. Also raised for ME Universal, a menu for rooted Quest headsets, which signs its events (codes 1 to 6) and can mark the room. The vanilla game never sends any of these. Stays on for 5 minutes. |
| Destroy exploit | Likely | The player told the room to delete another player's rig or objects (Photon's Destroy or DestroyPlayer for objects someone else owns). The vanilla game only deletes its own objects. Menus use this for "ghost" and "quarantine" mods, which make players vanish. The reason names who was hit. Stays on for 5 minutes. |
| Property hack | Likely | The player changed another player's Photon properties, or the room's game mode without being the master. The vanilla game only ever changes your own properties. Menus such as ii Reborn do this to wipe someone's mod keys or stuff them with fake ones (fooling mod checkers), and rewrite the game mode to kick players off a map trigger. The reason says what was done to whom. The player whose properties were edited is not flagged for Cheat menu or Mod spoof for the rest of the room. Stays on for 5 minutes. |
| Sound exploit | Likely | The player sent a hand-tap sound at a volume above 1. The vanilla game sends 0.33 at most (and turns anything above 0.1 down); menus such as hamburbur and ii's send 999999 for sound spam and "loud" sounds. Stays on for 5 minutes. |
| Cheat menu | Likely | A Photon property carries the marker of a known cheat menu, such as Void, Genesis, Cronos, Orbit, Violet, Obsidian, Oblivion, Resurgence, ii Reborn or ME Universal (its fake admin rank). Markers can be faked, but no vanilla player has one. |
| Mod spoof | Likely | The player claims 8 or more known mods at once. Menus do this with "break mod checkers" or a mod spoofer, which set every key from mod checkers' lists to bury the real ones. While this is on, Cheat menu is not raised, because the keys mean nothing. |
| Attacking you | Likely | The player tried to lag, crash, deafen or kick you: a flood of network events or spawned objects, a broken event that menus use as a lag or crash gun, a fake voice chat stream that crashes the game, a flood of fake voice frames, a fake arcade game state that freezes the game, fake zone or Monke Blocks data, or a guardian grab from far away. The [Shield](SHIELD.md) ignored it. Stays on for 5 minutes. |
| Game report | Likely | The game's own anti-cheat (`MonkeAgent`) caught this player sending something invalid: an action only the master or a guardian may send, a possible kick attempt, broken cosmetic or sound data, an evaded name ban. The reason puts the game's (sometimes garbled) report text in plain words. You see these only when your client makes the report itself. |
| RPC spam | Suspicious | The game's own anti-cheat counted more than 50 network messages of one kind from this player in a moment; the reason names which (for example `Spammed play hand tap`). Menus spam sounds, doors and effects, but a lag spike can bunch up a normal player's messages too. Ignored: the ownership updates the master sends to everyone who joins (more than 50, so the game reports the master on every join), and anything in your first 15 s in a room or within 3 s of your game freezing. Stays on for 5 minutes. |
| Low FPS | Suspicious | Reported FPS stays below the threshold (default 72) for the configured time (default 4 s). Lag switches and FPS limiters cause this, and so do weak or overheating headsets. |
| FPS mismatch | Suspicious | For 5 s or more, the per-packet FPS and the averaged FPS statistic disagree by more than 60. This suggests one of the two values is faked. |
| Teleport | Suspicious | At least 2 position jumps within 30 s that are longer than 6 m (scaled) and come without the game's teleport or portal marker, or a single jump 64 m straight down, which is where ii Reborn hides a player who goes invisible, or a position at the very bottom of what the game can send (-1024 m), where other menus hide one (these two stay on for 2 minutes). Severe packet loss can cause false positives. |
| Speed | Suspicious | Jumps faster than the game allows: at least 5 of the last 8 within a minute, compared with the game mode's own jump limit for that player (taggers are faster); see [Movement checks](#movement-checks). Or synced velocity above 25 m/s (scaled) for 3 or more packets in a row. Ropes, hoverboards, moving surfaces, and being carried don't count. |
| Flying | Suspicious | With nothing in reach, less than half of the fall gravity should cause, twice within 30 s: fly, low gravity and platform mods. Stays on for a minute. See [Movement checks](#movement-checks). |
| Long arms | Suspicious | A hand is farther from the head than the game's own arm limit plus 20 cm (at least 1.2 m, at most 1.45 m, scale-corrected) for 1.5 s or more. |
| ADB tweaks | Suspicious | A Quest player's headset runs with changed timing or hand prediction: swap interval, half refresh, prediction time, phase sync prediction, delay or padding, or headlock. Raised after 5 packets in a row say so; stays on for 30 s after they stop. Turn it off with **ADB FLAG** or `Detection.FlagAdbTweaks`. See [Headset changes](#headset-changes). |
| Far tag | Suspicious | The master accepted a tag from more than about 6 m away, after allowing for latency. Checked from the tag broadcast every client receives. |
| Tag spam | Suspicious | 4 tags within 1.5 s, the pattern of tag-aura and tag-all mods. Stays on for 30 s. |
| Name spam | Suspicious | 3 name changes within 60 s, typical of mod-menu name changers. Stays on for 60 s. |
| Colour spam | Suspicious | 10 colour changes within 3 s, typical of rainbow mods. The colour buttons on the computer are much slower. Stays on for 30 s. |
| Cosmetic mod | Suspicious | Wearing a cosmetic the account does not own, checked with the game's own ownership test (inventory from the game's servers, temporary and auto-granted items, starter sets, store try-on). Other players see such items hidden, so this points to a cosmetic unlocker. A purchase made during the session can cause a false positive. |
| Rare cosmetic | Info | The account owns a staff or special cosmetic, such as the admin stick or a badge. Ownership comes from the game's servers, so it is real. This is information, not cheating. |
| Mod properties | Info | The player's Photon custom properties contain keys the vanilla game never uses. These usually come from other (often harmless) mods; about 80 known mods are shown by name, for example `Grate` or `Monke Phone`. Twisty's own `Twisty` (see [sharing](GUIDE.md#sharing)) doesn't count. You can turn this check off (Cheat menu and Mod spoof still run). |
| Odd name | Info | The raw nickname is longer than 12 characters or has characters that aren't letters or digits, which the vanilla name entry can't produce. |
| No user ID | Info | The player has no PlayFab user ID in the room. |

## Movement checks

Twisty compares how players move with the game's own rules. A jump can't leave faster than the game mode's jump limit, and once nothing is within reach, only gravity moves a player, so they have to fall.

Whether something is in reach is worked out from your copy of the map. So these checks only run on players in the same map area as you, at normal size, in Forest, City, Basement, Canyons, Mountains, Caves, Mines, Attic, Mall and Ranked, and not in modes with gadgets or their own movement (Super modes, Guardian, Prop Hunt, custom maps). Wind, water, gravity zones, ropes, climbables, gliders and surfaces that boost jumps are left out.

Small boosts stay hidden: about 0.7 m/s over the limit looks the same as a player moving their head. So do long arms within the game's own arm limit.

Every new flag is written to `BepInEx/LogOutput.log` with its reason, and so is a line per player who leaves with their fastest jump and longest reach. Useful when a flag looks wrong, or is missing.

## Headset changes

The game syncs 14 on/off marks for headset settings that aren't the default. Twisty reads those marks; it doesn't guess.

- They say **that** a setting changed, not what it was set to.
- CPU and GPU level, refresh rate and phase sync on its own are normal performance tuning, so they are shown but never flagged.
- Only headsets send them. The PC version of the game always sends none, so PC players show `N/A`.
- Like everything a player sends, a modded game can fake or hide them.

**Predictions from mods.** Prediction mods push the hand ahead along its own movement, usually by 6 to 50 ms. The game sends only where the hands are, about ten times a second, and no hand speed. In a simulation of 400 players per amount, the best of three ways to measure it from that caught 1% of players at 6 ms, 2% at 12.5 ms, 8% at 25 ms and 50% at 50 ms, when set to wrongly accuse 1% of normal players. So Twisty shows no number for it.

## Quest cheaters

Quest players cheat in two ways: menus injected into the normal game on a **rooted** headset (ii's Quest Menu, ME Universal), and **modified APKs** installed in place of the game. Twisty can't see whether a headset is rooted or which APK it runs: nothing about that is sent to other players. What gives them away is what their game sends, and every check above looks only at that, so they all work the same on Quest players as on PC players. Menus made for Quest are also recognised by name where they leave a mark (ME Universal). A Quest cheater who only uses mods nobody else can see, such as ESP, can't be detected.

## Platform detection

1. **Photon `platform` property.** The server stamps this on each player for the current session. It is the most reliable source, but a modded client can overwrite it. The tag shows the platform without a `?`, for example `STEAM`.
2. **Account inventory markers**, used when the property is missing. `S. FIRST LOGIN` means Steam, and `FIRST LOGIN` or `game-purchase` means Oculus PC. These describe the **account's history**, not the current session: a Steam account playing on Quest still shows as Steam. The tag shows a `?`, for example `STEAM?`.
3. **Weak hints**: the platform queue of a ranked room, FPS above 125 (PC), and ranked tiers. If none of them applies, the player is assumed to be on Quest, shown as `QUEST?`.

**Pico players look the same as Quest players.** Twisty shows Pico only if the session property says so. A Quest build sideloaded on a Pico headset reports itself as Quest.
