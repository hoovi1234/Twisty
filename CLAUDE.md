# CLAUDE.md

This file provides guidance to Claude Code (claude.ai/code) when working with code in this repository.

Twisty is a client-side BepInEx 5 mod for Gorilla Tag (Unity, `net472`, C# `latest`, nullable enabled).

## Build

- `dotnet build -c Release`. Game assemblies are referenced from `$(GamePath)/Gorilla Tag_Data/Managed` (default: the Steam path on Linux/Windows, override with `-p:GamePath=...`). `Assembly-CSharp` is publicized, so private game members are accessible directly.
- Every build copies the DLL to `Build/Twisty-v<version>.dll` (version read from `PluginInfo.cs` by `Directory.Build.targets`) **and installs it into the game as `BepInEx/plugins/Twisty.dll`** (the plugins folder itself, as the user wants; an old `plugins/Twisty/Twisty.dll` is removed so only one copy loads) when the plugins folder exists. Keep the installed name unversioned so updates replace it.
- There are no tests and the game can't be run from here. .NET analyzers and code style are enforced at build time (`.editorconfig`; a few CA rules are off on purpose), so a warning-free build is the only automated check. Say so when reporting changes.
- No decompiler is installed. To check a game API, read type/member metadata from `obj/Release/net472/publicized/Assembly-CSharp.dll` with a small `System.Reflection.Metadata` tool in the scratchpad; don't install tools.

## Conventions

- Everything runs on the main thread. Per-frame and refresh code must not allocate: use cached values, `TMP SetText("{0}", n)`, and only rewrite text or colour when the value changed (pages and nametags compare cached state; `PlayerInfo.Version` bumps on change).
- Wrap Unity callbacks in try/catch and report with `Log.Once(key, ex)` so a broken callback never spams the log.
- UI sizes are metres in parent-local space, faces look toward -Z, and label `fontSize` is cm of cap height (see `UIKit` remarks). Nothing in the mod adds colliders; buttons hit-test in code.
- Render bands: nametags and the Jarvis caption are band 0, the tablet band 1 (`TabletBand`), overlays on the tablet band 2 (`OverlayBand`, used by `TextPeek`); the laser draws over all. A new overlay goes under an `OverlayBand` root.
- Draw order comes from render queues, not depth: create panels with `UIKit.Panel` / `GlassButton.Create` under their parent so nesting depth is counted, and change them with `UIKit.SetPanelTone` / `SetPanelSize`, never `sharedMaterial`.
- Theme colours: use `GlassTheme` tones and `Text` / `TextDim`; accent-derived colours update live through `GlassTheme.ApplyAccent`. Danger / Ok / Warn and the FPS colours are status colours and must not follow the accent.
- The Shield (`Protection/`, hooks in `Patches/ShieldPatches.cs`) is the one place that changes game behaviour on purpose: it drops incoming attack events (`EventFirewall`, a prefix on `LoadBalancingClient.OnEvent` that runs for every event, so it must stay allocation-free), far guardian grabs, room triggers just after a push, voice streams whose format isn't valid Opus (`VoiceGuard`; voice runs on a second `LoadBalancingClient` with its own actor numbers, so the firewall only handles `PhotonNetwork.NetworkingClient`), and resets impossible player states (`CrashGuard`). Every hook fails open. It never sends anything.
- VR alerts (`UI/Hud.cs`) are glass toasts parented to `Camera.main`, drawn over everything with copies of the UI materials (`_ZTest` / `unity_GUIZTestMode` Always, queue +150). Shield blocks reach it through `Shield.Blocked`, which fires per blocked event, so its handler must stay cheap and rate-limited.
- Photon events are watched read-only in `Players/MenuEventWatch.cs` (`EventReceived`); it only reacts to mod-menu codes and PUN destroy events, so check a code against the game's own (`RaiseEvent` callers in Assembly-CSharp) before adding one. Known mod property keys live in `Players/ModCatalog.cs`.
- New detection: add a `Suspicion` bit and update `SuspicionInfo` (`All`, `Count`, `SeverityOf`, `Label`, `Describe`), the Inspect page's `DisplayOrder`, and the README flag table. A detection is a signal, not proof; keep thresholds conservative.
- Wardrobe changes use the three-argument `PressWardrobeItemButton` (it redraws the rig and syncs); the two-argument overload only edits the saved set.
- Report and mute go through the game's own scoreboard code (`Players/Moderation.cs`), and Jarvis's colour, name and cosmetic actions through the computer's and wardrobe's own code (`Jarvis/JarvisActions.cs`: owned cosmetics only, the server name check); don't send custom RPCs or Photon properties. The README states exactly what reaches the network; keep it accurate.
- The desktop tablet mirror is the real tablet seen by an extra camera (`TabletController.SyncMirror`, culling only `GlassTheme.Layer` in a thin depth slab); while closed in VR the tablet is parked far above the map. Mouse clicks go through `TabletController.MirrorPointer` to the same `GlassButton`s, so don't build a separate desktop copy of tablet UI.
- The desktop window (`UI/DesktopMenu.cs`) is IMGUI and reads keys from `Event.current`, not `UnityEngine.Input`; keep it that way so it works with either input backend.
- The AI tab's **Claude Code** choice (`Ai/ClaudeCode.cs`) runs the player's `claude -p` once per question (no tools, MCP, settings or session; Twisty's system prompt; stream-json in, the `result` event out). Under Wine it goes through the embedded `run.sh` with job files, like the media helper; `Utilities/Wine.cs` has the Wine detection, Linux paths and argument quoting. Jarvis's tools become a JSON reply schema there (`ChatClaude`). Speech never goes to Claude Code.
- `Ai/AiClient.cs` and `Jarvis/JarvisController.cs` must not send user IDs or the room code in text; the README promises that. The one exception, stated there, is a Jarvis vision picture (`Jarvis/ViewCapture.cs`): it is the player's view, sent only when the model calls `look`.
- Jarvis reads and writes the mic through `VoiceTap`, a pre-processor on the game's own Photon voice stream (`NetworkSystem.localRecorder.Voice`); `Process` runs on Photon's audio thread, so it must never throw or block. Don't open Unity's `Microphone` while the game's recorder uses it.
- The project references the game's `netstandard.dll` (Unity's audio module needs 2.1). Unity methods with `Span` overloads (e.g. `AudioClip.GetData/SetData`) don't compile against the .NET Framework mscorlib: use the `AudioClip.Create` reader callback or reflection.
- The hand camera (`HandCam/`) is built like the tablet (glass panels under a `TabletBand` root, buttons pressed through `UI/ButtonPresser.cs`) and renders with its own `Camera` copying the game's third-person culling mask, minus `LCKHide` and `GlassTheme.Layer`. Its REC goes through `Recorder.StartRecording(fromCamera: true)` and `Recorder.CameraSource`; camera frames need the vertical flip that screen captures don't. The camera is world-placed, not tied to a hand: grip on a side handle carries it (one or two hands, offsets re-captured in `Regrab` when hands change), and it stays put when released.
- Recording (`Recording/Recorder.cs`): video frames go GPU readback → background thread → ffmpeg stdin. Never block the main thread on ffmpeg (stopping is finished on a background thread). Players on Linux run the game under Proton, so ffmpeg is a Windows executable there. With no ffmpeg found, `Recording/FfmpegSetup.cs` downloads a pinned Windows build (URL + SHA-256 constants; update both together) to `BepInEx/Twisty/ffmpeg`; the README's network list states this.

## Releases

- Commit directly to `main`.
- Bump `Constants.Version` in `PluginInfo.cs`, update the README, commit as `vX.Y.Z: <summary>`, tag `vX.Y.Z`, push, then `gh release create vX.Y.Z Build/Twisty-vX.Y.Z.dll` with notes in the format of earlier releases (changes, install steps that say to delete older `Twisty*.dll`, SHA-256 of the DLL).
