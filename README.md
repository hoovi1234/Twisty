# Twisty

A client-side player checker for Gorilla Tag (BepInEx 5). It shows nametags above every player, flags signs of cheating, and adds a floating menu in a translucent red "liquid glass" style that you point at and click with a laser. The menu also lets you force the time of day and the weather (for you only), pick your queue and game mode, hop to another lobby or disconnect, and control your music. Hold the left stick to talk to **Jarvis**, a voice assistant that answers in your ears.

Website: **[twisty.sea-tf.win](https://twisty.sea-tf.win)**

Twisty only reads data unless you act. It sends no RPCs and no custom properties, and it adds no colliders to the world. Its [Shield](#shield) changes how your own game treats some of what it receives (it ignores attacks), but it sends nothing either. These things do reach the network:

- **Report** and **Mute** on the Inspect page send exactly what the stump scoreboard buttons send. Nothing is sent until you press them.
- **Joined** looks up the selected player's account creation date with PlayFab's `GetAccountInfo`, once per player per session.
- **Join**, **Hop** and **Disconnect** (the menu's Lobby page and the desktop window's Lobby tab) use the game's own join-by-code, public-room join and leave calls.
- **Queue** and **game mode** (same places) are set through the game's computer, with the same calls as its QUEUE screen and a map's mode buttons, and apply when you next join. Picking a queue sends nothing. Picking a mode sends nothing either, unless you're in a party: then the game asks your party to switch, exactly as the map's mode buttons do.
- **Ask AI** sends the player's (or the whole lobby's) display names, numbers and flag reasons to the AI **you** pick on the AI tab: the OpenAI-compatible endpoint you configure, or Anthropic through your own **Claude Code** (see [AI](#ai)). User IDs and the room code are not sent. Nothing is sent until you ask, and nothing at all if no AI is set up.
- **Jarvis** sends what you say while you hold its button (as audio, for speech-to-text), text you type to **Say it out loud** (for text-to-speech only), your question, the last few exchanges in this lobby and the lobby's display names, platforms, FPS and flag names to that same AI (your endpoint, or Claude Code). The recorded speech and the answer to be spoken go to the speech endpoint (the AI tab's URL, or a separate speech URL you set), never to Claude Code. If that endpoint fails, or with `Jarvis.SpeechProvider = windows`, Windows' own offline speech recognizer and voices are used instead, and the speech stays on your PC. User IDs and the room code are not sent, except as part of a vision picture (next line).
- **Jarvis vision** (on by default) sends a picture of your view to the AI (your endpoint's vision model, or Claude Code), only when a question needs it ("what am I looking at?"). The picture is whatever you can see: other players and their nametags, and anything on a screen or sign, which can include the room code on a scoreboard or the computer. Turn it off with `Jarvis.Vision` or on the desktop Jarvis tab.
- **Jarvis in mic** (off by default) plays Jarvis's spoken answer into your own outgoing voice chat, through the game's voice stream, so the players in your room hear it.
- **Jarvis actions**, when you ask for them: a colour change sends the game's own colour update (the same as the computer's colour screen), a name change goes through the computer's own server name check, and cosmetics change through the wardrobe's own equip button, for items your account owns only.
- **ffmpeg download**: the first time you record video and no ffmpeg is found, Twisty downloads a Windows build of ffmpeg 6.1 (55 MB, once) from [ffbinaries on GitHub](https://github.com/ffbinaries/ffbinaries-prebuilt/releases/tag/v6.1), checks it against a fixed SHA-256, and keeps it in `BepInEx/Twisty/ffmpeg`. Only the file is requested; nothing about you or the game is sent. It never happens if you set `Recording.FfmpegPath` to your own ffmpeg.
- **Jarvis web search** sends only the search query to the search service: Tavily or Brave with your key, your SearXNG server, or by default Wikipedia and DuckDuckGo's instant-answer API.

## Features

- **Nametags** above every remote player, in the menu's theme, showing:
  - the player's name and colour swatch;
  - their platform (Steam / Oculus PC / Quest);
  - their reported FPS (red at 60 or below, which is bannable; amber from 61 to 71; green at 72 or above. Both thresholds are configurable);
  - a suspicion badge with the number of active flags.
- **Cheat heuristics**: low, zero or spoofed FPS, non-vanilla network packets, teleports, speed, long arms, long-distance tags, mod-menu network events (Pixelyth, Seralyth and their relatives), rig-deleting exploits, players editing other players' properties, impossibly loud sounds, cheat-menu markers and spoofed mod lists, the game's own anti-cheat reports, and more (see below).
- **Floating menu** with six pages (its header shows the running version, for example `PLAYER CHECK · V1.8.0`). Press **Y** or **B** and it springs open in front of you, a little below eye level, and floats there: it bobs gently, its buttons float up under the laser and squish when clicked, a new page glides in, and a glowing bar slides to the active tab. Turn more than about 30° away and it drifts back in front of you (turn that off with **FOLLOW VIEW** or `Tablet.FollowView`). Point either hand at it: the laser stops on the glass with a cursor, the button under it lights up, and the trigger clicks it, with a soft click sound (**UI SOUNDS**, `Tablet.UiSounds`) and a buzz.
  - **Live player model**: while you inspect a player (PLAYER and LIVE tabs), a card swings out beside the menu with their gorilla, live, their name, how far away they are and the verdict. Two views, switched with the card's **VIEW** button: **3D** (the default) is a hologram of their gorilla standing in the terrain around them, in your accent colour: the ground, walls and trees are scanned with rays against the surfaces you can climb and drawn as glowing points, and a beam marks them at longer ranges. **2D** is a small camera that slowly circles them; walls between you and them are cut away. **RANGE** (CLOSE, 4 M, 10 M, 20 M) sets how much of their surroundings either view shows: at CLOSE the 2D view shows them on their own, further out it pulls back and shows the map around them. Hold the trigger on the card and drag to spin either view. When their gorilla isn't loaded the card says OUT OF SIGHT. It only works while the card shows: the camera draws 30 times a second at a small size, and the hologram rescans when they move or every few seconds. Both choices are saved (`Tablet.InspectHologram`, `Tablet.InspectRange`).
  - **Players**: everyone in the room at a glance.
  - **Inspect**, in three tabs (picking a player with the laser or on PLAYERS switches from ME to PLAYER):
    - **PLAYER**: one player's platform, account creation date ("joined", with its age, e.g. `2021-03-14 (4Y)`), FPS (now / average / 10 s minimum), ping, master client, and the top 4 active flags by severity with their reasons (a count shows when there are more). **DETAILS** shows every active flag one at a time (`<` / `>`), with its full reason and an explanation of what it means. **MOD PROPERTIES** gets one page per mod, with the mod's full name and the keys it set (or the full key, for a mod Twisty doesn't know), so nothing is cut short. Also **MUTE** and **REPORT** for that player (see below), and **ASK AI** for a verdict from your AI (see [AI](#ai)).
    - **LIVE**: the player's in-game speed and hand reach, now and the 10-second peak (scaled to normal player size), and the buttons they're holding: grip, trigger and thumb on each hand. These come from their finger poses, which the game syncs, so a thumb resting on a button or the stick also counts.
    - **ME**: your own FPS (now and 10-second minimum), ping, speed (now and 10-second peak), and every button you're holding (X, Y, A, B, grips, triggers and stick clicks).
  - **Lobby**: the **QUEUE** (DEFAULT, MINIGAMES, or COMPETITIVE once you've beaten the obstacle course in City) and the **MODE** your next join asks for, from the modes the map offers (CASUAL, INFECTION and the rest, plus the game's **SUPER** switch where the map has one); **HOP** to another public room or **DISCONNECT**; and what the room you're in is playing. A new pick applies when you next join, so HOP lights up and the page says **HOP TO SWITCH** while your pick differs from the room.
  - **World**: time of day and weather, media controls (see [Media controls](#media-controls)), and a **CAMERA** row: **TAKE OUT** puts the [hand camera](#hand-camera) in front of you and **PUT AWAY** puts it away, with its state beside it (AWAY, its mode, or `REC 1:23` while it records).
  - **Settings**, including **JARVIS**, **JARVIS IN MIC**, **UI SOUNDS** and **FOLLOW VIEW** toggles, the menu size, the record button binding and a **REC** toggle.
  - **Theme**: the look of the menu and the camera, how you hold the menu, accent colour (12 presets plus a fine hue stepper in 15° steps) and text weight (normal / bold / heavy). Changes apply instantly and are saved.
    - **The carousel** at the top picks the theme: the arrows, or a click on a side card, turn it to the next one, which applies as it comes to the middle. Each card is a small picture of the menu in that theme and its accent. **TWISTY** (the default) is the liquid glass look. **SAKURAA** is flat and dark, with blue buttons, purple selections, the pages as pink icons on a strip beside the menu, and the page's name along the bottom. **WOOD** has the same layout in rough-cut wooden planks with uneven edges, and white cube buttons like the ones that buy cosmetics in City: they're solid red while they're on, and flash red when you press them. Themes cover the menu, the player card, the hand camera and the nametags: glass pills, flat dark cards, or wooden signs that are painted amber or red when a player is flagged. The laser takes the accent colour, and alerts and Jarvis's caption stay glass. Each theme remembers its own accent, and **RESET** goes back to that theme's default.
    - **MENU**: **FLOATING** (the default) hovers in front of you. **HANDHELD** puts the menu in your hand: **Y** holds it in the left hand, **B** in the right; press the same button again to put it away, or the other one to swap hands. It turns to face you, unless you switch on **HAND LOCK**: then it's fixed to that hand, at the angle it had when you pressed the button, so it turns when you turn your hand. That angle is saved and used every time you open the menu, and the other hand holds it mirrored. To change it, switch **HAND LOCK** off, hold your hand the way you want it, and switch it on again. (Switched on while the menu isn't out, it takes the angle the next time the menu opens.) Point at it with the other hand's laser, or press its buttons with that hand's fingertip. The hand holding the menu has no laser.
- **Full text on hover**: when a name, mod property list, flag reason or any other menu text is cut off with "…", rest the laser on it (or the mouse, on the desktop mirror). The menu darkens and a card shows the whole text until you move away. The trigger still clicks the button underneath.
- **Bold text** by default, for readability. Set the weight on the Theme page.
- **Desktop window** (press **F2** with the game window focused) with six tabs:
  - **Lobby**: join a room by code, pick the queue and game mode, hop to another public room, or disconnect.
  - **Players**: every player with full stats and flag reasons, plus mute, "show on the menu" and ask the AI (with your own question).
  - **AI**: pick who answers (your endpoint, or Claude Code with Haiku or Sonnet), test it, and ask about the whole lobby.
  - **Jarvis**: turn Jarvis on or off, pick its button, voice and models, choose whether it also speaks into your mic and what it may do (vision, actions, web search, search key), and type questions to it.
  - **Record**: start or stop recording, choose the outputs, set the ffmpeg path and folder, and bind a controller button. Also the hand camera's settings and its photo folder.
  - **Shield**: turn each part of the [Shield](#shield) on or off, see what it blocked this session, and set up [alerts](#alerts).
- **Menu mirror** (press **F3**, or **Menu mirror** in the desktop window): the real floating menu, rendered on your monitor, and clickable with the mouse. Every page and button works the same as in VR. It also works while the menu is put away in VR: the menu then waits out of sight, far above the map, where only the mirror camera sees it.
- **Recording**: an evidence log and/or a video, started and stopped together (see [Recording](#recording)).
- **Selection laser** (on by default): aim away from the menu, hold the trigger on either hand and the laser appears and locks onto the player nearest to where you aim; let go to inspect them.
- **Time & weather override**: pick any time-of-day slot and clear skies or rain. Only your own view changes, and turning the override off returns to normal server time.
- **Lobby hop**: leaves the room and joins a random public room for the map you are in (or the map selected on the game's computer), with the queue and game mode you picked, the same as walking into the map's join trigger. It can land in the same room when that is the only match.
- **Media controls**: previous, play/pause and next for the music or video playing on your computer (see [Media controls](#media-controls)).
- **Jarvis**: a push-to-talk voice assistant that can see your view, search the web and change your colour, name and cosmetics (see [Jarvis](#jarvis)).
- **Shield** against crash, lag and kick guns: it ignores event floods, broken lag/crash events, voice chat crashes and deafen floods, master arcade crashes, fake zone data, rig deletes, guardian grabs from across the map, and room triggers right after someone throws you; and it puts you back if you're thrown to an impossible place or speed (see [Shield](#shield)).
- **Alerts in VR**: a corner of your view tells you who's cheating when you join a lobby, when someone gets flagged later, and when the Shield blocks an attack (see [Alerts](#alerts)).
- **Hand camera**: hold **X** or **A** for a second to take out a camera for photos and video with sound (the game and your mic). Carry it by its grips, or have it film your view (**1ST**), you from behind (**3RD**), you in your hands (**SELFIE**), or lock it to you so it follows you (**LOCK**) (see [Hand camera](#hand-camera)).

## Controls (Quest Touch controllers, SteamVR bindings)

| Input | Action |
|---|---|
| **Y** or **B** | Opens the floating menu in front of you. Press again to put it away. If you've turned away from it, the press calls it back in front of you instead. With a **HANDHELD** menu (Theme page), **Y** holds it in the left hand and **B** in the right. |
| Point either hand at the menu (or the camera) | The laser rests on the glass with a cursor and lights up the button under it. |
| **Trigger** while pointing at the menu | Clicks the button under the cursor. You hear a soft click and feel a short vibration. On the player card, hold it and drag to spin the view. |
| **LASER** button in the menu header | Turns player picking on or off (on by default). Pointing at the menu always works. |
| **Trigger** aimed away from the menu | Hold it to show the laser, which locks onto the player nearest to where you aim (within about 14°, and not through walls). Let go to open that player's Inspect page; let go with nobody locked to cancel. |
| **Left stick click** (hold or tap) | Talk to Jarvis. Hold it while you speak, or tap it to start and tap again to stop. Change the button in the desktop window's Jarvis tab. |
| Hold **X** or **A** (about a second) | Puts the camera in front of you; hold again (or press its **X** corner button) to put it away. Holding brings it back if it is far away. |
| **Grip** on a camera grip | Picks up the camera; let go and it stays there (or, locked, locks again where you let go). |
| **Trigger** on a hand holding the camera | Takes a photo. |
| Record button (off by default) | Starts or stops recording. Bind **X**, **A**, left stick click or right stick click on the menu's Settings page or in the desktop window. |
| **F2** (keyboard) | Shows or hides the desktop window. Change it with `Desktop.ToggleKey`. |
| **F3** (keyboard) | Shows or hides the clickable menu mirror. Change it with `Desktop.MirrorToggleKey`. |

## Report and mute

Open a player on the Inspect page (tap them on PLAYERS, or hold the trigger, aim at them and let go).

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
| Menu event | Likely | The player sent a Photon event that only mod menus use: the admin console (code 68), friend system (53), Patreon system (63) or networked platforms (69) of Pixelyth, Seralyth and other menus built on the same code. The reason names the console or friend command when there is one. Also raised for ME Universal, a menu for rooted Quest headsets, which signs its events (codes 1 to 6) and can mark the room. The vanilla game never sends any of these. Stays on for 5 minutes. |
| Destroy exploit | Likely | The player told the room to delete another player's rig or objects (Photon's Destroy or DestroyPlayer for objects someone else owns). The vanilla game only deletes its own objects. Menus use this for "ghost" and "quarantine" mods, which make players vanish. The reason names who was hit. Stays on for 5 minutes. |
| Property hack | Likely | The player changed another player's Photon properties, or the room's game mode without being the master. The vanilla game only ever changes your own properties. Menus such as ii Reborn do this to wipe someone's mod keys or stuff them with fake ones (fooling mod checkers), and rewrite the game mode to kick players off a map trigger. The reason says what was done to whom. The player whose properties were edited is not flagged for Cheat menu or Mod spoof for the rest of the room. Stays on for 5 minutes. |
| Sound exploit | Likely | The player sent a hand-tap sound at a volume above 1. The vanilla game sends 0.33 at most (and turns anything above 0.1 down); menus such as hamburbur and ii's send 999999 for sound spam and "loud" sounds. Stays on for 5 minutes. |
| Cheat menu | Likely | A Photon property carries the marker of a known cheat menu, such as Void, Genesis, Cronos, Orbit, Violet, Obsidian, Oblivion, Resurgence, ii Reborn or ME Universal (its fake admin rank). Markers can be faked, but no vanilla player has one. |
| Mod spoof | Likely | The player claims 8 or more known mods at once. Menus do this with "break mod checkers" or a mod spoofer, which set every key from mod checkers' lists to bury the real ones. While this is on, Cheat menu is not raised, because the keys mean nothing. |
| Attacking you | Likely | The player tried to lag, crash, deafen or kick you: a flood of network events or spawned objects, a broken event that menus use as a lag or crash gun, a fake voice chat stream that crashes the game, a flood of fake voice frames, a fake arcade game state that freezes the game, fake zone or Monke Blocks data, or a guardian grab from far away. The [Shield](#shield) ignored it. Stays on for 5 minutes. |
| Game report | Likely | The game's own anti-cheat (`MonkeAgent`) caught this player sending something invalid: an action only the master or a guardian may send, a possible kick attempt, broken cosmetic or sound data, an evaded name ban. The reason puts the game's (sometimes garbled) report text in plain words. You see these only when your client makes the report itself. |
| RPC spam | Suspicious | The game's own anti-cheat counted more than 50 network messages of one kind from this player in a moment; the reason names which (for example `Spammed play hand tap`). Menus spam sounds, doors and effects, but a lag spike can bunch up a normal player's messages too. Ignored: the ownership updates the master sends to everyone who joins (more than 50, so the game reports the master on every join), and anything in your first 15 s in a room or within 3 s of your game freezing. Stays on for 5 minutes. |
| Low FPS | Suspicious | Reported FPS stays below the threshold (default 72) for the configured time (default 4 s). Lag switches and FPS limiters cause this, and so do weak or overheating headsets. |
| FPS mismatch | Suspicious | For 5 s or more, the per-packet FPS and the averaged FPS statistic disagree by more than 60. This suggests one of the two values is faked. |
| Teleport | Suspicious | At least 2 position jumps within 30 s that are longer than 6 m (scaled) and come without the game's teleport or portal marker, or a single jump 64 m straight down, which is where ii Reborn hides a player who goes invisible, or a position at the very bottom of what the game can send (-1024 m), where other menus hide one (these two stay on for 2 minutes). Severe packet loss can cause false positives. |
| Speed | Suspicious | Jumps faster than the game allows: at least 5 of the last 8 within a minute, compared with the game mode's own jump limit for that player (taggers are faster); see [Movement checks](#movement-checks). Or synced velocity above 25 m/s (scaled) for 3 or more packets in a row. Ropes, hoverboards, moving surfaces, and being carried don't count. |
| Flying | Suspicious | With nothing in reach, less than half of the fall gravity should cause, twice within 30 s: fly, low gravity and platform mods. Stays on for a minute. See [Movement checks](#movement-checks). |
| Long arms | Suspicious | A hand is farther from the head than the game's own arm limit plus 20 cm (at least 1.2 m, at most 1.45 m, scale-corrected) for 1.5 s or more. |
| Far tag | Suspicious | The master accepted a tag from more than about 6 m away, after allowing for latency. Checked from the tag broadcast every client receives. |
| Tag spam | Suspicious | 4 tags within 1.5 s, the pattern of tag-aura and tag-all mods. Stays on for 30 s. |
| Name spam | Suspicious | 3 name changes within 60 s, typical of mod-menu name changers. Stays on for 60 s. |
| Colour spam | Suspicious | 10 colour changes within 3 s, typical of rainbow mods. The colour buttons on the computer are much slower. Stays on for 30 s. |
| Cosmetic mod | Suspicious | Wearing a cosmetic the account does not own, checked with the game's own ownership test (inventory from the game's servers, temporary and auto-granted items, starter sets, store try-on). Other players see such items hidden, so this points to a cosmetic unlocker. A purchase made during the session can cause a false positive. |
| Rare cosmetic | Info | The account owns a staff or special cosmetic, such as the admin stick or a badge. Ownership comes from the game's servers, so it is real. This is information, not cheating. |
| Mod properties | Info | The player's Photon custom properties contain keys the vanilla game never uses. These usually come from other (often harmless) mods; about 80 known mods are shown by name, for example `Grate` or `Monke Phone`. You can turn this check off (Cheat menu and Mod spoof still run). |
| Odd name | Info | The raw nickname is longer than 12 characters or has characters that aren't letters or digits, which the vanilla name entry can't produce. |
| No user ID | Info | The player has no PlayFab user ID in the room. |

### Movement checks

Twisty compares how players move with the game's own rules. A jump can't leave faster than the game mode's jump limit, and once nothing is within reach, only gravity moves a player, so they have to fall.

Whether something is in reach is worked out from your copy of the map. So these checks only run on players in the same map area as you, at normal size, in Forest, City, Basement, Canyons, Mountains, Caves, Mines, Attic, Mall and Ranked, and not in modes with gadgets or their own movement (Super modes, Guardian, Prop Hunt, custom maps). Wind, water, gravity zones, ropes, climbables, gliders and surfaces that boost jumps are left out.

Small boosts stay hidden: about 0.7 m/s over the limit looks the same as a player moving their head. So do long arms within the game's own arm limit.

Every new flag is written to `BepInEx/LogOutput.log` with its reason, and so is a line per player who leaves with their fastest jump and longest reach. Useful when a flag looks wrong, or is missing.

### Quest cheaters

Quest players cheat in two ways: menus injected into the normal game on a **rooted** headset (ii's Quest Menu, ME Universal), and **modified APKs** installed in place of the game. Twisty can't see whether a headset is rooted or which APK it runs: nothing about that is sent to other players. What gives them away is what their game sends, and every check above looks only at that, so they all work the same on Quest players as on PC players. Menus made for Quest are also recognised by name where they leave a mark (ME Universal). A Quest cheater who only uses mods nobody else can see, such as ESP, can't be detected.

### Platform detection

1. **Photon `platform` property.** The server stamps this on each player for the current session. It is the most reliable source, but a modded client can overwrite it. The tag shows the platform without a `?`, for example `STEAM`.
2. **Account inventory markers**, used when the property is missing. `S. FIRST LOGIN` means Steam, and `FIRST LOGIN` or `game-purchase` means Oculus PC. These describe the **account's history**, not the current session: a Steam account playing on Quest still shows as Steam. The tag shows a `?`, for example `STEAM?`.
3. **Weak hints**: the platform queue of a ranked room, FPS above 125 (PC), and ranked tiers. If none of them applies, the player is assumed to be on Quest, shown as `QUEST?`.

**Pico players look the same as Quest players.** Twisty shows Pico only if the session property says so. A Quest build sideloaded on a Pico headset reports itself as Quest.

## AI

**ASK AI** on the Inspect page, or the desktop window, asks a large language model for a verdict on a player: **LIKELY CHEATING**, **SUSPICIOUS**, **PROBABLY CLEAN** or **NOT ENOUGH DATA**, followed by a short reason. It is given the player's platform, account age, FPS, ping, speed and hand reach (now and 10-second peak), how long they have been observed, and every active flag with its reason and explanation.

On the desktop window's AI tab (F2), **Who answers** picks one of two:

**Claude Code** (the easy one): if [Claude Code](https://claude.com/claude-code) is installed on this PC and signed in, pick it and choose **Haiku** (fastest) or **Sonnet** (smarter). There is no key to paste: each question runs `claude -p` once, with your Claude Code sign-in, so it counts against your Claude plan (or your Anthropic API key, if that is how Claude Code signs in). Claude Code runs with no tools, MCP servers, settings files or saved session, from an empty folder, with Twisty's own instructions. Twisty finds `claude` on its own (`~/.local/bin/claude` on Linux, also under Proton; `claude.exe` on Windows); set **Path to claude** (`AI.ClaudePath`) if it doesn't. **Test** asks a one-line question and shows the answer or what went wrong. A Haiku answer takes a couple of seconds.

**Your API endpoint**: any server that speaks the OpenAI chat-completions API works: OpenAI, OpenRouter, NVIDIA NIM, a local Ollama or LM Studio, and others. Set:

- **Base URL**, for example `https://api.openai.com/v1` or `http://localhost:11434/v1` (`/chat/completions` is added for you).
- **API key**. It is stored in **plain text** in the BepInEx config file. Leave it empty for local servers that need none.
- **Model**, for example `gpt-4o-mini`.

The AI only sees these numbers, not the game, so treat its answer like a flag: a second opinion, not proof.


## Jarvis

Jarvis is a voice assistant on a controller button (left stick click by default). Hold the button and speak, then let go; or tap it, speak, and tap it again. A small caption floats below your view: **LISTENING...**, then what it heard, then the answer, which it speaks in a voice only you hear. A new press interrupts it.

It answers in one to three short sentences and knows who is in your lobby (names, platforms, FPS and flags) and your own name, colour and outfit, so you can ask things like "who here is suspicious?" or "what does long arms mean?". It remembers the last three exchanges, and starts a fresh conversation every time you join a lobby.

- **Vision**: ask "what am I looking at?", "who's in front of me?" or "what does that sign say?". Jarvis takes a picture of your view at the moment you ask (without its own caption) and a vision model describes it. With NVIDIA NIM that model is `nvidia/nemotron-3-nano-omni-30b-a3b-reasoning` (the Ultra models can't see); elsewhere it is your AI model, which must accept images. Change it with `Jarvis.VisionModel`. The last picture sent is kept in `BepInEx/cache/Twisty/jarvis-view.jpg`, so you can check what Jarvis saw.
- **Actions**: ask "make me bright blue", "change my name to BANANA" or "put on my party hat" and Jarvis does it, the same way the game's computer and wardrobe would. Colours use the computer's 0-9 per channel. Names are letters and digits, at most 12, and the game's server checks them, so it can refuse one (Jarvis tells you). Cosmetics: only items your account owns, by name or words from the name; Jarvis asks which one when several match, and can list what you own or are wearing. Taking things off also works by kind ("take off my hat") or "everything". Turn actions off on the desktop Jarvis tab (`Jarvis.Actions`).
- **Web search**: ask about anything current or factual and Jarvis searches first. With no key it uses Wikipedia and DuckDuckGo instant answers (good for facts, not news). For full web results, add a [Tavily](https://tavily.com) key (starts with `tvly-`) or a [Brave Search API](https://brave.com/search/api/) key on the desktop Jarvis tab, or point it at your own SearXNG server. Turn it off with `Jarvis.WebSearch`.
- Vision, actions and search need an AI model that supports tool calls (OpenAI's do; on Ollama, pick a model with tool support). Without that, Jarvis still answers, just without them. With Claude Code they all work: Jarvis lists its tools to Claude and reads its pick from a JSON reply, and Claude looks at the vision picture itself.

- **Setup**: Jarvis's answers come from the AI tab's choice (your endpoint, or Claude Code). Claude Code can't hear or talk, so speech-to-text and text-to-speech always use an endpoint: the AI tab's URL and key (kept for speech when you pick Claude Code), or the Jarvis tab's own speech URL and key:
  - **NVIDIA NIM** (`https://integrate.api.nvidia.com/v1`): nothing else to set. Jarvis sees the NVIDIA address and uses NVIDIA's own hosted speech models with the same `nvapi-` key: Parakeet for speech-to-text and the Magpie voice `Magpie-Multilingual.EN-US.Aria` (`Jarvis.NvidiaVoice`; `.Mia` and `.Sofia`, or `.Jason`, `.Leo` and `.Ray` for a male voice).
  - **OpenAI and compatible servers**: `/audio/transcriptions` (model `whisper-1` by default) and `/audio/speech` (model `tts-1`, voice `fable` by default) at the same address.
  - If your chat server has no audio API (for example a local Ollama), set a separate speech URL and key on the Jarvis tab. `Jarvis.SpeechProvider` (auto, openai, nvidia, windows) overrides the detection.
  - **Offline fallback** (Windows, not Wine/Proton): when the speech service fails or doesn't answer (NVIDIA's hosted models are asked to answer within 15 s), Jarvis uses Windows' own speech recognizer and voice (System.Speech, through PowerShell) instead, so it keeps working, a little less accurately. `windows` uses only these, and nothing is sent anywhere for speech. Every Jarvis failure is also written to `BepInEx/LogOutput.log`.
- **Say it out loud** (desktop Jarvis tab, F2): type text and press **Speak** or Enter, and Jarvis's voice says it exactly as typed, without asking the AI. Only the text goes to the speech endpoint. With Jarvis in mic on, your room hears it too. **Stop** cuts it off.
- **Jarvis in mic**: turn on **JARVIS IN MIC** (menu Settings page) or "Also speak into my microphone" (desktop Jarvis tab) and the spoken answer also goes into your outgoing voice chat, in place of your microphone while it plays. This only works in a room, and if you use push-to-talk in Gorilla Tag the game only sends it while you hold that button.
- **Microphone**: in a room Jarvis listens to the same microphone audio the game's voice chat uses, so the mic is never opened twice. Outside a room, or while the game has you muted, it listens through the same microphone the camera records from (see [Recording](#recording)). Players in your room still hear you while you talk to Jarvis, unless the camera's **MUTE** is on.
- **Button clash**: if Jarvis and recording are bound to the same button, Jarvis stays off until you change one of them.

## Shield

Mod menus ship "crash", "lag" and "kick" guns. The Shield stops the ones that work on a normal player, by changing how your own game treats what it receives. Nothing is sent, and other players see nothing. It is on by default; each part can be turned off on the desktop window's **Shield** tab (F2), which also lists what was blocked this session. Whoever tried it gets the **ATTACKING YOU** flag.

- **Lag guns** flood you with hundreds of network events a second, or with broken copies of the game's own events that make its handlers fail on every one. The Shield ignores broken room (3) and signal (186) events, and after a player sends you more than 150 events in a second (`Shield.FloodLimit`; movement updates don't count, nor the first 10 s in a room) it ignores them for 3 s.
- **Prefab storms** (a Quest menu's version of a lag gun) spawn and delete networked objects without end. A normal player spawns a handful when they join; after more than 30 in a second from one player the Shield ignores their spawns for 3 s.
- **Deafen guns** send your voice chat thousands of tiny fake voice frames at once, which jams it for about half a minute. A real speaker sends about 50 a second; after more than 250 in a second from one speaker the Shield ignores their frames for 3 s (frames that arrive right after a freeze, such as a map loading, don't count). The sender is flagged when their voice connection can be matched to a player in the room.
- **Voice crash**: a crash menu sends your voice chat a fake stream format (hundreds of channels, an impossible sample rate), and Unity's audio crashes the whole game when it builds a speaker for it. The game only ever sends Opus voice, so the Shield ignores any stream format a real client couldn't send, before the game sees it.
- **Master crash** (arcade): when you join, the master sends you the arcade machine's game state and the time it was taken, and your game simulates every frame since then in one go. A cheating master sends a time years ago, so your game tries to simulate about two billion frames and freezes. A real one is about two seconds old; the Shield ignores any more than 30 s off, and caps the catch-up it lets through at 60 s of arcade time a second.
- **Crash on join and Monke Blocks crash**: when you enter a custom map or Monke Blocks, the player running it sends you its state in small pieces. A cheating one sends made-up data that is bigger than the game's buffer, so the zone never finishes loading. The Shield ignores zone data over 16 KB and block pieces over 1000 bytes, which the real game never sends.
- **Ghost, quarantine and "lag" guns** tell your game to delete another player's rig, or your own. The Shield ignores Photon Destroy events for objects that belong to someone else.
- **Guardian kick and crash**: a cheating guardian grabs you from across the map and throws you into a room trigger, or into the sky. The game only checks that the grabber is the guardian; the Shield also checks that their hand is near you.
- **Blaster, barrel and other kicks** knock you into the triggers at the map's edges that move you to another room. For 4 s after another player pushes, throws, launches or knocks you back, those triggers (and disconnect triggers) don't fire. Walk out and back in if you meant to go.
- **Crash guard**: if your position or speed becomes impossible (not a number, more than 20 km out, or above 300 m/s), the Shield lets go of whatever holds you, stops you and puts you back where you were a moment ago.

Not covered: guns that only work on other menu users (the menus' admin console), and a cheating master client changing room settings.

## Alerts

Alerts show in a corner of your view (top right by default), in the menu's glass style, on top of everything so walls don't hide them. Up to three show at once; each stays for a few seconds. They are on Twisty's UI layer, so the hand camera leaves them out of photos and videos.

- **Lobby check**: 12 seconds after you join a room (so the checks have had time to run), either who is flagged, for example `2 CHEATERS IN THIS LOBBY` with the top two players and their worst flag, or `LOBBY LOOKS CLEAN`.
- **New cheater**: a player who becomes flagged later in the room, with their worst flag and its reason. Each player alerts once per room.
- **Attack blocked**: each crash, lag or kick attempt the [Shield](#shield) blocks, for example `LAG ATTACK BLOCKED · FROM BANANAKING`. The same attack from the same player is quiet for 10 s after its alert.

Cheater and attack alerts buzz both controllers lightly (off with the menu's haptics setting). By default only **Likely** players count as flagged; you can include **Suspicious** ones. The desktop window's **Shield** tab has the settings and a **Show a test alert** button for finding the corner.

## Hand camera

Hold **X** (left hand) or **A** (right hand) for about a second; you feel two light ticks, then the camera appears in front of you, a little below eye level, in the same glass style as the menu: it pops out with a little bounce, wrapped in a soft glow that turns red and pulses while it records. Hold again, or press the **X** in its top right corner, to put it away. The **CAMERA** row on the menu's World page does the same with a button. If you've left it somewhere far away or behind you, the hold brings it back in front of you instead.

The camera is one piece with a grip built into each end. Squeeze **grip** on one to pick it up and carry it; hold both for a steadier shot, and tilt it by raising one side. Let go and it stays where it is, floating, so you can set it up and film yourself.

The screen in the middle shows a live picture; a blinking red dot and the time show while it records. Under it, four buttons choose where the picture comes from:

- **3RD**: from behind you, a little above your head, turning as you turn. **FLIP** films you from the front instead. A wall between you and the camera pulls it closer, so it never films from inside one. Set the distance with `Camera.ThirdPersonDistance` (default 1.5 m) or in the desktop window.
- **1ST**: what you see, from your eyes. SMOOTH works as a stabiliser here.
- **SELFIE**: through the camera's own lens, the one above the screen that looks at you (its preview is mirrored like a phone selfie; photos and videos are not). **FLIP** switches to the lens on the back, which films whatever the camera points at.
- **LOCK**: set the camera up in SELFIE where you want it, then press LOCK: it keeps that spot relative to you, follows you as you move and turns as you turn (but doesn't tip when you look up or down), like a camera on a selfie stick. Grip it to move it; it locks again where you let go. Press LOCK again (or SELFIE) to leave it where it is.

In 3RD and 1ST the camera itself stays wherever you left it (carry it to see the screen). 3RD, 1ST and SELFIE are remembered for next time (`Camera.Mode`); LOCK lasts until you leave it or restart the game.

The other buttons, pressed with a fingertip or clicked with the laser from either hand (point at the camera and pull the trigger):

- **SMOOTH - / +** sets how much the lens smooths out shaky movement, from OFF to 5. The preview, photos and videos all use the smoothed view.
- **FOV - / +** sets the field of view, from 20 to 110 degrees in steps of 10.
- **FLIP** turns the view around (see above).
- **MUTE** mutes you for the other players only: the room hears silence (or Jarvis, if Jarvis in mic is on), while your videos, the mic meter and Jarvis still hear you. It reads **MUTED** while on, the menu's subtitle says **MUTED FOR OTHERS**, and the desktop window's Record tab has the same switch. It isn't saved: every session starts unmuted. Use it instead of the game's own mute when you want your voice in a video.
- **MIC** turns your microphone in videos on or off (the same setting as `Recording.MicAudio`); it works while recording too. A level meter along the bottom of the screen shows your mic like OBS's mixer: green, then yellow from -20 dB and red from -9 dB, with a peak marker that holds for a moment. It shows what a video would get, and turns grey with MIC off.
- **REC** records MP4 video from the camera, with sound, through the same recorder as the desktop recording. Press it again (it reads STOP) to finish; the line under the modes says **SAVING VIDEO...** while the sound is added, then **VIDEO SAVED**. Videos are `twisty-cam-<date>.mp4` in the recording folder, with no evidence log next to them. The very first time, REC fetches ffmpeg first (see [Recording](#recording)); the line under the modes shows the progress, then press REC again. While the screen is being recorded, the camera can't start its own recording. Putting the camera away doesn't stop its recording: it keeps filming, hidden, from where you left it (in LOCK it keeps following you). Take it out again and press STOP, or stop it with the menu's REC or your record button. Put away and not recording, the camera draws nothing, so it costs no frame rate.
- **PHOTO** (or the trigger on a hand holding a grip) saves a 16:9 JPEG, 1080p by default, to `BepInEx/Twisty/Photos`, with a flash and a shutter click only you hear.

SMOOTH and FOV are saved in the config, so they stay the way you left them. The camera follows `Tablet.Scale` (the menu size).

In 3RD, SELFIE and LOCK the camera sees what the game's own third-person camera sees, so your own gorilla shows up. In 1ST it sees what your headset sees, the camera included when it's in front of you (its screen shows the picture from a moment before, so it repeats inside itself, like filming a phone's own screen).

Twisty's nametags and menu (the player checker) show in SELFIE and LOCK shots and are left out of 3RD and 1ST. Change that with `Camera.TwistyUi` or in the desktop window: never, SELFIE and LOCK (the default), or every mode. Alerts and Jarvis's caption hang in front of your eyes, so they only ever show in 1ST, and only with every mode. Everything stays on your PC: nothing reaches the game's network, and other players don't see the camera.

**Frame rate.** The camera draws the scene a second time only when it has to: its preview (30 times a second) only while the screen is in front of you and facing you, and while recording, only the frames the video keeps (30 a second by default), not every frame your headset shows. Photos and videos keep the size you set (`Camera.PhotoHeight`, `Recording.VideoHeight`) even when the game's render scale is lowered, for example by [TwistyFPS](#works-with-twistyfps).

The hold doesn't work on a hand whose X or A is also the record button or Jarvis's button, since those act the moment you press. While a hand holds the camera (or its fingertip is at the camera, pressing buttons), that hand's laser is off and its trigger is the shutter.

### Works with TwistyFPS

TwistyFPS, the frame-rate mod, lowers the game's render scale (and adapts it while you play) and switches off the game's third-person desktop camera in VR. The camera works with both: it renders its photos and videos bigger by the same factor so they come out at full size, it doesn't use the third-person camera (3RD is its own view), and it skips every render it doesn't need, which is what matters most on a weak PC. TwistyFPS's texture and shadow settings do show in photos and videos, the same as in your headset.

## Media controls

The **MEDIA** row on the World page has **<<** (previous), **PLAY/PAUSE** and **>>** (next). Nothing reaches the game's network.

- **Windows**: the buttons press the Windows media keys, so they control whatever app answers those (Spotify, a browser, and so on). Windows doesn't say what is playing, so the row only says that media keys are sent.
- **Linux (Proton)**: media keys pressed inside Proton never reach the desktop. Twisty instead starts a small helper, a Python script it writes to `BepInEx/cache/Twisty`, as a native Linux process. The helper controls players through MPRIS on the session D-Bus. The row then shows the title and artist and switches between **PLAY** and **PAUSE**. The buttons act on the player that is playing, otherwise the one used last. The helper uses only the Python 3 that ships in Steam's runtime. It starts the first time you open the World page and exits when the game closes.

## Recording

One toggle starts and stops both outputs. Use the **REC** button on the menu's Settings page, the desktop window, or a bound controller button. While recording, the menu header shows `REC m:ss`. Files go to `BepInEx/Twisty/Recordings` (change it with `Recording.Folder`).

- **Evidence log** (`twisty-<date>.jsonl`): four lines a second. Each line has every player's name, user ID, actor number, platform, position, speed, reach, FPS, ping and active flags with reasons.
- **Video** (`twisty-<date>.mp4`): the desktop view at 30 fps and 720p by default (`Recording.VideoFps`, `Recording.VideoHeight`), encoded to H.264 MP4 by [ffmpeg](https://ffmpeg.org/), with sound (below). If a video comes out upside down, set `Recording.VideoFlip` to 1 or 2.

**Sound.** Videos (the desktop's and the hand camera's) have two kinds of sound, mixed into one AAC track:

- **Game sound** (`Recording.GameAudio`, on by default): everything you hear in the game, taken from the game's own audio output.
- **Your mic** (`Recording.MicAudio`, on by default; the camera's **MIC** button): in a room, your voice as the game's voice chat picks it up, so the mic is never opened twice. Outside a room, while the game has you muted and while push-to-talk is up, the game doesn't pass your voice on, so Twisty reads the microphone itself (the game's own microphone clip if it uses Unity's, otherwise the default device, which it hands back before the game starts its recorder). To be muted for others but still in your videos, use the camera's **MUTE**. `Recording.MicVolume` (default 1) sets how loud it is against the game.

While recording, the sound goes to `<video>.game.wav` and `<video>.mic.wav`; when you stop, ffmpeg adds it to the MP4 (a few seconds, off the game's thread) and deletes the WAVs. If that fails, the video stays as it is and the WAVs stay next to it, and the desktop window's Record tab says why. The sound starts with the first video frame and gaps (a scene change, a moment while the mic switches over) are filled with silence, so it stays in sync. Nothing about the sound leaves your PC.

Video needs ffmpeg, and you don't have to install it. The first time you record and none is found (in `BepInEx/Twisty/ffmpeg`, or on PATH), Twisty downloads it once (55 MB; see the network list at the top). That first recording has only the evidence log; recordings after the download have video. The desktop window's Record tab shows the progress and has a **Get it now** button. To use your own ffmpeg instead, set `Recording.FfmpegPath`; it must be a **Windows** build, also on Linux under Proton.

If ffmpeg cannot start, the log still records, and the desktop window's Record tab shows the problem.

## Install

1. Install [BepInEx 5.4.x (x64)](https://github.com/BepInEx/BepInEx/releases) into your Gorilla Tag folder, then run the game once.
2. Download `Twisty-vX.Y.Z.dll` from [Releases](https://github.com/hoovi1234/Twisty/releases) or [the website](https://twisty.sea-tf.win/download) and copy it into `Gorilla Tag/BepInEx/plugins/`. When updating, delete the older `Twisty*.dll` first, so only one copy is loaded.
3. Start the game.

## Configuration

The settings file is `BepInEx/config/com.hoovi1234.twisty.cfg`, created on first launch. The menu changes most of these settings in game. They cover:

- **Nametags**: on/off, platform, FPS and flags shown, maximum distance, scale.
- **Detection**: low-FPS threshold (default 72; also on the menu's Settings page in steps of 4), bannable-FPS threshold (default 60), how long FPS must stay low, and the mod-properties check. Configs from 1.0.0 that still have the old default of 45 move to 72 automatically.
- **Environment**: forced time slot and forced weather. These are remembered between sessions.
- **Tablet** (the floating menu): `Scale` (menu and camera size), `Haptics`, `UiSounds` (hover and click sounds, on by default), `FollowView` (drifts back in front of you when you turn away, on by default) `Handheld` (held in a hand instead of floating, off by default) `HandLock` (a held menu turns with the hand, off by default) and `HandLockPlace` (the angle it is locked at, written when you switch HAND LOCK on).
- **Theme**: `Style` (0 Twisty, 1 Sakuraa, 2 Wood; default 0), `AccentColor` (`#RRGGBB`, default `#EB2B36`), `SakuraaAccent` and `WoodAccent` (the same for the Sakuraa and Wood themes, defaults `#B45CD6` and `#FF1E1E`) and `TextWeight` (0 normal, 1 bold, 2 heavy; default 1).
- **Desktop**: `ToggleKey` (default `F2`) and `MirrorToggleKey` (default `F3`).
- **AI**: `Provider` (0 your endpoint, 1 Claude Code), `Url`, `ApiKey` (plain text) and `Model` for the endpoint, and `ClaudeModel` (`haiku` or `sonnet`, or any model name Claude Code accepts) and `ClaudePath` (empty = find it) for Claude Code.
- **Jarvis**: `Enabled`, `Button` (0 none, 1 X, 2 A, 3 left stick, 4 right stick; default 3), `SpeakInMic`, `Volume`, `Voice`, `TtsModel`, `SttModel`, an optional separate `Url` and `ApiKey` for the speech APIs, `SpeechProvider`, `NvidiaVoice`, `NvidiaTtsUrl`, `NvidiaSttUrl`, `Language`, `Actions`, `WebSearch`, `SearchProvider` (auto, tavily, brave, searxng, wikipedia), `SearchKey` (plain text), `SearchUrl`, `Vision` and `VisionModel`.
- **Recording**: `Button` (0 none, 1 X, 2 A, 3 left stick, 4 right stick), `Log`, `Video`, `FfmpegPath`, `Folder`, `VideoFps`, `VideoHeight`, `VideoFlip`, `GameAudio`, `MicAudio` and `MicVolume` (0.25 to 4, default 1).
- **Shield**: `Enabled`, `BlockBadEvents`, `FloodLimit` (events per second per player, default 150), `BlockRemoteGrabs`, `AntiKick` and `CrashGuard`.
- **Hud**: `Enabled`, `Corner` (0 top left, 1 top right, 2 bottom left, 3 bottom right), `LobbyCheck`, `CheaterAlerts`, `AttackAlerts` and `AlertLevel` (3 likely only, 2 suspicious too).
- **Camera**: `Enabled`, `HoldSeconds` (default 1), `Fov` (degrees, default 70), `Smooth` (0 to 5, default 2), `PhotoHeight` (default 1080), `TriggerShutter`, `TwistyUi` (where nametags and the menu show in shots: 0 never, 1 SELFIE and LOCK, 2 every mode; default 1), `Folder` (photos), `Mode` (0 SELFIE, 1 1ST, 2 3RD) and `ThirdPersonDistance` (metres, default 1.5).

## Building

You need the .NET SDK (any version that can build `net472` projects; the reference assemblies come from NuGet).

```sh
dotnet build -c Release
```

`GamePath` sets where the build looks for the game's assemblies (`Gorilla Tag_Data/Managed`). By default it is the standard Steam install path on Linux or Windows. To use a different install:

```sh
dotnet build -c Release -p:GamePath="/path/to/Gorilla Tag"
```

The built DLL is copied to `Build/Twisty-vX.Y.Z.dll`, using the version in `PluginInfo.cs`. If `BepInEx/plugins` exists under `GamePath`, the DLL is also installed there as `BepInEx/plugins/Twisty.dll` (an old `BepInEx/plugins/Twisty/Twisty.dll` is removed). That name has no version, so each build replaces the last one.

## License

[MIT](LICENSE). Twisty started from [GorillaTagModTemplate](https://github.com/sirkingbinx/GorillaTagModTemplate) (also MIT).
