[← Twisty](../README.md)

# Hand camera and recording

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

## Recording

One toggle starts and stops both outputs. Use the **REC** button on the menu's Settings page, the desktop window, or a bound controller button. While recording, the menu header shows `REC m:ss`. Files go to `BepInEx/Twisty/Recordings` (change it with `Recording.Folder`).

- **Evidence log** (`twisty-<date>.jsonl`): four lines a second. Each line has every player's name, user ID, actor number, platform, position, speed, reach, FPS, ping and active flags with reasons.
- **Video** (`twisty-<date>.mp4`): the desktop view at 30 fps and 720p by default (`Recording.VideoFps`, `Recording.VideoHeight`), encoded to H.264 MP4 by [ffmpeg](https://ffmpeg.org/), with sound (below). If a video comes out upside down, set `Recording.VideoFlip` to 1 or 2.

**Sound.** Videos (the desktop's and the hand camera's) have two kinds of sound, mixed into one AAC track:

- **Game sound** (`Recording.GameAudio`, on by default): everything you hear in the game, taken from the game's own audio output.
- **Your mic** (`Recording.MicAudio`, on by default; the camera's **MIC** button): in a room, your voice as the game's voice chat picks it up, so the mic is never opened twice. Outside a room, while the game has you muted and while push-to-talk is up, the game doesn't pass your voice on, so Twisty reads the microphone itself (the game's own microphone clip if it uses Unity's, otherwise the default device, which it hands back before the game starts its recorder). To be muted for others but still in your videos, use the camera's **MUTE**. `Recording.MicVolume` (default 1) sets how loud it is against the game.

While recording, the sound goes to `<video>.game.wav` and `<video>.mic.wav`; when you stop, ffmpeg adds it to the MP4 (a few seconds, off the game's thread) and deletes the WAVs. If that fails, the video stays as it is and the WAVs stay next to it, and the desktop window's Record tab says why. The sound starts with the first video frame and gaps (a scene change, a moment while the mic switches over) are filled with silence, so it stays in sync. Nothing about the sound leaves your PC.

Video needs ffmpeg, and you don't have to install it. The first time you record and none is found (in `BepInEx/Twisty/ffmpeg`, or on PATH), Twisty downloads it once (55 MB; see [What leaves your PC](PRIVACY.md)). That first recording has only the evidence log; recordings after the download have video. The desktop window's Record tab shows the progress and has a **Get it now** button. To use your own ffmpeg instead, set `Recording.FfmpegPath`; it must be a **Windows** build, also on Linux under Proton.

If ffmpeg cannot start, the log still records, and the desktop window's Record tab shows the problem.
