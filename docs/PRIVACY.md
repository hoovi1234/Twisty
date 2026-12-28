[← Twisty](../README.md)

# What leaves your PC

Apart from [sharing](#sharing), which is on by default, Twisty only reads data unless you act. It sends no RPCs, and it adds no colliders to the world. Its [Shield](SHIELD.md) changes how your own game treats some of what it receives (it ignores attacks), but it sends nothing.

## Sharing

Twisty users in the same room see each other's menu, hand camera and demo bots (see [the guide](GUIDE.md#sharing)). For that, Twisty 1.9.2 and newer sends two things over the game's own connection:

- **That you use Twisty**, and which version: a custom property on your player, called `Twisty`. Everyone in the room can read it, not only Twisty users. Mod checkers, Twisty before 1.9.2 included, list it as a mod.
- **What you have out**, only to players who have that property, and only while your menu, camera or a bot is out:
  - your theme and accent colour;
  - where your menu is, its size and which of its six pages is open;
  - where your camera is, its size, its mode, and whether it is recording;
  - for each demo bot, where it is, what it does, its colour, its made-up name and the part it plays.

What is on your menu (who you are looking at, flags, settings, the room code), what the camera sees and your recordings are **never** sent.

**SHARING** on the Settings page, the switch on the desktop window's Lobby tab, or `Share.Enabled` turns it off. Then the property is taken away, nothing is sent, and you don't see anyone else's either. Players you have muted aren't shown to you.

## Everything else that reaches the network

- **Report** and **Mute** on the Inspect page send exactly what the stump scoreboard buttons send. Nothing is sent until you press them.
- **Joined** looks up the selected player's account creation date with PlayFab's `GetAccountInfo`, once per player per session.
- **Join**, **Hop** and **Disconnect** (the menu's Lobby page and the desktop window's Lobby tab) use the game's own join-by-code, public-room join and leave calls.
- **Queue** and **game mode** (same places) are set through the game's computer, with the same calls as its QUEUE screen and a map's mode buttons, and apply when you next join. Picking a queue sends nothing. Picking a mode sends nothing either, unless you're in a party: then the game asks your party to switch, exactly as the map's mode buttons do.
- **ffmpeg download**: the first time you record video and no ffmpeg is found, Twisty downloads a Windows build of ffmpeg 6.1 (55 MB, once) from [ffbinaries on GitHub](https://github.com/ffbinaries/ffbinaries-prebuilt/releases/tag/v6.1), checks it against a fixed SHA-256, and keeps it in `BepInEx/Twisty/ffmpeg`. Only the file is requested; nothing about you or the game is sent. It never happens if you set `Recording.FfmpegPath` to your own ffmpeg.
