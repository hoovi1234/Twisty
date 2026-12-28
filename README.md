<p align="center">
  <img src="docs/images/banner.webp" alt="Twisty: see who's really in your lobby. The menu in its three themes, Sakuraa, Twisty and Wood." width="100%">
</p>

<p align="center">
  A player checker for Gorilla Tag. Free, open source, only on your side.
</p>

<p align="center">
  <a href="https://github.com/hoovi1234/Twisty/releases/latest"><img src="docs/images/button-download.webp" alt="Download" width="200"></a>
  <a href="https://twisty.sea-tf.win"><img src="docs/images/button-website.webp" alt="Website" width="200"></a>
  <a href="docs/GUIDE.md"><img src="docs/images/button-guide.webp" alt="Guide" width="200"></a>
</p>

## Spot cheaters at a glance

<p align="center">
  <a href="docs/DETECTION.md"><img src="docs/images/nametags.webp" alt="Nametags in the three themes: clean, suspicious (amber, with a flag count) and likely cheating (red)" width="100%"></a>
</p>

Name, platform and FPS over every player. The number counts their flags. A flag is a signal, [not proof](docs/DETECTION.md).

## Pick your look

<table>
  <tr>
    <td align="center" width="33%"><a href="docs/images/theme-twisty.webp"><img src="docs/images/theme-twisty.webp" alt="The player list in the Twisty theme: red glass"></a><br><b>TWISTY</b></td>
    <td align="center" width="33%"><a href="docs/images/theme-sakuraa.webp"><img src="docs/images/theme-sakuraa.webp" alt="The player list in the Sakuraa theme: flat and dark, with blue buttons"></a><br><b>SAKURAA</b></td>
    <td align="center" width="33%"><a href="docs/images/theme-wood.webp"><img src="docs/images/theme-wood.webp" alt="The player list in the Wood theme: planks with white cube buttons"></a><br><b>WOOD</b></td>
  </tr>
</table>

<sub>Pictures are drawn from the mod's own shapes and colours, not in-game screenshots. Only in pre-releases: seeing other Twisty users' menu, camera and demo bots (1.9.2), and headset changes (1.9.3).</sub>

## What's inside

<table>
  <tr>
    <td align="center" valign="top" width="33%"><a href="docs/GUIDE.md#features"><img src="docs/images/icon-inspect.webp" alt="" width="72"></a><br><b>Inspect</b><br>Any player as a live hologram, with their stats</td>
    <td align="center" valign="top" width="33%"><a href="docs/DETECTION.md"><img src="docs/images/icon-flag.webp" alt="" width="72"></a><br><b>Flags</b><br>FPS, movement, menus and exploits, with reasons</td>
    <td align="center" valign="top" width="33%"><a href="docs/SHIELD.md"><img src="docs/images/icon-shield.webp" alt="" width="72"></a><br><b>Shield</b><br>Ignores crash, lag and kick guns</td>
  </tr>
  <tr>
    <td align="center" valign="top"><a href="docs/CAMERA.md"><img src="docs/images/icon-camera.webp" alt="" width="72"></a><br><b>Hand camera</b><br>Selfie, first person, third person, or locked to you</td>
    <td align="center" valign="top"><a href="docs/CAMERA.md#recording"><img src="docs/images/icon-record.webp" alt="" width="72"></a><br><b>Recording</b><br>Video with sound, plus an evidence log</td>
    <td align="center" valign="top"><a href="docs/GUIDE.md#headset-changes"><img src="docs/images/icon-headset.webp" alt="" width="72"></a><br><b>Headset changes</b><br>Swap interval, predictions and other ADB tweaks on Quest</td>
  </tr>
  <tr>
    <td align="center" valign="top"><a href="docs/GUIDE.md#features"><img src="docs/images/icon-lobby.webp" alt="" width="72"></a><br><b>Lobby</b><br>Hop, join by code, pick queue and mode</td>
    <td align="center" valign="top"><a href="docs/GUIDE.md#features"><img src="docs/images/icon-world.webp" alt="" width="72"></a><br><b>World</b><br>Time, weather, music and demo bots, just for you</td>
    <td align="center" valign="top"><a href="docs/GUIDE.md#features"><img src="docs/images/icon-theme.webp" alt="" width="72"></a><br><b>Your way</b><br>In your hand or floating, in any accent colour</td>
  </tr>
</table>

## Controls

| Press | To |
|---|---|
| **Y** or **B** | Open the menu |
| **Trigger** at the menu | Click |
| **Stick** of the hand that opened it | Move a cursor on the menu; that hand's trigger clicks |
| **Trigger** at a player | Inspect them |
| Hold **X** or **A** | Take out the camera |
| **F2** / **F3** | Desktop window / menu on your monitor |

## Install

1. Install [BepInEx 5.4.x (x64)](https://github.com/BepInEx/BepInEx/releases) into your Gorilla Tag folder and run the game once.
2. Put the DLL from [Releases](https://github.com/hoovi1234/Twisty/releases) or [the website](https://twisty.sea-tf.win/download) in `Gorilla Tag/BepInEx/plugins/`. Delete any older `Twisty*.dll` first.
3. Start the game.

## Privacy

Twisty sends no RPCs. From 1.9.2, Twisty users in a room see each other's menu, camera and demo bots, so it tells the room that you use Twisty; **SHARING** on the Settings page turns that off. Features like Report send something only when you use them: **[see exactly what](docs/PRIVACY.md)**.

## Credits

Showing Quest headset changes, warning about them, and the refresh rate on nametags are ideas from **Sakuraa Casting Mod**. Twisty's versions are written from scratch: none of its code or files are in here. Twisty is a separate project, not made or endorsed by its author.

## More

[Guide](docs/GUIDE.md) · [Detection](docs/DETECTION.md) · [Shield and alerts](docs/SHIELD.md) · [Camera and recording](docs/CAMERA.md) · [Settings and building](docs/CONFIG.md)

<sub>[MIT](LICENSE). Twisty started from [GorillaTagModTemplate](https://github.com/sirkingbinx/GorillaTagModTemplate) (also MIT).</sub>
