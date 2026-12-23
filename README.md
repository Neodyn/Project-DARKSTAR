<p align="center">
    <img src="docs/images/darkstar2.jpg" width="480" alt="D.A.R.K.S.T.A.R.">
</p>

# D.A.R.K.S.T.A.R.

**D**igital **A**ssistant for **R**adio **K**eyword-activated **S**peech **T**ranscription **A**nd **R**esponse

*🇩🇪 [Diese Seite auf Deutsch](README.de.md)*

A voice-controlled radio assistant for [DCS World](https://www.digitalcombatsimulator.com/) that joins a [DCS-SimpleRadio-Standalone](https://github.com/ciribob/DCS-SimpleRadio-Standalone) (SRS) server as an external AWACS-mode client.

A pilot keys up on a monitored frequency, says the wake word and asks something — the bot transcribes it, works out an answer, and transmits it back in a synthetic voice.

> *"Overlord, bogey dope."*
> *"Enfield 1-1, this is Overlord… Bogey, bearing zero, niner, zero, thirty five miles, twenty two thousand, hot, group of two, type MiG-29."*

## 📖 Documentation

**Everything is in the manual — installation, every setting, radio usage, troubleshooting:**

### → **[Full manual (English)](docs/manual-en.md)** · **[Vollständiges Handbuch (Deutsch)](docs/manual-de.md)**

**For your pilots:** a three-page handout of every call they can make — [kneeboard & handout](docs/kneeboard/README.md), ready to drop into DCS or print.

Reference material: [configuration fields](docs/configuration.md) · [config editor](docs/gui.md) · [building the installer](docs/building-the-installer.md) · [contributing](docs/contributing.md) · [changelog](docs/changelog.md)

## Features

| | |
|---|---|
| 🎙️ **Offline wake word** | [Vosk](https://alphacephei.com/vosk/) transcribes locally and watches for your keyword. No account, no per-request cost, no audio leaving the machine for this step. |
| 📈 **Accuracy you can measure** | Proper anti-alias filtering on the detector's audio, plus `--test-hotword` to replay real recordings and count hits and misses instead of guessing. |
| 🗣️ **Built for non-native speakers** | A wake word can accept the spellings the recognizer really produces ("over lord" for "Overlord"), and `--suggest-variants` works that list out of your own recordings — flagging any variant that would cause false triggers. |
| 🛰️ **Answers from the live mission** | "bogey dope", "picture", "threat check" and "alpha check" answered from real DCS data via [DCS-gRPC](https://github.com/DCS-gRPC/rust-server) — BRAA with aspect from the pilot's own aircraft, or bullseye format. |
| 🤝 **Where's my flight?** | Optional, off by default: the position of another human player on your own side, measured from your aircraft. Never AI, never the other coalition, and never for a caller whose side can't be determined. |
| ✅ **Radio check that tells you something** | "Loud and clear" on every frequency, and — with mission data — whether the bot actually has you on scope. Answers before anything else can go wrong. |
| 🛫 **Runway in use, ATIS and taxi** | Live wind, temperature and pressure, plus the runway end the wind actually favours; taxi instructions to that runway or to a free stand, from DCS's own taxiway networks — and, if you like, a tower that says "airborne, contact Overlord" after takeoff and "welcome back" after landing, all by itself. |
| 🎯 **Ground targets with coordinates** | "High value target near waypoint three": the most dangerous ground target the mission marks, or SAM site, near the pilot, a waypoint or along the route — coordinates in the format the pilot's aircraft takes (MGRS, DDM or DMS), spoken and on screen. Off by default. |
| ⭕ **Threat circle** | A pilot arms a watch that flies with them ("threat circle forty miles") and gets warned the moment a hostile enters it. |
| 📻 **Several radios at once** | Each frequency with its own wake word, callsign, **voice**, conversation **and job** — tactical on the AWACS frequency, runway and ATIS on the tower. Three radios sound like three people — and every voice can be heard in the config editor before it goes on the air. Call the wrong one and you get sent to the right one. |
| 🤔 **Asks instead of guessing** | A request it was not sure of is not answered but asked back — "say again, did you request bogey dope?" — and carried out on "affirm". The transcriber is told the callsigns and airfields in play, misspelled radio words and near-miss callsigns are corrected, answers say what was understood — and what it keeps mishearing becomes a correction in one click. |
| 💬 **Fixed phrases or free answers** | Known question/answer pairs served directly; anything else goes to Google Gemini, or is refused — your choice. |
| 🔒 **Transcribe in the cloud or on the machine** | Google Gemini by default; `SpeechEngine = "Whisper"` runs it locally instead — no key, no quota, no player's voice leaving the PC. |
| 🎯 **Realistic sensor gating** | Report only what a configured AI AWACS actually detects, or everything in the mission. |
| ⌨️ **Requests from the chat** | `@Overlord picture` typed into the DCS chat gets the same answer as the radio call. A small server hook hides the line from everybody else — the way in for a pilot whose microphone or accent isn't working. |
| 🎡 **Radio wheel** | A small program for the pilot's PC draws the calls as a wheel over DCS: open it with a key or a HOTAS button, pick with the hat or the number keys — position and ground targets, threat circle radius and airfield calls in their own sub-wheels — and the request goes out through the chat. Greys out what the server would not answer, `Enter` repeats the last call. Click-through, never takes the focus. |
| 🛡️ **Coalition aware** | Can ignore the opposing side entirely, the way a real radio net would. |
| 🖥️ **Config editor** | Desktop GUI for every setting, with a search (Ctrl+K) and a setup checklist, a DCS-gRPC connection test, a read-only mission data explorer, one-click Windows Service management, profiles, backup and restore of the whole setup, and a dark and a light theme. |
| 🪶 **A handout for your pilots** | Three kneeboard pages, English and German, with every call in the words to say it, what it does and what the answer sounds like — [PNGs for `Saved Games\DCS\Kneeboard\` and a PDF to print](docs/kneeboard/README.md). |
| 📦 **One-file installer** | A `Setup.exe` that installs every runtime dependency on a bare Windows machine. |

## Installation

1. Download **`DARKSTAR-Setup-<version>.exe`** from the [Releases](../../releases) page. (Pilots who want the radio wheel get `DARKSTAR-Wheel-Setup-<version>.exe` instead.)
2. Run it — it installs the bot, the config editor, a speech model and every missing runtime, and writes a `config.json` already pointing at the model and at your SRS installation.
3. Open the config editor — it starts on a setup checklist — fill in your SRS server, radios and Gemini API key, save, start.

Step by step, with everything that can go wrong: **[manual, chapter 3](docs/manual-en.md#3-installation)**.

## Requirements

| | Needed for | Notes |
|---|---|---|
| **Windows** | everything | Replies use `DCS-SR-ExternalAudio.exe` and Windows TTS voices — or Piper's natural neural voices, downloaded with one click in the config editor. |
| **SRS server** | everything | Including its `ExternalAudio\DCS-SR-ExternalAudio.exe`, which the bot transmits through — the installer finds it for you. |
| **[Gemini API key](https://aistudio.google.com/apikey)** | transcription, free answers | Free tier is enough for testing and small groups. Not needed if you transcribe locally — see the row below. |
| **[Whisper model](https://huggingface.co/ggerganov/whisper.cpp)** *(optional)* | transcription, locally | The alternative to the key: `SpeechEngine = "Whisper"`, no account, no quota, nothing leaves the machine. Freely worded replies are off with it. |
| **[Vosk model](https://alphacephei.com/vosk/models)** | wake word | Comes with the installer. Offline, free, no account. |
| .NET 8 Desktop Runtime, VC++ Redistributable, WebView2 | running the bot and GUI | **Installed automatically** by the installer if missing. |
| **[DCS-gRPC](https://github.com/DCS-gRPC/rust-server)** | tactical replies, threat circle | Optional. Without it, everything else still works. |
| [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0) + Visual Studio 2022 | building from source only | Not needed to *use* the bot. |

## Project structure

```
src/
  ├── Darkstar.Bot/          The bot: SRS connection, audio, wake word, replies (builds Darkstar.exe)
  ├── Darkstar.Core/         Shared library: config, phrases, logging, DCS-gRPC, service management
  ├── Darkstar.Gui/          Config editor (Blazor Hybrid over WPF)
  ├── Darkstar.Tests/        The test suite - dotnet run --project src/Darkstar.Tests
  └── Darkstar.Wheel/        The radio wheel for the player's PC (builds Darkstar.Wheel.exe)
dcs/Scripts/Hooks/           DCS hooks: the chat bridge for the server, the wheel's for the player
dcs/Missions/TaxiCheck/      Empty missions, one per map, for Darkstar.exe --taxi-check
tools/taxi-check-missions/   The script that writes them (Python, standard library only)
installer/                   Inno Setup script for the distributable Setup.exe
docs/                        All documentation, with images/ and the kneeboard/
.github/workflows/           Builds and tests every push
build-installer.ps1          Builds the Setup.exe (Release, dependencies, speech model, one command)
setup-dev-environment.ps1    Sets up a development machine
```

### Running the tests

```powershell
dotnet run --project src/Darkstar.Tests
```

Prints a readable transcript and exits 0 when everything held. It needs no SRS server, no DCS, no
Gemini key and no speech model — the assertions are about arithmetic, spoken sentences, and whether
the code and the documentation still agree with each other.

Every project sits in its own folder under `src/`, and none above another — a project placed above another gets the other's sources compiled into it, which fails with errors that name nothing relevant. The root holds no code at all, and a test asserts that.

## License

GPL-3.0 — see [LICENSE](LICENSE).
