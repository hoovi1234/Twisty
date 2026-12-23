[← Twisty](../README.md)

# Shield and alerts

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
- **Attack blocked**: each crash, lag or kick attempt the [Shield](SHIELD.md) blocks, for example `LAG ATTACK BLOCKED · FROM BANANAKING`. The same attack from the same player is quiet for 10 s after its alert.

Cheater and attack alerts buzz both controllers lightly (off with the menu's haptics setting). By default only **Likely** players count as flagged; you can include **Suspicious** ones. The desktop window's **Shield** tab has the settings and a **Show a test alert** button for finding the corner.
