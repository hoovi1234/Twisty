[← Twisty](../README.md)

# Jarvis and the AI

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
- **Microphone**: in a room Jarvis listens to the same microphone audio the game's voice chat uses, so the mic is never opened twice. Outside a room, or while the game has you muted, it listens through the same microphone the camera records from (see [Recording](CAMERA.md#recording)). Players in your room still hear you while you talk to Jarvis, unless the camera's **MUTE** is on.
- **Button clash**: if Jarvis and recording are bound to the same button, Jarvis stays off until you change one of them.
