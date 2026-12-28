[← Twisty](../README.md)

# Guide

A client-side player checker for Gorilla Tag (BepInEx 5). It shows nametags above every player, flags signs of cheating, and adds a menu you hold in your hand, made of wooden planks with white cube buttons, that you point at and click with a laser. It can float in front of you instead, and has two other themes. The menu also lets you force the time of day and the weather (for you only), pick your queue and game mode, hop to another lobby or disconnect, and control your music.

## Controls (Quest Touch controllers, SteamVR bindings)

| Input | Action |
|---|---|
| **Y** or **B** | Opens the menu in your hand: **Y** in the left, **B** in the right. Press the same button again to put it away, or the other one to swap hands. With a **FLOATING** menu (Theme page) either button opens it in front of you, and if you've turned away from it, the press calls it back instead. |
| Point either hand at the menu (or the camera) | The laser rests on the glass with a cursor and lights up the button under it. |
| **Trigger** while pointing at the menu | Clicks the button under the cursor. You hear a soft click and feel a short vibration. On the player card, hold it and drag to spin the view. |
| **Thumbstick** of the controller you opened the menu with | Moves a cursor over the menu; that controller's **trigger** clicks. That stick doesn't turn you while the menu is out. |
| **LASER** button in the menu header | Turns player picking on or off (on by default). Pointing at the menu always works. |
| **Trigger** aimed away from the menu | Hold it to show the laser, which locks onto the player nearest to where you aim (within about 14°, and not through walls). Let go to open that player's Inspect page; let go with nobody locked to cancel. |
| Hold **X** or **A** (about a second) | Puts the camera in front of you; hold again (or press its **X** corner button) to put it away. Holding brings it back if it is far away. |
| **Grip** on a camera grip | Picks up the camera; let go and it stays there (or, locked, locks again where you let go). |
| **Trigger** on a hand holding the camera | Takes a photo. |
| Record button (off by default) | Starts or stops recording. Bind **X**, **A**, left stick click or right stick click on the menu's Settings page or in the desktop window. |
| **F2** (keyboard) | Shows or hides the desktop window. Change it with `Desktop.ToggleKey`. |
| **F3** (keyboard) | Shows or hides the clickable menu mirror. Change it with `Desktop.MirrorToggleKey`. |

## Features

- **Nametags** above every remote player, in the menu's theme, showing:
  - the player's name and colour swatch;
  - their platform (Steam / Oculus PC / Quest);
  - their reported FPS (red at 60 or below, which is bannable; amber from 61 to 71; green at 72 or above. Both thresholds are configurable), and with **SHOW HZ** the refresh rate a headset runs at, for example `88/90 FPS`;
  - a suspicion badge with the number of active flags.
- **Cheat heuristics**: low, zero or spoofed FPS, non-vanilla network packets, teleports, speed, long arms, long-distance tags, mod-menu network events (Pixelyth, Seralyth and their relatives), rig-deleting exploits, players editing other players' properties, impossibly loud sounds, cheat-menu markers and spoofed mod lists, the game's own anti-cheat reports, headset settings changed over ADB, and more (see [Detection](DETECTION.md)).
- **Menu** with six pages (its header shows the running version, for example `PLAYER CHECK · V1.9.3`). Press **Y** or **B** and it springs open in that hand: its buttons rise under the laser and squish when clicked, and a new page glides in. Set to **FLOATING** on the Theme page, it opens in front of you instead, a little below eye level, and bobs gently there; turn more than about 30° away and it drifts back in front of you (turn that off with **FOLLOW VIEW** or `Tablet.FollowView`). Point a free hand at it: the laser stops on the glass with a cursor, the button under it lights up, and the trigger clicks it, with a soft click sound (**UI SOUNDS**, `Tablet.UiSounds`; each theme has its own) and a buzz.
  - **Stick cursor**: you can also leave your hands where they are. Push the thumbstick of the controller you opened the menu with, and a white dot with a thick black outline moves over the menu, the icon strip and the player card; a light push moves it slowly. That controller's trigger clicks what it is on, or drags the player card. It goes away when you turn that hand to point with the laser again (on the floating menu), point or click with the other one, or press a button with a fingertip, and comes back when you push the stick. While the menu is out that stick doesn't turn you, but the other one still does, so open the menu with the hand you don't turn with (**Y** left, **B** right). **STICK CURSOR** on the Settings page turns it off (`Tablet.StickCursor`).
  - **Live player model**: while you inspect a player (PLAYER and LIVE tabs), a card swings out beside the menu with their gorilla, live, their name, how far away they are and the verdict. Two views, switched with the card's **VIEW** button: **3D** (the default) is a hologram of their gorilla standing in the terrain around them, in your accent colour: the ground, walls and trees are scanned with rays against the surfaces you can climb and drawn as glowing points, and a beam marks them at longer ranges. **2D** is a small camera that slowly circles them; walls between you and them are cut away. **RANGE** (CLOSE, 4 M, 10 M, 20 M) sets how much of their surroundings either view shows: at CLOSE the 2D view shows them on their own, further out it pulls back and shows the map around them. Hold the trigger on the card and drag to spin either view. When their gorilla isn't loaded the card says OUT OF SIGHT. It only works while the card shows: the camera draws 30 times a second at a small size, and the hologram rescans when they move or every few seconds. Both choices are saved (`Tablet.InspectHologram`, `Tablet.InspectRange`).
  - **Players**: everyone in the room at a glance.
  - **Inspect**, in three tabs (picking a player with the laser or on PLAYERS switches from ME to PLAYER):
    - **PLAYER**: one player's platform, account creation date ("joined", with its age, e.g. `2021-03-14 (4Y)`), FPS (now / average / 10 s minimum), ping, master client, what they changed on their headset (**ADB** and **PREDS**, see [Headset changes](#headset-changes)), and the top 3 active flags by severity with their reasons (a count shows when there are more). **DETAILS** shows every active flag one at a time (`<` / `>`), with its full reason and an explanation of what it means. **MOD PROPERTIES** gets one page per mod, with the mod's full name and the keys it set (or the full key, for a mod Twisty doesn't know), so nothing is cut short. Also **MUTE** and **REPORT** for that player (see below).
    - **LIVE**: the player's in-game speed and hand reach, now and the 10-second peak (scaled to normal player size), and the buttons they're holding: grip, trigger and thumb on each hand. These come from their finger poses, which the game syncs, so a thumb resting on a button or the stick also counts.
    - **ME**: your own FPS (now and 10-second minimum), ping, speed (now and 10-second peak), and every button you're holding (X, Y, A, B, grips, triggers and stick clicks).
  - **Lobby**: the **QUEUE** (DEFAULT, MINIGAMES, or COMPETITIVE once you've beaten the obstacle course in City) and the **MODE** your next join asks for, from the modes the map offers (CASUAL, INFECTION and the rest, plus the game's **SUPER** switch where the map has one); **HOP** to another public room or **DISCONNECT**; and what the room you're in is playing. A new pick applies when you next join, so HOP lights up and the page says **HOP TO SWITCH** while your pick differs from the room.
  - **World**: time of day and weather, media controls (see [Media controls](#media-controls)), and a **CAMERA** row: **TAKE OUT** puts the [hand camera](CAMERA.md) in front of you and **PUT AWAY** puts it away, with its state beside it (AWAY, its mode, or `REC 1:23` while it records). **BOTS** opens the [demo bots](#demo-bots).
  - **Settings**, including **SHOW HZ**, **ADB FLAG**, **UI SOUNDS**, **FOLLOW VIEW**, **STICK CURSOR** and **SHARING** (see [Sharing](#sharing)) toggles, the menu size, the record button binding and a **REC** toggle.
  - **Theme**: the look of the menu and the camera, how you hold the menu, accent colour (12 presets plus a fine hue stepper in 15° steps) and text weight (normal / bold / heavy). Changes apply instantly and are saved.
    - **The carousel** at the top picks the theme: the arrows, or a click on a side card, turn it to the next one, which applies as it comes to the middle. Each card is a small picture of the menu in that theme and its accent. **TWISTY** is the liquid glass look, with the pages as tabs along the top. **SAKURAA** is flat and dark, with blue buttons, purple selections, the pages as pink icons on a strip beside the menu, and the page's name along the bottom. **WOOD** (the default, with a red accent) has the same layout in rough-cut wooden planks with uneven edges, and white cube buttons like the ones that buy cosmetics in City: they're solid red while they're on, and flash red when you press them. Themes cover the menu, the player card, the hand camera and the nametags: glass pills, flat dark cards, or wooden signs that are painted amber or red when a player is flagged. The laser takes the accent colour, and alerts stay glass. Each theme has its own sounds too: glass ticks and bubbles, plucked strings, or knocks on wood. Each theme remembers its own accent, and **RESET** goes back to that theme's default.
    - **MENU**: **FLOATING** hovers in front of you. **HANDHELD** (the default) puts the menu in your hand: **Y** holds it in the left hand, **B** in the right; press the same button again to put it away, or the other one to swap hands. It turns to face you, unless you switch on **HAND LOCK**: then it's fixed to that hand, at the angle it had when you pressed the button, so it turns when you turn your hand. That angle is saved and used every time you open the menu, and the other hand holds it mirrored. To change it, switch **HAND LOCK** off, hold your hand the way you want it, and switch it on again. (Switched on while the menu isn't out, it takes the angle the next time the menu opens.) The menu has a solid back, with the link to Twisty in its corner. Point at the front with the other hand's laser, press its buttons with that hand's fingertip, or use the stick cursor of the hand holding it, which has no laser.
- **Full text on hover**: when a name, mod property list, flag reason or any other menu text is cut off with "…", rest the laser on it (or the mouse, on the desktop mirror). The menu darkens and a card shows the whole text until you move away. The trigger still clicks the button underneath.
- **Bold text** by default, for readability. Set the weight on the Theme page.
- **Desktop window** (press **F2** with the game window focused) with four tabs:
  - **Lobby**: join a room by code, pick the queue and game mode, hop to another public room, or disconnect. Also turns [sharing](#sharing) on or off and says how many other Twisty users are in the room.
  - **Players**: every player with full stats and flag reasons, plus mute and "show on the menu".
  - **Record**: start or stop recording, choose the outputs, set the ffmpeg path and folder, and bind a controller button. Also the hand camera's settings and its photo folder.
  - **Shield**: turn each part of the [Shield](SHIELD.md) on or off, see what it blocked this session, and set up [alerts](SHIELD.md#alerts).
- **Menu mirror** (press **F3**, or **Menu mirror** in the desktop window): the real floating menu, rendered on your monitor, and clickable with the mouse. Every page and button works the same as in VR. It also works while the menu is put away in VR: the menu then waits out of sight, far above the map, where only the mirror camera sees it.
- **Recording**: an evidence log and/or a video, started and stopped together (see [Recording](CAMERA.md#recording)).
- **Selection laser** (on by default): aim away from the menu, hold the trigger on either hand and the laser appears and locks onto the player nearest to where you aim; let go to inspect them.
- **Time & weather override**: pick any time-of-day slot and clear skies or rain. Only your own view changes, and turning the override off returns to normal server time.
- **Lobby hop**: leaves the room and joins a random public room for the map you are in (or the map selected on the game's computer), with the queue and game mode you picked, the same as walking into the map's join trigger. It can land in the same room when that is the only match.
- **Media controls**: previous, play/pause and next for the music or video playing on your computer (see [Media controls](#media-controls)).
- **Shield** against crash, lag and kick guns: it ignores event floods, broken lag/crash events, voice chat crashes and deafen floods, master arcade crashes, fake zone data, rig deletes, guardian grabs from across the map, and room triggers right after someone throws you; and it puts you back if you're thrown to an impossible place or speed (see [Shield](SHIELD.md)).
- **Alerts in VR**: a corner of your view tells you who's cheating when you join a lobby, when someone gets flagged later, and when the Shield blocks an attack (see [Alerts](SHIELD.md#alerts)).
- **Hand camera**: hold **X** or **A** for a second to take out a camera for photos and video with sound (the game and your mic). Carry it by its grips, or have it film your view (**1ST**), you from behind (**3RD**), you in your hands (**SELFIE**), or lock it to you so it follows you (**LOCK**) (see [Hand camera](CAMERA.md)).

## Headset changes

Quest players can change hidden settings on their headset over ADB (developer mode and a PC, or a tweaking app). The game tells everyone in the room which of them aren't the default, and the PLAYER tab shows it:

- **ADB**: the refresh rate their headset runs at, then the changed settings, for example `72 HZ · PREDICTION TIME, SWAP INTERVAL`, or `NONE`.
- **PREDS**: `CHANGED` when that includes how far ahead the headset guesses where their hands are (prediction time, or phase sync prediction), otherwise `DEFAULT`.

The settings that change how someone moves also raise the **ADB TWEAKS** flag (see [Detection](DETECTION.md#headset-changes)); **ADB FLAG** on the Settings page turns that off. The desktop window's Players tab shows the same.

**PC players show `N/A`**: their game never says anything about this. So predictions added by a mod on PC don't show, and no mod checker can measure them reliably (see [why](DETECTION.md#headset-changes)).

## Report and mute

Open a player on the Inspect page (tap them on PLAYERS, or hold the trigger, aim at them and let go).

- **MUTE** mutes their voice for you, and **MUTED** unmutes them. The game remembers this across sessions, the same as a scoreboard mute, and any stump scoreboard shows the same state.
- **REPORT** opens a menu with **CHEATING**, **TOXICITY** and **HATE SPEECH**. Each one sends the game's own report once per player per room, and then reads **SENT**. Reports made on a stump scoreboard count too, so the same category is never sent twice.

Twisty uses the player's line on a loaded scoreboard when there is one, so the result matches pressing the scoreboard buttons. On maps without a scoreboard, it calls the game's own report and mute code directly.

A flag on its own is not proof (see [Detection](DETECTION.md)). Report what you saw the player do.

## Demo bots

**BOTS** on the World page spawns pretend gorillas, to show someone what Twisty does without pointing it at a real player. Only you and other Twisty users in the room can see them (see [Sharing](#sharing)); for everyone else there is nothing there.

- **SPAWN** puts one in front of you, up to 6 at a time. **REMOVE ALL** clears them.
- Pick a bot in the list to manage it:
  - **STAND**, **WAVE**, **WALK**, **FOLLOW** (it comes along with you) or **FLY** (it circles in the air, like a fly mod).
  - **CLEAN**, **SUSPICIOUS** or **CHEATER** is what Twisty says about it. The flags are pretend, and their reasons start with "Demo bot".
  - **COLOUR** changes its fur, **BRING HERE** puts it in front of you, **REMOVE** takes it away, and **INSPECT** opens it on the Inspect page.

Bots get nametags, show in the player lists and can be picked with the laser, like players. Their FPS, ping and platform are made up. They can't be reported or muted, and lobby checks and the evidence log leave them out. They have no colliders, so you can walk through them, and they are gone when you close the game.

## Sharing

From version 1.9.2, Twisty users in the same room see each other's:

- **Menu**, in the hand that holds it (or floating), in its owner's theme and accent colour, open on the page they are on. It says whose it is. What is on the page is not shown: names, numbers and settings are plain bars.
- **Hand camera**, in the same theme, with the mode it is in. The screen stays dark, but it glows red and shows a blinking red light while they record.
- **Demo bots**, walking, waving and flying as they do for their owner. INSPECT says whose they are. Only their owner can manage them, and at most 12 of other people's show at once.

You can't click someone else's menu or camera, and players without Twisty see none of this. Both of you need 1.9.2 or newer with **SHARING** on (Settings page, or the desktop window's Lobby tab; on by default). It works by telling the room that you use Twisty, so turn it off if you'd rather not: [what is sent](PRIVACY.md#sharing). Muting a player hides theirs.

## Media controls

The **MEDIA** row on the World page has **<<** (previous), **PLAY/PAUSE** and **>>** (next). Nothing reaches the game's network.

- **Windows**: the buttons press the Windows media keys, so they control whatever app answers those (Spotify, a browser, and so on). Windows doesn't say what is playing, so the row only says that media keys are sent.
- **Linux (Proton)**: media keys pressed inside Proton never reach the desktop. Twisty instead starts a small helper, a Python script it writes to `BepInEx/cache/Twisty`, as a native Linux process. The helper controls players through MPRIS on the session D-Bus. The row then shows the title and artist and switches between **PLAY** and **PAUSE**. The buttons act on the player that is playing, otherwise the one used last. The helper uses only the Python 3 that ships in Steam's runtime. It starts the first time you open the World page and exits when the game closes.
