[← Twisty](../README.md)

# Settings file and building

## Configuration

The settings file is `BepInEx/config/com.hoovi1234.twisty.cfg`, created on first launch. The menu changes most of these settings in game. They cover:

- **Nametags**: on/off, platform, FPS and flags shown, maximum distance, scale.
- **Detection**: low-FPS threshold (default 72; also on the menu's Settings page in steps of 4), bannable-FPS threshold (default 60), how long FPS must stay low, and the mod-properties check. Configs from 1.0.0 that still have the old default of 45 move to 72 automatically.
- **Environment**: forced time slot and forced weather. These are remembered between sessions.
- **Tablet** (the menu): `Scale` (menu and camera size), `Haptics`, `UiSounds` (hover and click sounds, on by default), `StickCursor` (the thumbstick of the controller you opened the menu with moves a cursor on it, on by default), `FollowView` (a floating menu drifts back in front of you when you turn away, on by default), `Handheld` (held in a hand instead of floating, on by default), `HandLock` (a held menu turns with the hand, off by default) and `HandLockPlace` (the angle it is locked at, written when you switch HAND LOCK on).
- **Theme**: `Style` (0 Twisty, 1 Sakuraa, 2 Wood; default 2), `AccentColor` (`#RRGGBB`, default `#EB2B36`), `SakuraaAccent` and `WoodAccent` (the same for the Sakuraa and Wood themes, defaults `#B45CD6` and `#EB2B36`) and `TextWeight` (0 normal, 1 bold, 2 heavy; default 1).
- **Desktop**: `ToggleKey` (default `F2`) and `MirrorToggleKey` (default `F3`).
- **AI**: `Provider` (0 your endpoint, 1 Claude Code), `Url`, `ApiKey` (plain text) and `Model` for the endpoint, and `ClaudeModel` (`haiku` or `sonnet`, or any model name Claude Code accepts) and `ClaudePath` (empty = find it) for Claude Code.
- **Jarvis**: `Enabled`, `Button` (0 none, 1 X, 2 A, 3 left stick, 4 right stick; default 3), `SpeakInMic`, `Volume`, `Voice`, `TtsModel`, `SttModel`, an optional separate `Url` and `ApiKey` for the speech APIs, `SpeechProvider`, `NvidiaVoice`, `NvidiaTtsUrl`, `NvidiaSttUrl`, `Language`, `Actions`, `WebSearch`, `SearchProvider` (auto, tavily, brave, searxng, wikipedia), `SearchKey` (plain text), `SearchUrl`, `Vision` and `VisionModel`.
- **Recording**: `Button` (0 none, 1 X, 2 A, 3 left stick, 4 right stick), `Log`, `Video`, `FfmpegPath`, `Folder`, `VideoFps`, `VideoHeight`, `VideoFlip`, `GameAudio`, `MicAudio` and `MicVolume` (0.25 to 4, default 1).
- **Shield**: `Enabled`, `BlockBadEvents`, `FloodLimit` (events per second per player, default 150), `BlockRemoteGrabs`, `AntiKick` and `CrashGuard`.
- **Hud**: `Enabled`, `Corner` (0 top left, 1 top right, 2 bottom left, 3 bottom right), `LobbyCheck`, `CheaterAlerts`, `AttackAlerts` and `AlertLevel` (3 likely only, 2 suspicious too).
- **Share**: `Enabled` (Twisty users in the same room see each other's menu, camera and demo bots; on by default, see [what is sent](PRIVACY.md#sharing)).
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
