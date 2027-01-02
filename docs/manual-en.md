# D.A.R.K.S.T.A.R. — Complete manual

*Deutsche Fassung: **[manual-de.md](manual-de.md)***

**D**igital **A**ssistant for **R**adio **K**eyword-activated **S**peech **T**ranscription **A**nd **R**esponse — a voice-controlled radio assistant for [DCS World](https://www.digitalcombatsimulator.com/) that joins a [DCS-SimpleRadio-Standalone](https://github.com/ciribob/DCS-SimpleRadio-Standalone) (SRS) server as an external AWACS-mode client.

Pilots key up on a monitored frequency, say the wake word, ask something over the radio — and the bot transcribes it, works out an answer, and transmits it back in a synthetic voice.

This manual covers everything: what you need, how to install it, every setting, how to use it in the air, and what to do when something doesn't work.

---

## Table of contents

1. [How it works](#1-how-it-works)
2. [What you need](#2-what-you-need)
3. [Installation](#3-installation)
4. [First start](#4-first-start)
5. [Configuration reference](#5-configuration-reference)
6. [The configuration editor (GUI)](#6-the-configuration-editor-gui)
7. [Using the bot on the radio](#7-using-the-bot-on-the-radio)
8. [Live mission data via DCS-gRPC](#8-live-mission-data-via-dcs-grpc) — including the F10 menu, [requests typed into the chat](#87-requests-typed-into-the-chat) and [the radio wheel](#88-the-radio-wheel-for-the-pilots-pc)
9. [Running as a Windows Service](#9-running-as-a-windows-service)
10. [Files, logs and backups](#10-files-logs-and-backups)
11. [Troubleshooting](#11-troubleshooting)
12. [Wake word accuracy](#12-wake-word-accuracy)
13. [Costs, limits and privacy](#13-costs-limits-and-privacy)

---

## 1. How it works

One request travels through the bot like this:

```
Pilot transmits on 251.000
        │
        ▼
SRS server  ──UDP (Opus)──▶  Bot decodes audio
        │
        ▼
Vosk transcribes while the key is pressed, locally, offline
        │   wake word found ("Overlord")?
        ▼
Recording starts (including ~2 s of buffered audio from before the wake word)
        │   silence, or no more packets
        ▼
Recording ends
        │
        ▼
Transcribed — by Google Gemini, or locally by Whisper (SpeechEngine)
        │
        ├─▶ Tactical request ("bogey dope")?     → answer from live mission data (DCS-gRPC)
        ├─▶ Known phrase from phrases.json?      → fixed answer
        └─▶ otherwise                            → Gemini writes one, or FallbackResponse
                                                   (Whisper transcribes only)
        │
        ▼
Reply text → DCS-SR-ExternalAudio.exe → Windows TTS → transmitted on the same frequency
```

Two things are worth knowing up front:

- **Wake-word detection runs entirely on your machine.** Vosk transcribes everything it hears locally and checks the text for the configured keyword. No audio leaves your PC for this step, there is no account and no per-request cost.
- **Only the actual question goes to the cloud**, and only when the wake word triggered (or on a radio set to answer without it, where every transmission goes) — and only if the answer isn't already covered by a fixed phrase or by live mission data.

Each configured radio is fully independent: its own wake word, its own callsign, its own recording state. Two pilots can talk to two different frequencies at the same time without interfering with each other — and on the same one, each is heard on their own.

**Not only by voice.** The same calls can also be asked through the F10 menu ([8.6](#86-the-f10-menu-for-when-the-radio-route-does-not-work)), typed into the DCS chat ([8.7](#87-requests-typed-into-the-chat)), or picked on the **radio wheel** — a small program on the pilot's PC that puts the calls on a wheel over DCS, opened with a key or a HOTAS button ([8.8](#88-the-radio-wheel-for-the-pilots-pc)). The answer comes back on the radio either way.

---

## 2. What you need

### Mandatory

| Requirement | Notes |
|---|---|
| **Windows** | The bot uses `DCS-SR-ExternalAudio.exe` and Windows TTS voices for its replies. |
| **.NET 8** | The **Desktop Runtime** covers both the bot and the GUI. Needed to *run* it. The installer brings it along; from source you need the [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0). |
| **A running SRS server** | The bot connects as an external AWACS-mode client. It does not have to run on the same machine, but `DCS-SR-ExternalAudio.exe` currently transmits to `127.0.0.1` (see [Troubleshooting](#11-troubleshooting)). |
| **`DCS-SR-ExternalAudio.exe`** | Ships with DCS-SimpleRadio-Standalone, in its `ExternalAudio` subfolder. Used for every reply. |
| **A Vosk speech model** | Offline, free, no account. [Download list](https://alphacephei.com/vosk/models) — see the table below for which one to pick. |
| **A Google Gemini API key** *(or a Whisper model instead)* | Free to create at [Google AI Studio](https://aistudio.google.com/apikey); the free tier is enough for testing and small groups. Needed for transcription and freely generated replies — unless you switch `SpeechEngine` to `Whisper`, which transcribes locally and needs no account at all. See [chapter 5.1](#51-configjson). |
| **Visual C++ Redistributable (x64)** | Vosk's native `libvosk.dll` needs it. The installer and the dev-setup script both handle this. |

### Optional

| Optional | What it adds |
|---|---|
| **WebView2 Runtime** | Required by the GUI configuration editor (preinstalled on current Windows versions; the installer adds it if missing). |
| **DCS-gRPC server** | Enables the tactical replies ("bogey dope", "picture", "threat check") and the mission data explorer. See [chapter 8](#8-live-mission-data-via-dcs-grpc). |
| **A Discord webhook** | Start/stop and connection-loss notifications. |
| **The radio wheel** *(on each pilot's PC)* | Calls picked from a wheel over DCS instead of spoken. Its own small setup, no administrator rights; needs the chat bridge on the server. See [3](#for-the-pilots-the-radio-wheel) and [8.8](#88-the-radio-wheel-for-the-pilots-pc). |
| **Visual Studio 2022** | Only for building from source, with the workloads *.NET desktop development* and *ASP.NET and web development*. |

### Which Vosk model?

Recognition quality is the single biggest factor in how well the bot works. The small model is fast but weak; if the bot mishears wake words or triggers on the wrong ones, this is almost always the reason.

| Size | Model | Disk | Recommendation |
|---|---|---|---|
| Small | `vosk-model-small-en-us-0.15` | ~40 MB | Only for a first smoke test. Noticeably error-prone. |
| **Standard** | `vosk-model-en-us-0.22` | ~1.8 GB | **Recommended.** Clearly better wake-word accuracy, still fast enough. |
| Large | `vosk-model-en-us-0.42-gigaspeech` | ~2.3 GB | Best accuracy, higher CPU and RAM usage. |

The dev-setup script can download any of them for you (`-VoskModelSize Standard`).

---

## 3. Installation

### The normal way: the installer from the Releases page

1. Download the latest **`DARKSTAR-Setup-<version>.exe`** from the repository's **Releases** page.
2. Run it (it asks for administrator rights — it installs system runtimes).
3. Choose a setup type:

   | Setup type | What it installs | Use it when |
   |---|---|---|
   | **Bot + Config GUI (recommended)** | Everything. | The bot runs on a machine you sit at. |
   | **Bot only (headless server)** | The bot and the speech model, no editor. | **A DCS server.** Nothing with a window gets installed, and the **WebView2 Runtime is not installed either** — it is only needed to draw the editor's interface. |
   | **Custom** | Pick the components yourself. | |

   The components behind those types:

   | Component | What it is |
   |---|---|
   | Bot service | The bot itself. Always installed. |
   | Config GUI | The graphical configuration editor. Recommended. |
   | Vosk model | The offline speech model. Only in the full installer, not in the `-slim` one. |

   On a bot-only machine the settings are edited in `config.json` with a text editor — or in the editor on your own PC, pointed at a copy. The **.NET 8 *Desktop* Runtime** is installed in every case, including bot-only: it is the one package that covers both the bot's plain .NET requirement and the editor's, and installing the smaller one would mean installing the other half later anyway.

4. Choose the folder. The installer looks for an existing installation first — in its own uninstall entry and, failing that, in the path the Windows Service is registered to run — and offers that folder, with a line on the page saying it found one. Keeping it updates that installation in place and leaves `config.json`, `phrases.json` and `vocabulary.json` untouched; choosing a different folder installs a **second copy**, which the service would not be running.
5. Optionally tick *"Install and start as a Windows Service"*. You can also do that later, and more comfortably, from the GUI — see [chapter 9](#9-running-as-a-windows-service).

The installer brings every runtime dependency with it and installs only what is actually missing: the **.NET 8 Desktop Runtime**, the **Visual C++ Redistributable** (needed by Vosk) and the **WebView2 Runtime** (needed by the GUI).

It also writes a `config.json` with the two paths it can work out for you, so neither has to be typed in afterwards:

- **`VoskModelPath`** — where it just put the speech model.
- **`ExternalAudioExePath`** — where **your** SRS installation is. It asks the registry where DCS-SimpleRadio-Standalone registered itself, and if that comes up empty, probes the usual install locations (both `Program Files` folders, per-user installs, and the root, `Program Files` and `Games` folder of every drive) for the known layouts — `ExternalAudio\DCS-SR-ExternalAudio.exe` first, then the older flat and `Server\` layouts.

An existing `config.json` is never overwritten, so a repair or an upgrade keeps your settings. If nothing is detected (SRS not installed yet, or installed somewhere unusual), the field simply keeps its default and can be filled in later with the **Detect SRS installation** button on **CH1 Connection**.

Two installer variants exist. The full one carries the speech model; the **`-slim`** one doesn't and is a few MB instead of up to ~2 GB — for machines that already have a model, in which case `VoskModelPath` has to be set by hand afterwards.

### Updating an existing installation

Run the new `Setup.exe` over the old one — there is nothing to uninstall first. It recognises the installed version and behaves accordingly:

| Situation | What happens |
|---|---|
| **Newer version** | Normal update. The install folder and your earlier component/task choices are reused, so it is Next, Next, Finish. |
| **Same version again** | Reinstall/repair. Same thing, just without a version change. |
| **Older version over a newer one** | It says so and asks whether you really want to. Answering no cancels without changing anything. |

What an update keeps and does for you:

- **`config.json`, `phrases.json`, `vocabulary.json`, `corrections.json` and `airfield-charts.json` are never overwritten.** New settings added by the update are merged into your existing `config.json` by the bot at its next start, with their defaults, and a backup goes to `Backup\` first.
- **The Windows Service is stopped before any file is replaced and started again afterwards.** Without this the update would fail on a locked `Darkstar.exe`, because a running service holds its own executable open. If the service can't be restarted, the installer says so instead of leaving you guessing.
- **A service registration pointing at an old path is repaired** — the existing registration is removed and recreated.
- **The config editor is handled by Windows' Restart Manager**: if it's open, Setup offers to close it rather than failing on a locked file.

The "Ready to Install" page states which of the three situations it is before anything is written.

Versions come from the build: `.uild-installer.ps1 -Version 1.2` stamps `1.2` into the file name, the Setup.exe's file properties, and the uninstall entry that the *next* installer reads back. A build handed out without its own version number can't be told apart from the one before it, so bump it every time.


After installing, continue with [chapter 4](#4-first-start).

### For the pilots: the radio wheel

Everything above happens on the server. A pilot who wants the radio wheel installs one small file on their own PC instead: **`DARKSTAR-Wheel-Setup-<version>.exe`**, which the server operator builds together with the server installer and hands out.

1. Run it as a normal user — it installs into the user's own profile and asks for administrator rights only if the .NET 8 Desktop Runtime is missing.
2. On the *DCS hook* page, tick every DCS the pilot flies with (`DCS`, `DCS.openbeta`, …). The hook goes into each one's `Scripts\Hooks`.
3. Restart DCS once. At its first start the wheel opens its status window: it shows the wheel key (Scroll Lock) with a lamp that lights while it is held, learns another key or a HOTAS button, and lists whether the hook is in place.

On the server, the chat bridge has to be on — the wheel's requests arrive as chat. Details, the controls and the settings: [8.8](#88-the-radio-wheel-for-the-pilots-pc).

### Building the installer yourself

Only needed to produce a new `Setup.exe` (for a release, or with a different speech model). In PowerShell, from the repository root:

```powershell
.\build-installer.ps1                                        # asks step by step (wizard)
.\build-installer.ps1 -VoskModelSize Standard -Version 1.1   # recommended model, ~1.8 GB, no questions
.\build-installer.ps1 -Slim                                  # slim installer, no model
```

Started without parameters, the script asks six questions — version (the one after the last installer built), speech model, radio wheel, runtime downloads, debug symbols, clean build — then shows the plan and the command line that builds the same without asking. Any parameter, or `-NoWizard`, skips the questions.

It checks the prerequisites, publishes the bot, the editor and the radio wheel **in Release**, fetches the dependency installers and the model, and compiles two installers into `installer\output\`: `DARKSTAR-Setup-<version>.exe` for the server and `DARKSTAR-Wheel-Setup-<version>.exe` for the pilots (`-SkipWheel` builds only the first). Details and all options: [building-the-installer.md](building-the-installer.md).

### Running from source

For working on the code rather than just using it. The setup script installs the .NET 8 SDK, the Visual Studio workloads, the runtimes and a speech model, then does a trial build:

```powershell
.\setup-dev-environment.ps1 -ProjectRoot "C:\path\to\repo" -VoskModelSize Standard
dotnet run --project src/Darkstar.Bot
```

Its parameters and the project layout are described in [contributing.md](contributing.md).

---

## 4. First start

1. **Open the Config Editor.** It's in the Start menu as *D.A.R.K.S.T.A.R. Config Editor*, or as `Darkstar.ConfigEditor.exe` in the installation folder. It finds the bot's `config.json` by itself. While anything the bot needs is still missing, it opens on the **Setup checklist**, which walks through the steps below and says what is done.

   *(Running from source instead? Start the bot once — it writes a `config.json` next to the executable and exits, so you can review it before anything connects.)*

2. **Fill in the essentials:**

   | Setting | Channel in the GUI | Meaning |
   |---|---|---|
   | `SrsHost`, `SrsPort` | CH1 Connection | Your SRS server (default `127.0.0.1:5002`). |
   | `Coalition` | CH1 Connection | `2` = Blue, `1` = Red, `0` = Spectator. |
   | `ExternalAudioExePath` | CH1 Connection | Path to `DCS-SR-ExternalAudio.exe`, in the `ExternalAudio` folder of your SRS installation. Normally already filled in by the installer; **Detect SRS installation** finds it otherwise. |
   | `Radios` | CH4 Radios | The frequencies to monitor, each with wake word and callsign. |
   | `SpeechEngine` | CH5 Speech | `Gemini` (default) or `Whisper`. With `Whisper` you set a model file instead of an API key. |
   | `GeminiApiKey` | CH5 Speech | Your API key. |
   | `VoskModelPath` | CH5 Speech | Already filled in by the installer; only needed by hand after a `-slim` install or a source build. |

   Then **Save changes** — the previous version of each file is backed up automatically.

3. **Start the bot:** either register it as a Windows Service on **CH2 Service** (runs in the background and after every reboot), or simply run `Darkstar.exe` for a visible console window while testing.

4. **Check the log.** A healthy start shows, in order: phrases loaded, the wake word active with your radio list, "Connecting to SRS server …", "Connected. Waiting for hotword…".

5. **Check it in DCS:** the bot appears in the SRS client list under `ClientName` (default `DARKSTAR`). Key up on a monitored frequency and say the wake word plus a question.

To test the reply path on its own, without flying, send a transmission by hand:

```
cd "C:\Program Files\DCS-SimpleRadio-Standalone\ExternalAudio"
DCS-SR-ExternalAudio.exe --text="Radio check, loud and clear." --freqs=251.000 --modulations=AM --coalition=2 --port=5002 --name="TEST"
```

If you hear that in DCS, TTS and SRS transmission both work, and anything still broken is on the recognition side.

---

## 5. Configuration reference

The bot reads three JSON files next to its executable. All three are created with sensible defaults if missing, validated on load (bad values produce a `WARNING` but never block startup), automatically extended with new fields after an update, and **always backed up to `Backup\` before any automatic change**.

> A full reference also lives in [configuration.md](configuration.md); this chapter is the same content in reading order.

### 5.1 `config.json`

#### Logging

| Field | Default | Description |
|---|---|---|
| `LoggingEnabled` | `true` | Master kill switch. `false` = nothing is logged at all. |
| `DebugLogging` | `false` | Records verbose output (UDP packets, raw JSON, volume readings) to console and file. Off by default because it is expensive — but the last 200 verbose lines are kept in memory and dumped to the log automatically when an error occurs, so a failure still arrives with its context. |
| `LogRetentionDays` | `30` | Delete log files older than this. `0` = keep forever. |
| `LogRetentionMaxMb` | `200` | Keep `logs\` under this, deleting oldest first. `0` = no limit. The three newest logs are never deleted — the one currently being written is among them. |

#### SRS connection

| Field | Default | Description |
|---|---|---|
| `SrsHost` | `"127.0.0.1"` | SRS server address. |
| `SrsPort` | `5002` | SRS server port. |
| `ClientName` | `"DARKSTAR"` | Name shown in the SRS client list. |
| `ExternalAwacsPassword` | `""` | Only if the server requires `EXTERNAL_AWACS_MODE` with a password. |

#### Radios

| Field | Default | Description |
|---|---|---|
| `Radios` | `[]` | The radios to monitor simultaneously. Each entry: `FrequencyHz`, `Modulation` (`"AM"`/`"FM"`), optional `Keyword`, optional `Callsign`, optional `Voice`. |
| `Radios[].Voice` | `""` | TTS voice for this radio's replies. Empty = `TowerVoiceName` on a tower, else the global `VoiceName`. This is what makes several radios sound like several people. |
| `Radios[].KeywordVariants` | `[]` | Extra spellings for this radio's wake word. A radio with its own `Keyword` does **not** inherit the global variants. |
| `Radios[].AnswerWithoutWakeWord` | `false` | The transmit key is enough on this radio — see [12.0](#120-the-transmit-key-is-enough). With Gemini, every transmission on the frequency goes to Google. |
| `TowerPlanFrequencies` | `"VHF"` | Which frequencies generated towers get: `VHF` or `UHF`, the airfield's own in DCS from the [airfield charts](#airfield-charts-letters-and-frequencies), or `Invented`. |
| `TowerPlanBaseMHz` | `133.000` | Lowest **invented** frequency — for an airfield without one on file, or whose own is taken. |
| `TowerPlanStepMHz` | `0.500` | Spacing between generated tower frequencies. |
| `TowerPlanModulation` | `"AM"` | Modulation for generated towers. |
| `TowerPlanCallsignSuffix` | `"Tower"` | Appended to the airfield name, e.g. "Batumi Tower". Empty uses the bare name. |
| `AnnounceFrequenciesEnabled` | `true` | Write the frequencies into the mission at startup — the only place pilots can learn the generated ones. |
| `AnnounceFrequenciesMarkers` | `true` | One F10 marker per airfield. The durable half. |
| `AnnounceFrequenciesMessage` | `true` | One on-screen message at startup, for whoever is already flying. |
| `AnnounceFrequenciesMessageSeconds` | `20` | How long that message stays up. |
| `TuneInGreetingEnabled` | `false` | Say hello when a pilot tunes onto one of the bot's frequencies. Off by default — SRS has no unicast, so it is heard by everybody on that frequency. |
| `TuneInGreetingText` | `"{pilot}, {callsign}. {tactical} Say {wakeword} to be heard."` | What to say. `{pilot}`, `{callsign}`, `{tactical}` and `{wakeword}` (what to say on this channel; "my callsign" where that is the wake word) are filled in; an empty one leaves no gap behind. |
| `TuneInGreetingGapSeconds` | `90` | Minimum seconds between greetings on one frequency, so a flight checking in together hears one. |
| `TowerCallsEnabled` | `false` | The tower speaks up by itself after a takeoff ("airborne", handoff to the tactical radio) and a landing ("welcome back"). Needs DCS-gRPC; only to human pilots SRS shows on the tower's frequency. See [7 → The tower notices](#the-tower-notices-takeoffs-and-landings). |
| `TowerDepartureText` | `"{pilot}, {tower}, airborne. {handoff} Good day."` | Said after takeoff. `{handoff}` = "Contact Overlord on …" when exactly one radio answers tactical requests. Empty = no call. |
| `TowerArrivalText` | `"{pilot}, {tower}, welcome back. Vacate the runway when able, taxi to parking."` | Said a few seconds after landing, not after a touch-and-go. Empty = no call. |
| `FrequencyHz` | `251000000` | Legacy single radio in Hz, only used while `Radios` is empty. |
| `Modulation` | `"AM"` | Legacy single radio modulation. |

```json
"Radios": [
  { "FrequencyHz": 251000000, "Modulation": "AM", "Keyword": "Overlord", "Callsign": "Overlord" },
  { "FrequencyHz": 127500000, "Modulation": "AM", "Keyword": "Texaco",   "Callsign": "Texaco" }
]
```

Each radio reacts **only** to its own wake word, unless its `AnswerWithoutWakeWord` is on. Empty `Keyword`/`Callsign` fall back to the global `VoskKeyword`/`BotCallsign` — on a tower to `TowerKeyword` ("ATC").

#### Bot identity

| Field | Default | Description |
|---|---|---|
| `BotCallsign` | `"Overlord"` | Callsign the bot identifies with (global default, per radio overridable). |
| `PlayerNameCallsignSeparator` | `"\|"` | Cuts the pilot's callsign out of their SRS name: `Enfield 1-1 \| maverick` → the bot says "Enfield 1-1". `/`, `\`, `:`, `;`, `~` work too; `-` never does (it belongs to `1-1`). Squadron tags like `[ISAF]` are stripped and never spoken. |
| `Radios[].AnswerTacticalRequests` | `null` | Whether this radio answers tactical requests. `null` = follow the global switch. |
| `Radios[].AnswerAirfieldRequests` | `null` | The same for runway/ATIS requests. This is how a tower frequency is made. |

Hyphens are replaced by spaces before speech, so "1-1" is spoken as "one one" and not "eleven".

#### Coalition security

| Field | Default | Description |
|---|---|---|
| `Coalition` | `2` | The bot's own side: `0` = Spectator, `1` = Red, `2` = Blue. |
| `RestrictToOwnCoalition` | `false` | `true` = requests from the opposing coalition are ignored entirely (no reply at all). Unknown/spectator senders are still answered. |

#### Wake word and recording

| Field | Default | Description |
|---|---|---|
| `VoskModelPath` | `""` | Folder of the unpacked Vosk model. Without it the bot falls back to a volume-based placeholder that recognizes no words at all. |
| `VoskKeyword` | `"computer"` | Global wake word, used by radios that don't set their own. |
| `VoskKeywordVariants` | `[]` | Further spellings that also count as the wake word, for how the recognizer really hears it — e.g. `["oberlord"]` for `"Overlord"`. Spacing needs no entry: `over lord` is always accepted. Fill from a measurement, not a guess: see [12.5](#125-accents-accepting-how-the-word-is-really-heard). |
| `TowerKeyword` | `"ATC"` | Wake word of all towers (airfield requests on, tactical off) that set none of their own. Replaces the global one there. Empty = the global one. See [7 → The towers' wake word and voice](#the-towers-wake-word-and-voice). |
| `TowerKeywordVariants` | `[]` | Further spellings of `TowerKeyword`. |
| `HotwordAudioFilter` | `"LowPass"` | Audio preparation before Vosk. `"Average"` is the old path, for comparison only — see [chapter 12](#12-wake-word-accuracy). |
| `HotwordAutoGain` | `false` | Amplify quiet pilots for detection. Off by default; can cause false triggers. |
| `HotwordSecondLook` | `true` | Go over a transmission without the wake word again, listening for nothing else — see [12.3b](#123b-a-second-look-at-missed-calls). |
| `SaveRecordings` | `false` | Save every transmission to `recordings\` for measuring accuracy. |
| `RecordingRetentionDays` | `7` | Delete recordings older than this. `0` = keep forever. |
| `RecordingRetentionMaxMb` | `500` | Keep `recordings\` under this, deleting oldest first. `0` = no limit. |
| `SilenceFramesToStopRecording` | `50` | Silent 20 ms frames that end a recording (50 = 1 second). |
| `PreRollSeconds` | `2.0` | Seconds of audio kept before the wake word and prepended to the recording, so the start of the message isn't lost. |
| `HotwordEnergyThreshold` | `2000` | Only for the placeholder detector (no Vosk model). |
| `HotwordConsecutiveFramesNeeded` | `5` | Only for the placeholder detector. |

The keyword is matched as a **whole word**, case-insensitively.

#### Speech-to-text and replies (Google Gemini)

| Field | Default | Description |
|---|---|---|
| `GeminiApiKey` | `""` | API key. Without it there is no transcription. |
| `GeminiModel` | `"gemini-3.5-flash-lite"` | Model for the combined transcription + reply call. Flash-Lite variants have the highest free-tier quota. |
| `GeminiFallbackModel` | `""` | Optional second model, tried when the first keeps failing (e.g. quota exhausted). |
| `GeminiMaxRetries` | `2` | Retries per model on transient errors (429/500/502/503/504). |
| `GeminiRetryDelayMs` | `1000` | Delay between retries. |

Transcription and reply are one single API call — that halves the quota usage compared to separate calls.

#### Transcribing locally instead (Whisper)

| Field | Default | Description |
|---|---|---|
| `SpeechEngine` | `"Gemini"` | `Gemini` transcribes and answers in one call. `Whisper` transcribes on this machine instead. |
| `WhisperModelPath` | `""` | The ggml model file, e.g. `models\ggml-small.en.bin`. A folder holding exactly one `ggml-*.bin` is resolved to that file. |
| `WhisperLanguage` | `"en"` | ISO code or `auto`. English by default, because radio phraseology is English whatever the crew speaks. |

> **A bad model stops the bot rather than reverting to Gemini**, because somebody who chose Whisper did so to avoid the key, the traffic or the internet. The startup check names the file and what to do about it.

**Whisper only transcribes.** Everything above the last rung of the reply chain needs just the transcript and is unaffected: the radio check, the mission-data calls, the airfield calls, the handoff, `phrases.json`. The freely generated answer is the one thing that needs a language model, and with Whisper selected it becomes `FallbackResponse`.

**The script is on GitHub, the models are not.** [`models\download-ggml-model.cmd`](https://github.com/ggml-org/whisper.cpp/blob/master/models/download-ggml-model.cmd) in the whisper.cpp repository fetches them from [Hugging Face](https://huggingface.co/ggerganov/whisper.cpp). `tiny.en` is 75 MB, `base.en` 142 MB, `small.en` 466 MB, `medium.en` 1.5 GB — each needing roughly twice that in memory while it runs.

**Press *Check the model* on CH5** rather than trusting the path. The failure that actually happens is not a missing file but a half-finished download, so the check reads the size and the first four bytes: under 20 MB cannot be a model, and the file must start with the ggml marker. An interrupted transfer and an HTML error page saved as `.bin` both pass "does the file exist" and are both caught.

> **Check the machine first.** The Whisper runtime needs **Windows 11 or Server 2022** and a CPU with AVX2 — a DCS server on Server 2019 or Windows 10 cannot run it.

Vosk keeps doing the wake word under either engine.

#### The two variants, side by side

|  | **Online** (default) | **Offline** |
|---|---|---|
| `SpeechEngine` | `Gemini` | `Whisper` |
| Needs | an API key | a model file on disk |
| Transcription | sent to Google | on this machine |
| Freely worded replies | yes | no — `FallbackResponse` instead |
| Costs | free tier, then per character | CPU time |
| Daily quota | yes | no |
| Wake word | Vosk, locally | Vosk, locally |
| Mission data, airfield calls, `phrases.json` | identical | identical |

**Switching the engine is not the whole job** if offline is the point. Two other settings reach
the internet regardless of it, and both survive every obvious switch:

- **Discord notifications** (`DiscordEnabled`) post start, stop and connection changes to a
  webhook. No pilot audio and no transcripts, but it is traffic.
- **Cloud speech output** — `--azureCredentials` or `--googleCredentials` inside
  `ExternalAudioExtraArgs` sends every reply's *text* to Azure or Google to be spoken. This is the
  one that hides: it is a flag inside a free-form string, not a setting with a name that suggests
  it.

You do not have to work it out. Every start writes a `[Privacy]` line saying what reaches the
internet with the settings as they are, and one line per item. With none, it says so:

```
[Privacy] Nothing in this configuration reaches the internet: transcription, the wake word and
          the replies all run on this machine.
```

SRS and DCS-gRPC are deliberately not counted — both are services you run yourself, usually on the
same host.

#### Fixed phrases

| Field | Default | Description |
|---|---|---|
| `RestrictToKnownPhrases` | `true` | `true` = the bot answers **only** triggers from `phrases.json`, everything else gets `FallbackResponse`. `false` = anything unmatched is answered freely by Gemini. |
| `FallbackResponse` | `"Sorry, cannot answer that for you."` | The reply used when nothing matches. |

#### Reply audio

| Field | Default | Description |
|---|---|---|
| `ExternalAudioExePath` | `C:\Program Files\DCS-SimpleRadio-Standalone\ExternalAudio\DCS-SR-ExternalAudio.exe` | The SRS tool used for transmitting. Seeded by the installer from your actual SRS installation; **Detect SRS installation** on CH1 looks it up again at any time. |
| `VoiceName` | `""` | TTS voice for any radio that doesn't set its own, e.g. `"Microsoft David Desktop"`. Empty = whatever ExternalAudio picks. Press **List available voices** on CH4 or CH5, or run `DCS-SR-ExternalAudio.exe --help`. A name starting with `piper:` speaks with Piper. See [7 → Different voices](#different-voices-per-radio). |
| `TowerVoiceName` | `""` | TTS voice of all towers that set none of their own. Empty = `VoiceName`. |
| `PiperLengthScale` | `0.9` | Piper's pace: 1 = the voice's own, smaller = faster. Clamped to 0.5–1.5. |
| `ExternalAudioExtraArgs` | `""` | Extra arguments appended to every transmission, for options this bot doesn't set itself. Whether your SRS build has a speaking-rate flag, and what it's called, depends on its version — check `--help`, then put it here (e.g. `--speed=-1`). |

#### "Standby" acknowledgement for slow replies

| Field | Default | Description |
|---|---|---|
| `AckEnabled` | `false` | Master switch for the holding message. |
| `AckAfterSeconds` | `4.0` | How long the bot may stay silent, counted **from the wake word**. If the real reply is ready sooner, nothing is sent. |
| `AckMessage` | `"{pilot}, this is {callsign}, message received, standby."` | `{pilot}` = the pilot's callsign, `{callsign}` = this radio's callsign. If the pilot is unknown, `"{pilot}, "` is dropped automatically. |

#### Rate limit per pilot

| Field | Default | Description |
|---|---|---|
| `RateLimitMaxRequests` | `6` | Requests one pilot may make per window. `0` switches the limit off. |
| `RateLimitWindowSeconds` | `120` | Length of the sliding window. |
| `RateLimitReply` | `"{pilot}, standby, working other traffic."` | Said **once** when a pilot goes over. `{pilot}` and `{seconds}` are filled in. Empty = say nothing, which is not recommended. |

Every transmission costs a Gemini call and occupies the frequency while the reply is spoken, so one pilot repeating the wake word — bored, annoyed at being misheard, or with a stuck transmit key feeding cockpit noise — can exhaust the quota for everybody and block the channel at the same time. Neither failure looks like the pilot who caused it.

It is a **sliding window**, not a pause after each call: three questions in quick succession followed by ten quiet minutes is never held up. A refused transmission is **not counted**, so a pilot who keeps trying cannot push their own wait further away — a limit that turns into a ban is not what was configured. The refusal is spoken once and then the bot goes quiet, because repeating it would occupy exactly the frequency the limit protects; both cases are logged, so a pilot complaining about being ignored leaves a trace.


The bot never talks over a pilot: if the time expires while they are still transmitting, the acknowledgement goes out right after they stop. Acknowledgement and reply can never overlap.

#### DCS-gRPC connection

| Field | Default | Description |
|---|---|---|
| `DcsGrpcEnabled` | `false` | Master switch for everything that reads live mission data. |
| `DcsGrpcAddress` | `"http://127.0.0.1:50051"` | Address of the DCS-gRPC server, including the scheme. |
| `DcsGrpcApiKey` | `""` | DCS-gRPC 0.7.x has no authentication of its own — leave this empty unless you run it behind a proxy that requires a key. |
| `DcsInstallFolder` | `""` | The DCS installation on the bot's machine, for the taxi networks under `Mods\terrains`. Empty = found automatically (chat bridge hook, registry, Steam, usual folders). See [7 → Taxi networks](#taxi-networks-where-the-routes-come-from). |

#### Tactical replies

| Field | Default | Description |
|---|---|---|
| `DcsIntelEnabled` | `false` | Master switch. Also needs `DcsGrpcEnabled`. |
| `DcsIntelContactSource` | `"AwacsThenMissionData"` | `AwacsThenMissionData`, `AwacsOnly` (god's eye off) or `MissionDataOnly`. See [chapter 8.3](#83-turning-on-the-tactical-replies). |
| `DcsIntelAwacsUnitName` | `""` | Mission-editor name of the unit whose sensors decide what may be reported. Empty = god's eye, unless the mode forbids it. A unit the mission does not have is logged **once**; the bot then looks for it again quietly every 60 s and says once when it appears. |
| `DcsIntelMaxRangeNm` | `120` | Contacts further out are not reported. `0` = no limit. |
| `DcsIntelMaxGroups` | `3` | Groups reported per picture call before the rest is summarized. |
| `DcsIntelMagneticBearings` | `true` | Magnetic instead of true bearings (what the pilot reads on their instruments). |
| `DcsIntelIncludeHelicopters` | `true` | Include hostile helicopters. |
| `DcsIntelLiveUnitStream` | `true` | Keep the air picture current with DCS-gRPC's unit stream instead of reading the mission for every request and threat circle sweep — faster answers, less work for the server. While the stream starts or is down, the bot reads per request as before. Not used with `AwacsOnly`. |
| `DcsIntelLiveUnitPollSeconds` | `2` | How often DCS-gRPC looks at moving aircraft for the stream, 1 to 10 s; parked ones at least every 10 s. |
| `DcsIntelSayContactType` | `true` | Name the aircraft/helicopter type. DCS variant suffixes are stripped (`F-16C_50` → `F-16C`); a group flying several types is called "mixed, lead <type>". |
| `DcsIntelSlowSpeech` | `true` | Paces the numbers: comma between the digits of a bearing, ranges/altitudes/counts spelled out as words. Off = terser, faster phrasing. |
| `DcsIntelTimeoutSeconds` | `5` | Timeout per mission-data query. |
| `DcsIntelBogeyDopeTriggers` | `["bogey dope", "bogie dope", "bogey dobe", "boogie dope", "nearest bandit", "closest contact"]` | Matched case-insensitively anywhere in the transcription. The deliberate misspellings catch common recognition errors. |
| `DcsIntelPictureTriggers` | `["picture", "request picture", "say picture"]` | |
| `DcsIntelThreatTriggers` | `["threat check", "any threats", "threats", "thread check", "any threads", "threads"]` | |
| `DcsIntelBullseyeTriggers` | `["bullseye"]` | Forces the bullseye format instead of BRAA. |
| `DcsIntelAlphaCheckTriggers` | `["alpha check", "position check", "say my position"]` | Reads the caller's *own* position back to them from the bullseye. |
| `DcsIntelNoPositionReply` | `"Negative, no radar contact on you."` | Alpha check, declare from own position, spike or divert when the caller can't be matched to a unit — usually a name mismatch, see [8.3](#83-turning-on-the-tactical-replies). |
| `DcsIntelDeclareTriggers` | `["declare"]` | *"Declare bullseye zero three zero for four five."* Hostile, friendly, furball or clean — see [7 → Declare and spike](#declare-and-spike). |
| `DcsIntelDeclareNoPointReply` | `"Say declare with bullseye bearing and range."` | No bearing and range could be read out of the transmission. |
| `DcsIntelSpikeTriggers` | `["spike", "spiked", "nails"]` | *"Spike two seven zero."* What is on that bearing, including **buddy spike**. |
| `DcsIntelSpikeNoBearingReply` | `"Say your spike bearing."` | The transmission carried no bearing. |
| `DcsIntelSayAgainTriggers` | `["say again", "repeat last", "repeat that"]` | Repeats the last reply this pilot was given. Works on every radio and needs no DCS connection. |
| `DcsIntelNothingToRepeatReply` | `"Negative, nothing to repeat."` | Nothing on file for that pilot. |
| `DcsIntelCheckInTriggers` | `["check in", "checking in", "on station"]` | Coming on station. |
| `DcsIntelCheckOutTriggers` | `["check out", "checking out", "off station", "returning to base"]` | Going off station; also drops that pilot's threat circle on that radio. |
| `DcsIntelCheckInReply` | `"{pilot}, radar contact, cleared into the area."` | `{pilot}` is the caller's name. |
| `DcsIntelCheckOutReply` | `"{pilot}, radar service terminated, good day."` | |
| `DcsIntelCheckInGatesCalls` | `false` | Limits the bot's **unprompted** calls — threat circle warnings — to pilots who checked in. Off by default so nobody loses a warning by not knowing the phrase. |
| `DcsIntelFriendlyPositionEnabled` | `false` | Tell one pilot where another **human player** on their own side is. Off by default — see [7 → Where is somebody](#where-is-somebody). |
| `DcsIntelFriendlyPositionTriggers` | `["where is", "where's", "position of", "say position of", "posit on", "locate"]` | Whatever follows the phrase is taken as the aircraft being asked about. |
| `DcsIntelFriendlyNotFoundReply` | `"Negative, no contact on {pilot}."` | Named pilot not found. `{pilot}` is the name as it was said. |
| `DcsIntelFriendlyNoNameReply` | `"Say again, which aircraft?"` | The request named nobody ("where is he?"). |
| `DcsIntelFriendlyNoCoalitionReply` | `"Negative, unable to identify your coalition."` | The caller's side couldn't be determined, so the request is refused. |
| `DcsIntelFriendlySayHeading` | `true` | Include the friendly's own heading — half of what a rejoin needs. |
| `Radios[].AnswerFriendlyPositionRequests` | `null` | Three-way, like the other two roles: `null` follows the global switch. |
| `DcsTargetEnabled` | `false` | Give pilots the coordinates of a **ground** target the mission marks, or of a SAM site. Off by default — see [7 → High value ground targets](#high-value-ground-targets). |
| `DcsTargetTriggers` | `["high value target", "hvt", "ground target", "target near", "sam site near"]` | Near the caller, unless the call names a waypoint or the route. |
| `DcsTargetRouteTriggers` | `["on my route", "along my route", "on route", "on my flight plan"]` | Said in the same call: along the whole flight plan instead. |
| `DcsTargetNamePrefixes` | `["HVT-", "HVT_", "HVT "]` | Ground groups and static objects named like this are targets; the rest of the name is what is said. |
| `DcsTargetIncludeSamSites` | `true` | Every group with a launcher of a known SAM system counts, prefix or not. |
| `DcsTargetExtraSamTypes` | `[]` | More launchers, as `"DCS type=NATO name=reach in NM"` — for asset packs. |
| `DcsTargetNearMeRadiusNm` | `30` | How far around the caller is searched. |
| `DcsTargetNearWaypointRadiusNm` | `10` | How far around a waypoint is searched. |
| `DcsTargetCoordinateFormats` | the common modules (see 7) | `"DCS type=DMS|DDM|MGRS"`: the format each aircraft's navigation system takes. |
| `DcsTargetDefaultCoordinateFormat` | `"DDM"` | For aircraft not in the list. |
| `DcsTargetSendText` | `true` | The coordinates on screen, for the asking flight only. |
| `DcsTargetMarkOnMap` | `true` | A read-only F10 map mark on the target, for the asking flight only. |
| `DcsTargetNoneReply` | `"Negative, no high value ground targets known there."` | Nothing within the radius. |
| `DcsTargetNoRouteReply` | `"Unable, your flight plan is not available."` | No flight plan for the caller's group — or `evalEnabled = false` on the DCS-gRPC server. |
| `DcsIntelNoContactsReply` | `"Picture clean."` | When nothing matches the filters. |
| `UnintelligibleReply` | `"Say again, your last was unreadable."` | Said when nothing intelligible was transcribed — instead of guessing at a request. |
| `SpeechMissionHints` | `true` | Tell the transcriber which names it is likely to hear: the bot's callsigns, the pilots on SRS, the mission's airfields. Names only, never a request. Gemini and Whisper. See chapter 7, "When the bot is not sure". |
| `ConfirmUnclearRequests` | `true` | Gemini only: ask back ("did you request bogey dope?") instead of answering a request that was not clearly heard, or one that was meant but not said. Carried out on "affirm" within 30 s. |
| `ConfirmUnclearReply` | `"Say again, did you request {call}?"` | The question. `{call}` = the request in words. |
| `ConfirmAffirmTriggers` | `["affirm", "affirmative", "correct", "that's correct", "yes"]` | Words that answer it with yes — after the wake word: *"Overlord, affirm"*. |
| `ConfirmNegativeTriggers` | `["negative", "disregard", "no"]` | Words that answer it with no. |
| `ConfirmDisregardReply` | `"Copy, disregard."` | The reply to a no. |
| `ReadBackRequests` | `true` | Start answers from mission data with the request: *"Bogey dope. Bogey, BRAA …"*. |
| `CorrectTranscripts` | `true` | Correct the transcript before anything reads it: radio words spelled the transcriber's way ("bogie", "A T I S") and words a letter or two off a callsign on SRS ("Mobeus" → "Mobius"). Request words are never changed. `corrections.json` (5.4) applies either way. |
| `WrongChannelReply` | `"Contact {callsign} on {frequency}."` | Handoff when a request lands on a radio that doesn't serve it. Empty = no handoff. |
| `DcsIntelUnavailableReply` | `"Negative, no tactical data available at this time."` | When the mission data can't be read at all. |
| `DcsAirfieldEnabled` | `false` | Answer "runway in use" / ATIS calls. Needs `evalEnabled = true` on the DCS-gRPC server for the runway part — see [8.4](#84-runway-in-use-and-atis). |
| `DcsAirfieldRunwayTriggers` | see [8.4](#84-runway-in-use-and-atis) | Phrases asking for the runway only. |
| `DcsAirfieldAtisTriggers` | see [8.4](#84-runway-in-use-and-atis) | Phrases asking for the full report. Checked first. |
| `DcsAirfieldPressureUnit` | `"Both"` | `Both` / `Hectopascals` / `InchesHg`. |
| `DcsAirfieldAtFieldNm` | `5` | Within this of an airfield, the pilot's position decides which one — no name needed. |
| `DcsAirfieldMaxDistanceNm` | `60` | Beyond this the bot asks which airfield. |
| `DcsAirfieldVectorTriggers` | `["vector to nearest", "nearest airfield", "closest airfield", "divert", "vector home"]` | Somewhere to land: bearing, range and field elevation. Checked **before** the ATIS and runway triggers. |
| `DcsAirfieldVectorCount` | `2` | How many airfields a divert call offers. |
| `DcsAirfieldNoVectorReply` | `"Negative, no airfield in range."` | The nearest field is beyond `DcsAirfieldMaxDistanceNm`. |
| `DcsAirfieldUnknownReply` | `"Say the airfield you want conditions for."` | No airfield could be worked out from the position or the name. |
| `DcsAirfieldUnavailableReply` | `"Negative, no airfield data available at this time."` | The airfield data couldn't be read at all — usually `evalEnabled = false` on the DCS-gRPC server, see [8.4](#84-runway-in-use-and-atis). |
| `DcsTaxiEnabled` | `true` | Answer taxi requests, together with `DcsAirfieldEnabled` — see [Taxi instructions](#taxi-instructions). |
| `DcsTaxiSayHoldingPoint` | `true` | *"Holding point Alpha"* where the airfield charts settle which one it is — see [Airfield charts](#airfield-charts-letters-and-frequencies). |
| `DcsTaxiRequestTriggers` | `["request taxi", "ready to taxi", "taxi to runway", "taxi clearance"]` | To the holding point of the runway in use. |
| `DcsTaxiParkingTriggers` | `["taxi to parking", "taxi to the ramp", "taxi to ramp", "request parking"]` | To the nearest free stand. Checked before the taxi triggers. |
| `DcsTaxiSayAgainTriggers` | `["say again taxi", "repeat taxi"]` | The last taxi instruction again. Checked before every other airfield call and before the general *say again*. |
| `DcsTaxiNotOnFieldReply` | `"Negative, taxi instructions are for aircraft on the ground at an airfield."` | Asked from the air, or away from any field. |
| `DcsTaxiNoAircraftReply` | `"Unable to find your aircraft, say your callsign."` | The aircraft could not be found, so there is nowhere to taxi from. |
| `DcsTaxiNothingToRepeatReply` | `"Negative, no taxi instructions on file for you."` | *Say again taxi* with nothing in the last twenty minutes. |

#### Threat circle (standing watch)

| Field | Default | Description |
|---|---|---|
| `DcsIntelThreatCircleEnabled` | `true` | Master switch (needs `DcsIntelEnabled`). |
| `DcsIntelThreatCircleDefaultRadiusNm` | `40` | Radius when the pilot names none. |
| `DcsIntelThreatCircleMaxRadiusNm` | `150` | Upper limit for a requested radius. |
| `DcsIntelThreatCirclePollSeconds` | `15` | Seconds between sweeps. A sweep reads the hostile aircraft once for all circles, plus each circle's own aircraft. |
| `DcsIntelThreatCircleDurationMinutes` | `30` | Automatic expiry. |
| `DcsIntelThreatCircleMaxActive` | `8` | Circles running at the same time. |
| `DcsIntelThreatCircleMaxAlertsPerSweep` | `2` | Warnings per circle and sweep; the rest follow later. |
| `DcsIntelThreatCircleMergedCalls` | `true` | *"Merged"* when a hostile jet comes within the merged range. Once per contact, at most every 30 s, never for helicopters. |
| `DcsIntelThreatCircleMergedRangeNm` | `3` | The merged range, 0.5 to 10 NM. |
| `DcsIntelThreatCircleCloseRangeNm` | `10` | With a hostile jet this close the circle is swept at the close-range pace. |
| `DcsIntelThreatCircleClosePollSeconds` | `3` | That pace, 2 to 60 s — at the normal 15 s a merge falls between two sweeps. |
| `DcsIntelThreatCircleFadedCalls` | `true` | *"Faded"* when a contact the pilot was warned about drops off the scope. |
| `DcsIntelThreatCircleFadedSeconds` | `30` | How long it must be gone, 10 to 600 s. |
| `DcsIntelThreatCircleSplashCalls` | `true` | *"Splash one …"* when such a contact is destroyed, *"Good kill, splash one …"* when the pilot shot down a hostile aircraft. |
| `DcsIntelThreatCircleTriggers` | `["threat circle", "threat ring", "set threat circle", "thread circle", "thread ring", "set thread circle"]` | Start phrases. |
| `DcsIntelThreatCircleCancelTriggers` | `["cancel threat circle", "stop threat circle", "threat circle off", "cancel threat ring", "cancel thread circle", "stop thread circle", "thread circle off", "cancel thread ring"]` | Cancel phrases. |
| `DcsIntelThreatCircleNoPilotReply` | `"Unable to set the threat circle, cannot locate your aircraft."` | |
| `DcsIntelThreatCircleBusyReply` | `"Unable, too many threat circles active at the moment."` | |
| `DcsIntelThreatCircleCancelledReply` | `"Threat circle cancelled."` | |
| `DcsIntelThreatCircleNoneActiveReply` | `"No threat circle active for you."` | |


#### Discord notifications

| Field | Default | Description |
|---|---|---|
| `DiscordEnabled` | `false` | Master switch, off by default. |
| `DiscordWebhookUrl` | `""` | Webhook for the five status messages: start (with the monitored frequencies), shutdown, a failed start with its reason, an unexpected stop with its error, and SRS connection loss/recovery. Create it in Discord under *Channel settings → Integrations → Webhooks*. |

### 5.2 `phrases.json`

Fixed trigger/answer pairs. If a trigger appears anywhere in the transcribed text (case-insensitive), its answer is used verbatim instead of a generated one. The first match wins.

```json
[
  { "Trigger": "radio check", "Response": "Radio check, loud and clear, five by five." },
  { "Trigger": "status",      "Response": "All systems nominal." },
  { "Trigger": "request rtb", "Response": "Copy, cleared to RTB." }
]
```

The transcription call still happens either way — the recognized text is what the trigger is matched against; only the *reply* is replaced.

**A `radio check` entry is no longer created by default**, because the bot now answers that itself and can add whether it has you on radar — something a fixed phrase cannot know. If you have one in your `phrases.json` it still takes priority, so upgrading never changes wording you chose yourself. Delete the entry to get the built-in behaviour.

#### Where is somebody

*"Overlord, Punch 1-1, where is Springfield 2-1?"* → *"Springfield 2 1, bearing 040, 25 miles, 18 thousand, heading 090."*

**Off by default** (`DcsIntelFriendlyPositionEnabled`, CH8), and that is a decision about your server rather than a setting to flip past. A bot that reads out any player's position on request changes how a PvP server plays. It can also be confined to particular frequencies on CH4, the same way the tower and AWACS roles are — a squadron channel that answers this and nothing else is a reasonable setup.

Three limits are built in and not configurable:

| | |
|---|---|
| **Human players only** | AI wingmen are not reported. They aren't in the list DCS exposes for player-occupied units, and pulling in every AI unit on the coalition would make the candidate list large enough that misidentification becomes likely — which on *this* request means confidently telling somebody the wrong position. |
| **Own coalition only** | The list queried is the caller's own side. There is no way to ask about the other coalition. |
| **A caller with no known coalition gets nothing** | Everywhere else in the bot, an unknown sender coalition falls back to the bot's own side — harmless when the answer is about the enemy. Here it would let somebody in a spectator slot ask where your players are, so this one request refuses instead. |

The answer measures from the caller's own aircraft when it can be found, and from the bullseye otherwise — the same fallback a bogey dope uses:

| Situation | Reply |
|---|---|
| Caller located | *"Springfield 2 1, bearing 040, 25 miles, 18 thousand, heading 090."* |
| Caller not located | *"Springfield 2 1, bullseye 270, 40 miles, 18 thousand, heading 090."* |
| Named pilot not found | *"Negative, no contact on Springfield 2 1."* |
| Nobody named | *"Say again, which aircraft?"* |

The friendly's **heading** is included because where they are is only half of a rejoin; it can be turned off. **Aspect is never given** — hot, cold, flanking and beaming describe whether a contact is closing on you, which is a question about an enemy and nonsense about a wingman.

#### Why the name has to come after the phrase

A request like this names two pilots, the caller and the target, and the bot deliberately refuses to choose when more than one pilot is named in a transmission — that safeguard is what stops a wingman being reported as their flight lead. So the target is taken from the text **after** the trigger phrase, which has exactly one answer.

In practice that means the phrasing matters: *"where is Springfield 2-1"* works, *"Springfield 2-1, where is he"* does not. Pronouns are recognised as naming nobody, so the second one asks *"say again, which aircraft?"* rather than reporting no contact on "he".

If a pilot can't be found, the name is repeated back — that is what tells you it was a name problem rather than a missing aircraft, the same SRS-name-versus-DCS-name mismatch that turns BRAA calls into bullseye calls.

### Radio check

| Field | Default | Description |
|---|---|---|
| `RadioCheckEnabled` | `true` | Answer "radio check" on **every** radio, whatever that radio is configured for. |
| `RadioCheckTriggers` | `["radio check", "comm check", "how do you read", "how do you hear me"]` | Matched as whole words. |
| `RadioCheckReply` | `"Loud and clear."` | Without DCS-gRPC — nothing is claimed about radar. |
| `RadioCheckReplyWithContact` | `"Loud and clear, contact."` | With DCS-gRPC, when your SRS name was matched to a unit in the mission. |
| `RadioCheckReplyNoContact` | `"Loud and clear, but no radar contact on you."` | With DCS-gRPC, when it was not. |

### 5.3 `vocabulary.json`

A plain list of terms passed to Gemini as a hint. It doesn't change what the bot can talk about, it just improves recognition of words that aren't ordinary English:

```json
["Viggen", "Overlord", "Texaco", "Enfield", "Batumi"]
```

> **Never put a trigger phrase in here.** The transcriber is told to snap anything that merely *sounds like* a term in this list onto its exact spelling — that is what makes the hints work, and it does it to unintelligible audio too. A command phrase in this list therefore turns every mumble into that command, and since tactical requests are answered before phrases and Gemini, the bot confidently answers a request nobody made.
>
> `"Bogey Dope"` used to be one of the defaults, which is exactly how this was found: the bot replied with a bogey dope whenever it couldn't make out a transmission. It has been removed, and the bot now warns at startup — and the config editor marks the offending chips in red — if any vocabulary term is also a trigger phrase. Keep proper nouns here: callsigns, aircraft types, map names.

You do not have to list the pilots or the map here any more: with `SpeechMissionHints` on, the bot adds the callsigns of everybody on SRS, its own callsigns and — with airfield replies on — the mission's airfields to this list for every transmission. Mission names that contain a request phrase (a pilot called "Spike 2-1") are left out for the reason above. With Whisper the same names go into its initial prompt.


### 5.4 `corrections.json`

Your own corrections: words the transcriber writes, and what was meant. Applied to every transcript before anything reads it — whole words, any case — after the built-in spelling fixes and before the callsign correction:

```json
[
  { "Heard": "boogie dub", "Meant": "bogey dope" },
  { "Heard": "dark star", "Meant": "Darkstar" }
]
```

Empty on a new installation; the config editor's CH7 is the easy way to fill it. There the bot's list of **misses** — transmissions it heard and could not answer, commonest first, from `speech-review.json` — sits right above the form: *Correct it* copies one in, you cut it down to the wrong words and say what was meant.

> **This is the one place where words may become a request** — "boogie dub" → "bogey dope" makes the bot answer bogey dope to it. That is on purpose: it is a decision about your server's traffic that a person made. The editor marks such lines, and the bot lists them at startup under `[Correct]`. Keep "heard" as specific as you can; a "heard" of fewer than three letters is never applied.

### 5.5 `airfield-charts.json`

Holding points and tower frequencies you read in or changed yourself; what ships with Darkstar is not in it. Written by the config editor (CH8 → Airfield & taxi → Airfield charts), and missing until you change something there. An airfield in it replaces the built-in one of the same name. The bot takes changes over within about half a minute, without a restart.

---

## 6. The configuration editor (GUI)

`Darkstar.ConfigEditor.exe` edits all four files graphically — and uses exactly the same code the bot itself uses to read and write them, so nothing can drift apart. It finds the bot's config folder automatically by searching its own folder, the folders above it, and their `bin\` subfolders.

The bot does **not** need to be stopped to look at settings, but changed settings only take effect when the bot is restarted.

**Finding a setting:** the search box on top of the sidebar (**Ctrl+K** from anywhere) finds cards, switches and fields by the words on screen, by their `config.json` name (`ChatBridgeFolder`) and by common German words (*Stimme*, *Funkrad*, *Sicherung*). The results replace the sidebar while something is typed; ↑ ↓ choose, **Enter** opens the page, scrolls to the field and makes it flash, **Esc** closes.

**Setup checklist:** the entry above the channels. Ten steps in the order the work happens — SRS server, ExternalAudio, speech model, transcription, radios as the required five; DCS-gRPC, chat bridge, Windows service, a backup and Discord as optional ones. Each is checked against the settings on screen and the files on disk, says what it found and links to the page that fixes it; below them stands every warning the bot would log at startup. The editor opens on the checklist while a required step is open, and on CH1 once all are done. The number on the entry counts the required steps still open.

The channels are grouped by what you are setting up rather than by their number — **SERVER** (CH1, CH2), **RADIO & SPEECH** (CH4–CH7), **MISSION DATA — CH8** (five entries) and **MONITORING** (CH9, CH10). A panel never changes its number, so everything this manual says about CH4 or CH10 still points at the same place. An entry marked *off* in the sidebar is switched off in the configuration — it does not mean something is unreachable.

| Channel | Contents |
|---|---|
| **CH1 Connection** | Config folder, SRS host/port, client name, EAM password, the `DCS-SR-ExternalAudio.exe` path with a **Detect SRS installation** button, coalition, coalition restriction. |
| **CH4 Radios** | The radios as a list, one line each — frequency, callsign, own wake word and voice, and what it answers (Tactical / Airfield / Positions, lit when answered) — that opens into its form: frequency, modulation, callsign, wake word, accepted wake-word spellings, voice with **Pick a voice**, the three role switches. **Add radio** at the top; generated towers listed separately. Below, as sections that open on demand and show in their head whether they are on: the voices on this machine, calls on the wrong frequency, the wake word and voice of the towers, one tower per airfield, announcing the frequencies in game, the tune-in greeting, tower calls on takeoff and landing, the legacy single-radio fields. |
| **CH5 Speech** | Gemini key/model/retries, the global TTS voice with **List available voices** and a 🔊 *Listen* button, the test sentence for every Listen button, the **Piper voices** card (download, listen, assign), pre-roll, Vosk model folder, global wake word and its accepted spellings, silence frames, the standby acknowledgement, the per-pilot rate limit, the wake-word accuracy card with recording retention, and the placeholder detector's settings. |
| **CH6 Phrases** | The trigger/answer table plus `RestrictToKnownPhrases`, the fallback reply, and the radio-check card. |
| **CH7 Vocabulary** | The hint word list as chips, with anything that is also a trigger phrase marked in red; below it your corrections (`corrections.json`) and the bot's list of what it heard and did not understand, from which a correction is one click. |
| **CH9 Discord** | Master switch and webhook URL. |
| **CH10 Logging** | Logging switches, resolved log folder, log retention limits, and a live tail of the newest log file. |
| **CH8 DCS-gRPC** | Five sidebar entries: **Server & test** (connection and test button), **Tactical replies** (bogey dope to alpha check with their own test button, friendly positions, the threat circle), **Airfield & taxi** (runway in use, ATIS, divert, taxi instructions, airfield charts, with a test button and taxi instructions to try from any parking spot), **F10, chat & wheel** (the F10 menu, requests typed into the chat, the radio wheel) and **Mission explorer**. |
| **CH2 Service** | Install, start, stop and cleanly remove the Windows Service. |
| **CH3 Profiles & Backup** | The config folder, named `config.json` profiles, and **Backup & Restore**: the whole setup as one ZIP file, and back again. See chapter 10. |

Bottom bar: **Discard (reload from disk)** and **Save changes**. Every save makes a timestamped backup first.

Top right: **☾ DARK** and **☀ LIGHT** switch the editor's colours. The choice is remembered for the next start (in `%LOCALAPPDATA%\Darkstar\editor.json`, like the config folder) and changes nothing the bot reads.

Buttons come in three kinds: a filled one for the main action of a card, framed ones for everything else, and underlined text for cancel and close. Red means it removes or replaces something. Grey labels with a coloured dot (*installed*, *in use*) are only information and cannot be clicked.

Details on CH8 and CH2 are in the next two chapters; a full walkthrough is in [gui.md](gui.md).

---

## 7. Using the bot on the radio

### The basic pattern

1. Select a monitored frequency in SRS.
2. Key up, say the **wake word** of that radio, then your request, in one transmission:
   *"Overlord, radio check."*
3. Release the PTT. The bot recognizes the end of the transmission from the silence (or from the packets stopping).
4. It answers on the same frequency: *"Enfield 1-1, this is Overlord… Radio check, loud and clear, five by five."*

The wake word may be anywhere in the sentence — the recording keeps ~2 seconds of what came before it, so nothing gets cut off if you trigger it mid-sentence.

### What determines the answer

The bot decides in this order:

1. **Tactical request** (bogey dope / picture / threat check) → answered from the running mission via DCS-gRPC. Takes priority because it's the only source that is actually *true*.
2. **Known phrase** from `phrases.json` → the fixed answer.
3. **Otherwise** → depends on `RestrictToKnownPhrases`: either the fallback reply, or a freely generated Gemini answer.

Before any of that, with Gemini: a request that was not clearly heard is not answered but asked about — see "When the bot is not sure" below.

### All default calls at a glance

Everything the bot answers without a single line of configuration. Say the **wake word** first — the
call itself can sit anywhere in the same transmission. Each section below explains the calls in
detail; this is the reference list.

**For your pilots** there is a three-page handout of the same thing:
[kneeboard & handout](kneeboard/README.md) — ready-made PNGs to drop into
`Saved Games\DCS\Kneeboard\`, plus a PDF to print or post, in English and German. Written for
somebody flying, not for somebody configuring: what to say, what comes back, and what to do when
nothing does.

Matching is by **contained text**, so *"Overlord, Punch 1-1, requesting a picture"* matches
`picture`. All trigger lists are editable: the mission-data ones on **CH8 → Tactical replies** and **CH8 → Airfield & taxi**, the radio
check on **CH6 Phrases**, the fixed phrases in `phrases.json`.

**Mission data — needs DCS-gRPC and `DcsIntelEnabled`**

| Say | You get | Default trigger phrases |
|---|---|---|
| Bogey dope | The nearest hostile group: BRAA from your own aircraft, with aspect and type. | `bogey dope`, `bogie dope`, `bogey dobe`, `boogie dope`, `nearest bandit`, `closest contact` |
| Picture | The whole hostile air picture, grouped, from the bullseye. | `picture`, `request picture`, `say picture` |
| Threat check | The single nearest threat, short. | `threat check`, `any threats`, `threats`, `thread check`, `any threads`, `threads` |
| Declare *bullseye B for R* | What sits at that point: hostile, friendly, **furball** or clean. | `declare` |
| Spike *bearing* | What is on that bearing, including **buddy spike** when it is one of ours. | `spike`, `spiked`, `nails` |
| Alpha check | **Your own** position from the bullseye — a navigation cross-check. | `alpha check`, `position check`, `say my position` |
| Where is *callsign* | The position of a **human** player on your own side. Off by default. | `where is`, `where's`, `position of`, `say position of`, `posit on`, `locate` |
| High value target *near me / near waypoint N / on my route* | The most dangerous marked ground target or SAM site there, with coordinates in your aircraft's format. Off by default. | `high value target`, `hvt`, `ground target`, `target near`, `sam site near`; along the route also `on my route`, `along my route`, `on route`, `on my flight plan` |
| Threat circle *N* miles | Arms a standing watch around your aircraft; it warns when a hostile enters. | `threat circle`, `threat ring`, `set threat circle`, `thread circle`, `thread ring`, `set thread circle` |
| Cancel threat circle | Ends it. | `cancel threat circle`, `stop threat circle`, `threat circle off`, `cancel threat ring`, `cancel thread circle`, `stop thread circle`, `thread circle off`, `cancel thread ring` |
| Check in / check out | Coming on station and leaving it. Checking out also ends any threat circle of yours. | `check in`, `checking in`, `on station` / `check out`, `checking out`, `off station`, `returning to base` |
| Say again | The last thing you were told, repeated. Works on every radio, with or without DCS. | `say again`, `repeat last`, `repeat that` |
| …*bullseye* | Not a call of its own: added to one of the above, it forces the answer to be given from the bullseye instead of from your aircraft. | `bullseye` |

Some triggers are not English at all — `bogey dobe`, `boogie dope`, `bogie dope`, and every
`thread` spelling of `threat`. They are what the speech model regularly *hears*, and they are in
the list on purpose: `thread` is the commoner English word, so a transcriber offered the same vowel
prefers it, and a pilot who said "threat circle forty miles" perfectly correctly should not have to
say it twice. See [chapter 12.5](#125-accents-accepting-how-the-word-is-really-heard).

**Airfield — needs DCS-gRPC and `DcsAirfieldEnabled`**

| Say | You get | Default trigger phrases |
|---|---|---|
| Runway in use | The runway the wind favours, plus that wind. Needs `evalEnabled` on the DCS-gRPC server for the runway part. | `runway in use`, `active runway`, `runway request`, `which runway` |
| ATIS | Wind, temperature, pressure and the runway in use, as an information broadcast. | `atis`, `weather`, `airfield information`, `field conditions` |
| Divert | Somewhere to land: bearing, range and field elevation to the nearest airfields. | `vector to nearest`, `nearest airfield`, `closest airfield`, `divert`, `vector home` |
| Request taxi | The way to the holding point of the runway in use — distance, first turn, every runway to hold short of or backtrack on — and the QNH. On the ground at a field. | `request taxi`, `ready to taxi`, `taxi to runway`, `taxi clearance` |
| Taxi to parking | The way to the nearest free stand, after landing. | `taxi to parking`, `taxi to the ramp`, `taxi to ramp`, `request parking` |
| Say again taxi | Your last taxi instruction once more — not whatever you were told last. | `say again taxi`, `repeat taxi` |

Naming an airfield (*"Overlord, Batumi ATIS"*) asks about that one; saying nothing asks about the
field nearest your aircraft. Taxi is always from where you stand — see [Taxi instructions](#taxi-instructions).

**Always available — no mission data needed**

| Say | You get | Default trigger phrases |
|---|---|---|
| Radio check | *"Loud and clear"*, on **every** radio — and, with DCS-gRPC on, whether your name was matched to your aircraft. | `radio check`, `comm check`, `how do you read`, `how do you hear me` |

**Fixed phrases — the `phrases.json` the bot writes on first start**

These are examples to edit or delete, not part of the bot: whatever stands in that file is what it
says. They need nothing at all — no DCS, no Gemini quota.

| Say | It answers | Trigger |
|---|---|---|
| Status | *"All systems nominal."* | `status` |
| Request weather | *"Weather is clear, visibility unrestricted."* | `request weather` |
| Request RTB | *"Copy, cleared to RTB."* | `request rtb`, `requesting rtb` |

`say again` and `check in` used to be in this list and are not any more. The bot now does both
properly — a real repeat of your last reply, and a roster entry — and *"Copy, say again your last
transmission"* in answer to "say again" is the one reply that cannot be what was wanted. See
[Check in, check out, say again](#check-in-check-out-say-again).

**If you are upgrading**, your existing `phrases.json` still has both entries, and an entry there
still wins: delete the two lines to get the real calls. The same rule as the radio check — wording
you wrote yourself is never overruled by an upgrade.

One overlap is worth knowing about, because it is the kind of thing that looks like a bug:
**`request weather` contains `weather`, which is an ATIS trigger** — and mission-data calls are
decided before `phrases.json`. So with the airfield replies switched on, that call gives you the
real ATIS rather than the canned sentence. That is usually what you want; if it isn't, change one
of the two phrases.

Anything that matches none of the above goes to Gemini, or to `FallbackResponse` when
`RestrictToKnownPhrases` is on.

### Tactical calls

| Request | Example reply |
|---|---|
| *"Overlord, bogey dope"* | *"Bogey, bearing zero, niner, zero, thirty five miles, twenty two thousand, hot, group of two, type MiG-29."* |
| *"Overlord, picture"* | *"Picture: two groups. Lead group, bullseye two, seven, zero, for forty miles, twenty five thousand, two contacts, Su-27. …"* |
| *"Overlord, threat check"* | *"Nearest contact zero, niner, zero at thirty five miles, twenty two thousand."* |
| *"Overlord, bogey dope bullseye"* | Same as bogey dope, but positions given from the bullseye. |
| *"Overlord, Punch 1-1, alpha check bullseye"* | *"Alpha check, bullseye zero, one, zero, one hundred twenty two miles, twenty two thousand."* |

An **alpha check** is the odd one out: it reports *your own* position, not the enemy's, so a pilot can confirm their navigation still agrees with everyone else's. It is answered before the contact query, which means it still works when the sensor source is unusable — exactly the moment you most want to know the bot has you on scope. If your name can't be matched to a unit, you get `DcsIntelNoPositionReply` rather than a position from nowhere.

Bearings are spoken digit by digit ("zero niner zero"), because TTS would otherwise read `090` as "ninety". With `DcsIntelSlowSpeech` (on by default) there is a comma between the digits and the other numbers are spelled out as words, which keeps the voice from rushing them. Aircraft and helicopter types are announced when `DcsIntelSayContactType` is on. Aspect follows standard brevity: **hot** (nose on), **flanking**, **beaming**, **cold** (running away).

For BRAA from your own aircraft, the bot has to find *your* aircraft: it matches your SRS name against the DCS player names. If that fails — for example because your SRS name is nothing like your DCS name — it automatically switches to the bullseye format instead of refusing the request.

### Declare and spike

Two calls about one named piece of sky rather than about whatever is nearest.

| Request | Example reply |
|---|---|
| *"Overlord, declare bullseye zero three zero for four five"* | *"Hostile, two contacts, twenty five thousand, fast, MiG-29."* |
| *"Overlord, declare zero niner zero for twenty"* | Same question, but measured **from your own aircraft** — no "bullseye" in the call. |
| *"Overlord, spike two seven zero"* | *"Hostile, bearing two, seven, two, forty miles, twenty two thousand, Su-27."* |
| *"Overlord, spike one eight zero"* | *"Buddy spike, bearing one, seven, eight, twelve miles."* |

**Say the numbers however you like.** "Zero three zero for four five", "zero three zero at forty
five", "030 45" — all read the same. Spoken digits, the brevity words (`niner`, `tree`, `fife`),
"for" and "at" as the joiner, and ranges said as words ("forty five", "fifteen") all work.

**Four verdicts for a declare**, from what is within 5 NM of the point:

| Verdict | Means |
|---|---|
| **Hostile** | Only hostiles there — with the group's size, altitude, speed and type. |
| **Friendly** | Only friendlies. |
| **Furball** | Both, mixed together. Answered first and with *"do not engage"*, because it is the one verdict that changes what you do with the next few seconds. |
| **Clean** | Nothing of either side. |

Working out a furball needs **our** side as well as the enemy's, which is a second query. If that
query cannot be read — an AWACS-only contact source has no detection table for friendlies — the
reply adds *"unable to check friendlies"* instead of reporting "hostile" about a point that may
have friendlies on it.

**A spike** names the nearest contact within 15° either side of the bearing you called, measured
from your aircraft — a warning receiver gives you a rough direction, not a precise one. If the
nearest thing out that way is one of ours you get **buddy spike**, which is the whole reason the
friendly side is checked at all. Nothing known on that bearing is answered as *"clean on bearing
…, no contact known"* — which is not the same claim as "nothing is there".

Neither call is bounded by `DcsIntelMaxRangeNm`: you named the place, so that is where the bot
looks, however far from you it is.

Neither appears in the F10 menu. A declare carries a point and a spike carries a bearing, and a
menu entry carries no argument — a submenu of twelve bearings would be twelve keypresses to answer
a question you could have said in two seconds.

### Divert

*"Overlord, vector to nearest."* → *"Divert options: Kutaisi, bearing two, four, five, thirty
eight miles, field elevation 150 feet. Senaki, bearing three, zero, zero, fifty two miles."*

Bearing, range and field elevation to somewhere to land. Two fields by default
(`DcsAirfieldVectorCount`), because the nearest one is sometimes behind you; name a field and you
get that one alone, however far away it is. Answered before the weather query, so it still works
when the conditions are the thing that is broken — which is when somebody is asking.

**No TACAN channel and no tower frequency.** DCS-gRPC does not expose either, and the bot will not
invent them: a made-up channel sends a pilot who is already in trouble to tune a dead radio.
Bearing, range and elevation are real data and are all you get. The elevation is spoken for the
nearest field only — choosing between two fields needs the two bearings, and the second elevation
is noise at that point.

Divert **is** in the F10 menu: it needs nothing said out loud.

### Check in, check out, say again

Three calls about you rather than about the enemy. None of them touch DCS, which is why they are
answered before the mission data is consulted at all — a pilot asking for a repeat usually does so
because something else is already broken.

| Request | Example reply |
|---|---|
| *"Overlord, Punch 1-1 checking in"* | *"Punch 1-1, radar contact, cleared into the area."* |
| *"Overlord, Punch 1-1 checking out"* | *"Punch 1-1, radar service terminated, good day."* |
| *"Overlord, say again"* | The last thing you were told, word for word. |

**Say again** repeats any reply, not only a tactical one — the calls most often missed are the long
ones, and the longest is the ATIS. It works on every radio and with no DCS connection at all.
Asking twice gives you the same answer twice: a pilot who missed it once may well miss the repeat.
The repeat comes without an *"I say again"* preamble, because a preamble in front of a long ATIS is
in the way.

**Checking out** also ends any threat circle of yours on that radio, rather than leaving a watch
sweeping for an aircraft whose pilot has said goodbye.

**What checking in is for.** On a real net it is a courtesy. Here it can also decide who the bot
talks to **unprompted** — which is one thing only, the threat circle warning. Set
`DcsIntelCheckInGatesCalls` to `true` and only pilots who checked in get those. It is off by
default: a pilot who never learns the phrase would otherwise lose a warning they used to get, and
lose it silently. Asking for a threat circle counts as checking in, so a request can never be
accepted and then ignored.

None of the three appear in the F10 menu: they are kept per pilot under your SRS name, while an
F10 click identifies a DCS group. The menu makes a repeat largely moot anyway — if you missed a
reply you got from the menu, click the same entry again.

### Radio check

*"Overlord, radio check"* → *"Loud and clear."*

Answered on **every** radio, whatever that frequency is configured for on CH4 — a tower, an AWACS and a tanker all answer a radio check, so refusing one because this channel is "only for airfield requests" would be absurd. It also needs no mission data at all, which is the point: when you are trying to find out whether anything works, this is the one call that always gives a straight answer.

With DCS-gRPC enabled the reply says a little more:

| Reply | What it tells you |
|---|---|
| *"Loud and clear."* | The radio works. No mission data was consulted. |
| *"Loud and clear, contact."* | The radio works **and** your SRS name was matched to your aircraft — BRAA calls will be measured from it. |
| *"Loud and clear, but no radar contact on you."* | The radio works, but your name could not be matched. Tactical calls will fall back to bullseye. Fix the name and this goes away. |

That third reply is worth knowing about: a name mismatch is otherwise invisible, and quietly turns every BRAA call into a bullseye call. If DCS-gRPC is simply slow or down, the reply falls back to the plain *"Loud and clear."* — a working radio should never be told the bot cannot see you for a reason that has nothing to do with the radio.

### Airfield calls

On the frequency of a tower the wake word is the towers' own, **ATC** by default: *"ATC, runway in use"*, *"ATC, request taxi"*. The examples below are for one radio that answers everything.

| Request | Example reply |
|---|---|
| *"Overlord, Batumi, runway in use"* | *"Batumi, runway in use one three, wind one three zero at one niner knots."* |
| *"Overlord, Kobuleti ATIS"* | *"Kobuleti information, wind two one zero at eight knots, temperature one five, QNH one zero one three, altimeter two niner niner two, runway in use two five."* |
| *"Overlord, runway in use"* (no airfield named) | The airfield nearest your aircraft. |

The runway is the end with the most headwind, from live mission weather. Needs `evalEnabled = true` on the DCS-gRPC server for the runway part — see [chapter 8.4](#84-runway-in-use-and-atis).

### Taxi instructions

| Request | Example reply |
|---|---|
| *"Overlord, Punch 1-1, request taxi"* | *"Punch 1-1, taxi to holding point Alpha, runway two seven, 1350 meters, first turn left in 150 meters, hold short runway three one in 600 meters, QNH one zero one three, altimeter two niner niner two."* |
| *"Overlord, taxi to parking"* | *"Punch 1-1, taxi to parking, stand 12, 800 meters, first turn right in 200 meters."* |
| *"Overlord, say again taxi"* | The last taxi instruction once more. |

The runway is the runway in use — the one *runway in use* names, chosen by the wind — and the holding point the one nearest its start, so the whole length is yours. The holding point gets its letter from the [airfield charts](#airfield-charts-letters-and-frequencies) where that is certain, otherwise the runway alone is said. DCS's taxiway networks carry no names, so the way is said as it can be: the distance, the first turn, and every runway on the way with where to hold short of it, in metres from where you stand. Parking is the nearest free stand for airplanes, by taxi distance.

Where the only way runs **along** a runway — an island field without a parallel taxiway — that is a **backtrack**: *"backtrack runway two seven in 250 meters for 1000 meters"* means you reach the runway after 250 m and then taxi 1000 m along it against the direction of 27, towards its threshold. In the direction in use it is *"taxi along runway two seven"*. One stretch along a runway is one instruction, not a hold short at each end.

Taxi is from where your aircraft stands, whatever field you name: on the ground, within `DcsAirfieldAtFieldNm` of a field and no more than 50 m above it — otherwise `DcsTaxiNotOnFieldReply`. The bot has to find your aircraft, so your SRS name has to match it as for BRAA, or use the F10 menu, which needs no name. The QNH comes with the request for taxi, because it is set before take-off.

Without a network for the field — no DCS installation on the bot's machine, a map nobody checked — the instruction still comes, without the way: *"taxi to holding point runway two seven"*. *Say again taxi* repeats your last instruction for twenty minutes; the general *say again* would repeat whatever you were told last. In the F10 menu the three calls appear on the ground near a field, on the radio wheel under *Airfield*. They need DCS-gRPC 0.7 or later, which reports the aircraft's map position.

### Threat circle: a standing watch

Instead of asking again and again, a pilot can arm a watch around their own aircraft:

| On the radio | What happens |
|---|---|
| *"Overlord, threat circle forty miles"* | *"Threat circle active, forty miles."* — plus how many contacts are already inside. |
| *"Overlord, threat circle"* | Same, using the configured default radius. |
| *(a hostile enters the circle)* | *"Enfield 1-1, this is Overlord… Threat, bearing zero, niner, five, twenty two miles, twenty two thousand, hot, type MiG-29."* |
| *(a hostile jet within three miles)* | *"… Merged, MiG-29."* |
| *(a contact gone from the scope for 30 s)* | *"… Faded, MiG-29, last seen bearing zero, niner, five, eight miles."* |
| *(it is shot down)* | *"… Splash one MiG-29."* — or *"Good kill, splash one MiG-29."* if it was you. |
| *"Overlord, cancel threat circle"* | *"Threat circle cancelled."* |

The circle **moves with the aircraft** — it is always centred on where the pilot is now, not where they were when they asked. The radius can be spoken as digits or words ("forty", "twenty five", "one hundred").

Each contact is announced **once per circle**: a bandit that leaves and comes back does not trigger a second warning, so a contact loitering at the edge can't turn into a stream of calls. Only one that **faded** — off the scope, not merely out of the circle — is warned about again if it pops up. If several hostiles enter at once, the nearest ones are called first and the rest follow on the next sweeps rather than occupying the frequency all at once.

After the warning the circle **stays with the fight**:

- **Merged** — a hostile jet within 3 NM, the same visual arena. Once per contact and at most every 30 seconds, so a furball is not a stream of "merged". Never for helicopters. With a jet inside 10 NM the circle is checked every 3 seconds instead of every 15, or the merge would fall between two checks.
- **Faded** — a contact you were warned about has been off the scope for 30 seconds, with where it was last seen. Radar contact lost, **not** a kill: DCS removes aircraft for other reasons too.
- **Splash** — a contact you were warned about is destroyed, whoever shot it; *good kill* when you shot down a hostile aircraft yourself, even one that never entered your circle. From DCS's kill and crash events.

Each of the three can be switched off on its own (CH8 → Tactical replies → Threat circle).

A circle ends when the pilot cancels it, after the configured time limit, or when the pilot leaves the mission (slot change, logout, shot down). Warnings wait for a pilot who is currently transmitting — but only briefly, since a late threat call is worse than a slightly overlapping one.


### Asking where a friendly is

*"Overlord, where is Springfield 2-1?"* → *"Springfield 2 1, bullseye two, seven, zero, for forty miles, twenty two thousand, heading zero, niner, zero."*

**Off by default** (`DcsIntelFriendlyPositionEnabled`), and that default is a statement about your server rather than a setting to click past — see [chapter 5.1](#51-configjson) for the reasoning. What it does when it is on:

- Only **human players** are ever found. An AI flight is not a player somebody can ask about.
- Only your **own coalition**. A caller whose coalition SRS cannot determine is refused outright rather than guessed at (`DcsIntelFriendlyUnknownCoalitionReply`).
- The **name has to follow the trigger phrase**: *"where is Springfield 2-1"* works, *"Springfield 2-1, where are you"* does not — the bot takes what comes after the trigger as the name. Pronouns name nobody, so *"where is he?"* is answered with `DcsIntelFriendlyNoNameReply` instead of a search for a pilot called "he".
- Asking about **yourself** is answered as an alpha check, not as "bearing zero zero zero, zero miles".
- A pilot who is not in the mission right now gives `DcsIntelFriendlyNotFoundReply`. The bot never reports a position it could not measure.

Like every other tactical reply this can be restricted to specific frequencies (CH4 → *friendly positions*), which is how a server puts it on one squadron channel and nowhere else.

### High value ground targets

*"Overlord, Enfield 1-1, high value target near waypoint three"* → *"Enfield 1-1, high value target near waypoint three: SA-11 site, four miles north-east of waypoint three. Coordinates three seven tango, golf golf, one six six one eight, zero niner seven seven four, elevation 1240 feet."*

**Off by default** (`DcsTargetEnabled`, CH8 → Tactical replies). DCS-gRPC sees every unit in the mission, not what anybody has scouted — so the bot only gives away what the mission maker chose to make known:

- **Ground groups and static objects whose name starts with a prefix**, `HVT-` by default. *HVT-Command_Post-2* is announced as *"Command Post"*: the prefix, the separators and a trailing count are dropped.
- **SAM sites**, prefix or not, while `DcsTargetIncludeSamSites` is on. A site is a group with a launcher; a lone radar is not one. It is named after its system (*"SA-11 site"*) and placed on its launcher.
- **Never aircraft and never ships.** Air threats are the threat circle's and the bogey dope's.

**Where it looks** is decided by the call:

- *"high value target near me"* (or no place at all): within `DcsTargetNearMeRadiusNm` of your aircraft, given as bearing and range from you.
- *"… near waypoint three"* / *"… steerpoint 12"*: within `DcsTargetNearWaypointRadiusNm` of that waypoint, given as distance and direction from it.
- *"… on my route"*: near any waypoint of your flight plan after the start; the answer names the waypoint.

**One target, the most dangerous one**: the longest SAM reach first, then the nearest. A marked target that is not a SAM site ranks below every SAM site in the area — an SA-10 next to your target is the thing to know about first.

**The coordinates come in your aircraft's format**, by DCS type (`DcsTargetCoordinateFormats`): MGRS for the A-10, Apache, Kiowa and Gazelle; degrees and decimal minutes (DDM) for the Viper, Hornet, Strike Eagle, Tomcat, Mirage and JF-17; degrees, minutes, seconds (DMS) for the Harrier, Black Shark and Hind. Every other type gets `DcsTargetDefaultCoordinateFormat`. Spoken figure by figure, and — with `DcsTargetSendText` and `DcsTargetMarkOnMap` — also on screen and as a map mark, both for your flight only. That is where you copy them from; the radio is the cross-check.

**Waypoints come from the mission file**, which has three consequences worth knowing before you rely on them:

- They are numbered as in the mission editor and on the F10 map, the start being 0. The F-16 counts steerpoints from 1, so its STPT 4 is waypoint 3.
- A route changed in the cockpit is not seen; the bot knows the plan, not what you typed in.
- Reading them needs `evalEnabled = true` on the DCS-gRPC server ([8.4](#84-runway-in-use-and-atis)). Without it *near waypoint* and *on my route* get `DcsTargetNoRouteReply`; *near me* works either way.

**For the mission maker:** name a ground group or static object `HVT-Something` to make it a target, and nothing else. SAM sites are found by launcher type, from SA-2 to SA-19, Hawk, Patriot, NASAMS, Roland, Rapier, Chaparral, Avenger, Linebacker and HQ-7. Launchers from asset packs are added with `DcsTargetExtraSamTypes`, e.g. `"CHAP_TorM2=SA-15C=8"`.

**In the F10 menu** as *Target near me* and *Target on my route*. *Near waypoint N* stays spoken — a number is no menu entry. On the radio wheel both are under *Position ▸*, beside the alpha check, and grey while the server has them off. Like every tactical reply it follows the radio's tactical role on CH4.

### When the bot is busy

Two things can make a reply sound different from what you expect, and both are deliberate.

**"Message received, standby."** If transcription and the reply take longer than `AckAfterSeconds` (counted from the wake word), the bot says so rather than leaving you wondering whether it heard you. The real answer follows when it is ready; if it arrives in time, you never hear the acknowledgement at all. It is sent with that radio's own callsign and never talks over a pilot who is still transmitting.

**"Standby, working other traffic."** That is the per-pilot rate limit (`RateLimitMaxRequests` per `RateLimitWindowSeconds`, 6 per 2 minutes by default). It exists because every transmission costs a Gemini call and occupies the frequency while the answer is spoken, so one pilot — bored, annoyed at being misheard, or with a stuck transmit key feeding cockpit noise — could otherwise exhaust the quota for everybody and block the channel at the same time.

Three details are worth knowing when you run into it:

- It is a **sliding window**, not a cooldown: three questions in quick succession and then ten minutes of flying never leave you waiting.
- **Refused transmissions are not counted.** Retrying does not push the window forward — a limit that turned into a ban is not what was configured.
- The refusal is **spoken once and then silent**. Repeating it would occupy exactly the frequency it is protecting. Both cases are in the log, so a pilot who says they were ignored can be checked rather than believed or doubted.

Finally: if there was nothing intelligible in the transmission at all, you get a request to repeat rather than a guess.

### When the bot is not sure

A misheard request answered confidently is worse than no answer: the pilot acts on a picture nobody asked for. So the bot does several things, all on by default in CH5 Speech → "Understanding requests".

**It hears names better** (`SpeechMissionHints`). With every transmission the transcriber is told which names it is likely to hear right now: the bot's own callsigns, the pilots on SRS and — with airfield replies on — the mission's airfields. This works with Gemini and with Whisper. Only names are passed, never a request phrase, which would turn every mumble into that request (see 5.3).

**It asks back instead of guessing** (Gemini only, `ConfirmUnclearRequests`). Gemini also says whether every word was clearly audible, and which request it thinks was meant. If a request was not clearly heard, or the words contain none but one was evidently meant, nothing is carried out. The bot asks:

*"Enfield 1-1, this is Overlord… Say again, did you request bogey dope?"*

Answer within 30 seconds with the wake word and a yes — *"Overlord, affirm"* — and the request is carried out. *"Overlord, negative"* gets *"Copy, disregard."* Anything else, a new request for instance, drops the question and is handled as usual; *"Overlord, say again"* repeats the question and keeps it open. The words are `ConfirmAffirmTriggers` and `ConfirmNegativeTriggers`. Only requests answered from mission data are asked about — never a radio check or a fixed phrase.

**It says what it understood** (`ReadBackRequests`). Answers from mission data start with the request: *"Bogey dope. Bogey, BRAA two seven zero, thirty…"*. Hearing the wrong request named tells you at once that you were misheard. Answers that already start with it (*"Alpha check, …"*) stay as they are.

**It corrects what it heard** (`CorrectTranscripts`). Before anything reads the transcript, radio words the transcriber spells its own way are put right (*"bogie dope"*, *"A T I S"*, *"bulls eye"*), and a word a letter or two off the callsign of somebody on SRS becomes that callsign — *"where is Mobeus 1-1"* finds Mobius 1-1, and *"Mobius eleven"* or *"Mobius twenty one"* are understood as 1-1 and 2-1. Request words are never changed into anything, so this can only fix spelling and names. Your own corrections (5.4) go further.

**It learns from what went wrong.** Every transmission it heard and could not answer goes to `speech-review.json`, commonest first. The config editor shows that list on CH7, and one click turns a recurring miss into a correction. If the bot keeps mishearing you, tell your server admin what you said.

Each question, answer and verdict is in the log under `[Confirm]`, each correction under `[Correct]`; what Gemini was unsure of is in the `[STT]` line beneath the transcript.

### Multiple radios

Every radio answers only to its own wake word and with its own callsign. A tanker frequency can run as "Texaco" while the AWACS frequency runs as "Overlord", both at the same time, each with its own conversation.

### Different voices per radio

Each radio can also have **its own voice** (`Radios[].Voice`, or the field on CH4). Leave it empty and the radio uses the global `VoiceName` from CH5; leave that empty too and ExternalAudio picks one. All towers together get theirs in [one field](#the-towers-wake-word-and-voice). With three radios configured this is the difference between one bot answering on three frequencies and three people on the net:

```json
"Radios": [
  { "FrequencyHz": 251000000, "Modulation": "AM", "Callsign": "Overlord", "Voice": "Microsoft Hazel Desktop" },
  { "FrequencyHz": 127500000, "Modulation": "AM", "Callsign": "Texaco",   "Voice": "Microsoft David Desktop" },
  { "FrequencyHz": 133000000, "Modulation": "AM", "Callsign": "Tower",    "Voice": "Microsoft Zira Desktop" }
]
```

**Find out what you actually have** with the **List available voices** button on CH4 (or CH5), which runs `DCS-SR-ExternalAudio.exe --help` and shows the result. That list is the only one that counts, and it is usually shorter than you expect:

> ExternalAudio speaks through Windows' older SAPI5 interface. The modern "natural" voices of Windows 11 — Aria, Guy, Ryan and the rest — are OneCore voices, and SAPI5 usually cannot see them. If a voice appears in the Windows settings but not in this list, that is why; it is not a configuration mistake. A stock English Windows typically has *David* and *Zira* (en-US); *Hazel*, *George* and *Susan* (en-GB) arrive with the British language pack.

A name that isn't available fails **silently** — the transmission simply doesn't happen. Two things make that visible: the startup log names each radio's voice, and an `[ExternalAudio:ERR]` line appears when the tool complains. If a radio goes quiet after a voice change, look there first.

**Assigning one without typing it:** press **Pick a voice** on the radio in question and click a name — or click the VOICE field itself, which drops the same list down. Both write the exact spelling, which matters because a voice name is matched literally and a typo fails the silent way described above. On CH5 the chips under the global voice field do the same for the default.

**Listening before choosing:** the speaker button 🔊 beside every voice — in *Voices on this machine* and *Pick a voice* on CH4, next to each radio's VOICE field (*Listen*), under the global voice on CH5 and beside the PILOT VOICE on CH8 — speaks a sample sentence on **this PC's speakers**. It uses the same Windows voices ExternalAudio speaks with, so a voice that plays there works on the radio; one that is missing says so instead of playing another voice. Pressed again, it stops.

If the editor says Windows lists a voice but cannot start it, the entry is left over from a voice that was removed or damaged: reinstall it or pick another, since the radio cannot use it either. Darkstar's Piper voices always begin with `piper:`; names like `piper-en_GB-cori-high` were put into Windows by another program.

What it says is a picture call with the radio's callsign, or for the pilot voice a bogey dope request. **TEST SENTENCE FOR THE LISTEN BUTTONS** on CH5 replaces that with a sentence of your own (`{callsign}` is filled in); it is kept in the editor's `editor.json`, not in `config.json`. An empty voice field plays what ExternalAudio picks by itself (female, en-GB, unless `--gender`/`--culture` in the extra arguments say otherwise). Cloud voices (Azure, Google) cannot be played here — only over SRS — and the radio's own sound effects are not part of the preview.

Piper voices (`piper:…`, see below) play too — made by Piper exactly as the bot makes them, so the first sound takes a moment.

#### Getting more SAPI5 voices

There is no download link for this. Windows has been installing OneCore voices for years, ExternalAudio reads the SAPI5 list, and the two barely overlap — so the honest answer is three routes, cheapest first. After every one of them, press **List available voices** and believe that list rather than the Windows settings.

**1. A Windows language pack.** Settings → Time & language → Language & region → add a language, then its speech features. Free and reversible, so try it first. It is a coin toss: the older "… Desktop" voices do show up for SAPI5, the modern natural ones don't.

**2. Copy a voice into the SAPI5 registry branch.** The voices Windows hides from SAPI5 live under `HKLM\SOFTWARE\Microsoft\Speech_OneCore\Voices\Tokens`. Export the one you want, change `Speech_OneCore` to `Speech` in the exported `.reg` file, merge it back. Back up the registry first.

> If your ExternalAudio build is 32-bit it reads `HKLM\SOFTWARE\WOW6432Node\Microsoft\SPEECH\Voices\Tokens` instead, and the entries have to go there as well. Rather than working out which build you have, do one of them and press **List available voices** — if the voice isn't there, it was the other branch.

**3. [NaturalVoiceSAPIAdapter](https://github.com/gexgd0419/NaturalVoiceSAPIAdapter).** A third-party SAPI5 engine that hands the Windows 11 Narrator and Azure voices to any SAPI5 program, this bot included. It is the only way to get genuinely good voices without leaving SAPI — and the one route that can break under you. Its own author calls it "more like a hack than a proper solution": it uses keys extracted from system files, a Windows update can stop it working, and the newest Narrator voices already don't work with it. Install the 32-bit and 64-bit versions both, since which one matters depends on ExternalAudio.

If none of that appeals, the next section is the better answer: the cloud voices need no registry work and sound better than anything on this list.

#### Much better voices: Azure or Google

Locally installed voices sound like a speech computer. ExternalAudio can also speak through Azure AI Speech or Google Cloud Text-to-Speech, whose neural voices sound like a person. Both need an account and cost money per character, and both work today through `ExternalAudioExtraArgs` (CH5):

```json
"ExternalAudioExtraArgs": "--azureCredentials=\"YOUR_KEY;westeurope\"",
"VoiceName": "en-US-AndrewNeural"
```

For Google it is `--googleCredentials="C:\path\credentials.json"` with a name like `en-US-Wavenet-D`. The credentials apply to every radio; the voice name is still per radio, so a cloud account gets you three genuinely different-sounding controllers.

Those names never appear under **List available voices** — that button asks *this machine*, which has never heard of them. Type them in by hand.

#### Natural voices on this PC: Piper

Piper is a neural text-to-speech engine that runs on the bot's PC: voices that sound like a person, no account, nothing sent anywhere while speaking. It is optional — SAPI stays the default, and Piper is never started until a voice field names a Piper voice.

1. CH5 Speech → **Piper voices** card → **Download Piper** (about 21 MB, Piper's GitHub release 2023.11.14-2).
2. In the list below it, **Download** a voice (about 63 MB each), then 🔊 to listen.
3. **Use as TTS voice** makes it the global voice; **Pick a voice** on CH4 lists it for a single radio, and CH8's PILOT VOICE takes one too. Its name has `piper:` in front, e.g. `piper:en_US-joe-medium`.
4. Save and restart the bot. The startup log says `[Piper] piper:en_US-joe-medium ready` — or what is missing.

**How it reaches the radio:** Piper writes the reply as a WAV, Darkstar turns it into an Ogg file, and `DCS-SR-ExternalAudio.exe --file` sends it, so SRS sees the same official tool as always. That costs about half a second per reply. If Piper or the voice is missing, the reply still goes out — in ExternalAudio's default voice, with a `[Piper]` line saying why.

**Licences** are each voice's own and shown next to it, from its model card on Hugging Face. Several — ryan, hfc_male, hfc_female, lessac — are for non-commercial use only. Piper itself is MIT-licensed.

**Why these versions:** the last Piper with a Windows program is 2023.11.14-2. The voices on Hugging Face have since been retrained for Piper 1.5, which exists only as a Python package, so the editor downloads them at revision `v1.0.0` — the set made for this Piper. A voice added by hand must come from that revision too: `.onnx` and `.onnx.json` side by side in `piper\voices`.

**Pace:** **PIPER PACE** (`PiperLengthScale`, default 0.9) — 1 is the voice's own pace, smaller is faster. **Where it lives:** always in `piper\` inside the bot's folder, beside `logs\` and `recordings\` — the program, `voices\` and `temp\` for the files of the moment. Not a setting: so everything of the bot on a server is in one place, and the service reaches it. The installer creates the folder and removes it on uninstall.

#### Asking for a kind of voice instead of a name

Also via `ExternalAudioExtraArgs`: `--gender=male`, `--culture=en-GB`. ExternalAudio then picks any matching voice. Worth preferring when the bot is installed on machines whose voice list you don't know — a name that doesn't exist there fails, a gender request doesn't.


### One tower per airfield

A Caucasus mission has a dozen or more airfields. Rather than typing a radio entry for each, press **Generate from the running mission** on CH4: it reads the airfield list out of the mission that is loaded right now and makes one radio for **every** airfield on it — callsign `<airfield> Tower`, airfield requests on, tactical off. Your own radios are kept and their frequencies are skipped rather than reused. Two airfields that would shorten to the same callsign keep their whole names: "Krasnodar-Center Tower" and "Krasnodar-Pashkovsky Tower".

```
131.000 MHz (AM): wake word "ATC", callsign "Batumi Tower",   answers: airfield
133.000 MHz (AM): wake word "ATC", callsign "Kobuleti Tower", answers: airfield
134.000 MHz (AM): wake word "ATC", callsign "Kutaisi Tower",  answers: airfield
```

Two things about that output are deliberate, and both are about failures rather than taste.

**The frequencies are the airfields' own.** Batumi's tower is on 131.000 VHF or 260.000 UHF in DCS and on every kneeboard, and the generator puts it there (`TowerPlanFrequencies`; the numbers come from the [airfield charts](#airfield-charts-letters-and-frequencies), since DCS-gRPC does not report them).

On large maps several airfields share a number. One whose VHF frequency is taken gets its own UHF one, or the other way round; only with both taken or none on file — a FARP, a map without charts — is one **invented**, counted up from `TowerPlanBaseMHz` in steps of `TowerPlanStepMHz` (above 151.975 MHz it goes on at 225.000, where aircraft radios can be tuned). The notes under the button name both kinds. Those your pilots cannot look up anywhere, which is what the next section is for. `Invented` numbers all of them, as older versions did.

**All towers share one wake word**, `ATC` unless you change it ([below](#the-towers-wake-word-and-voice)). It is tempting to make each tower answer to its airfield's name. Don't: "Kobuleti" and "Senaki-Kolkhi" through a small English speech model, spoken by a non-native speaker, is precisely the failure that [chapter 12.5](#125-accents-accepting-how-the-word-is-really-heard) exists for — and as a *wake word* a miss means the bot never reacts at all, with nothing in the log to show for it. The **frequency** identifies the airfield. A pilot says one word they can pronounce, and the bot answers as "Batumi Tower".

**Generating again replaces the towers of last time**; the list does not grow. The editor asks the mission first and then shows a notice: how many towers are deleted, how many are made, and which of the old ones the new mission does not have. Only **Replace the towers** overwrites them, **Cancel** leaves everything as it was. Frequencies you changed on a generated tower are lost; its voice and "the transmit key is enough" stay with the tower of the same callsign.

A mission that reports no airfields deletes nothing. **Remove N generated tower(s)** takes them out without making new ones — or delete single towers you do not need in the list.

A radio counts as generated when all four of these hold:

- its callsign ends with the configured suffix,
- it answers airfield requests,
- it answers nothing else,
- it has no wake word of its own.

A hand-built radio matching all four is indistinguishable from a generated one and goes with them. Hence two safeguards: the button names what it is about to remove, and nothing is written until you press **Save changes**. With an empty callsign suffix there is no fingerprint left worth trusting, so the button refuses and says so rather than guessing.

Is one tower per airfield better than a single tower for all of them? Performance barely enters it: the speech model is loaded once and shared, and a detector only works when audio arrives on *its* frequency, so idle towers cost a few MB of memory and no measurable CPU. The one real argument is that replies are serialised per radio — with a single tower, two pilots at different airfields wait for each other; with one each, they don't. The airfield itself is resolved from the pilot's position either way, so both are correct.

### The towers' wake word and voice

Who calls the tower says something else than who calls the AWACS, and hears somebody else answer. Both are set once for all towers, on **CH4 Radios → Towers: wake word and voice**:

- **`TowerKeyword`** — `ATC` by default: *"ATC, Punch 1-1, request taxi."* On the towers it **replaces** the global wake word; "Overlord" no longer does anything there. Empty = the towers use the global one, as they used to.
- **`TowerVoiceName`** — the voice of all towers. Empty = the global voice.

A tower here is every radio with airfield requests **On** and tactical requests **Off**, generated or made by hand. A wake word or voice set on the radio itself goes first. The F10 markers, the startup message and the tune-in greeting name the right word by themselves.

`ATC` is short and spoken letter by letter, which is harder for the small speech model than a word. What it usually makes of it (`a t c`, `eighty see`) is accepted without an entry, and the startup log says if the model does not know a wake word. If it is missed too often with your pilots: measure it as in [12.5](#125-accents-accepting-how-the-word-is-really-heard), or take an ordinary word such as `Tower`.

### Telling the pilots the frequencies

An invented frequency appears in no briefing and on no kneeboard, and nothing says which airfields have a tower at all. So the bot writes them into the mission itself at startup (`AnnounceFrequenciesEnabled`, on by default — **CH4 Radios → Announce the frequencies in game**, under the tower generator):

- **One F10 map marker per airfield**, at the airfield, naming its tower plus the frequencies that are not tied to an airfield — the AWACS, a tanker — and the wake word. This is the durable half: it stays for the whole mission and can be read whenever somebody needs it.
- **One on-screen message at startup**, for whoever is already flying. It lists the non-airfield radios in full and summarises the towers, because a dozen of them would scroll off the screen.

Markers are written to the bot's own coalition, marked read-only, and use a **fixed id range**: a restarted bot replaces its markers instead of adding a second set, so a server that restarts the bot three times in an evening does not end up with three overlapping markers per airfield. The whole range is cleared first, so a smaller mission leaves no orphans behind.

If this fails — no mission loaded, DCS-gRPC unreachable — it is logged as `[Announce]` and nothing else happens. The bot works fine without it; the pilots just have to be told the frequencies some other way.

### Greeting a pilot who tunes in

A pilot who dials in one of these frequencies and hears nothing cannot tell a working bot from a broken one. So the bot can greet them, naming the channel they reached and where the tactical radio is — which is exactly what the marker at their departure field can no longer tell them once they are airborne:

> *"Punch 1-1, Batumi Tower. Overlord is on two five one decimal zero. Say ATC to be heard."*

Nothing is asked of DCS for this. Every SRS client reports which frequencies it has tuned, in the sync and in every radio update — the bot already received that and threw it away. (A player's tuned frequency exists nowhere else: it is client-side, and neither the DCS scripting environment nor DCS-gRPC exposes it.)

It is **off by default** (`TuneInGreetingEnabled`), and that is the important part of this section. SRS has no unicast: the greeting is heard by *everybody* on the frequency, not by the pilot who caused it. A bot that talks over somebody's BRAA call while trying to be helpful is worse than a bot that says nothing, so every rule here is a brake:

- Each client is greeted **once per frequency, for the whole session** — never again, not an hour later. A pilot flipping between two presets causes one greeting, not one per flip.
- `TuneInGreetingGapSeconds` (90 by default) silences a frequency that has just had a greeting, so a **flight of four checking in together hears one**.
- A pilot who was already greeted is refused *before* that gap is looked at, so a repeat tune-in cannot push the gap out for the next pilot to arrive.
- The greeting is transmitted through the same path as any reply, so it **queues** behind whatever that radio is already saying.
- A radio the pilot has not powered up is not a tuning: slots SRS marks as disabled, and the 1 Hz placeholder frequency that comes with them, are ignored. Only a *changed* set of frequencies counts as somebody arriving, because SRS also sends radio updates for volume and encryption.
- The opposing coalition is not greeted, exactly as it is not answered (`RestrictToOwnCoalition`), and the bot's own client is filtered out before any of it — otherwise it would greet itself.

`{tactical}` lists the radios that answer tactical requests, and never the channel the pilot is already listening on. On a server without DCS-gRPC there are none, and the sentence simply does without them. Everything is logged as `[Greeting]`, with a running count.

Switch it on while the generated tower frequencies are new to your pilots. Switch it off once they know them — at that point it is one more voice on a busy frequency.

### The tower notices takeoffs and landings

A tower that only answers when asked misses the two moments a real one never misses. So, optionally, it speaks up by itself:

> *"Mobius 1-1, Batumi Tower, airborne. Contact Overlord on two five one decimal zero. Good day."*
>
> *"Mobius 1-1, Batumi Tower, welcome back. Vacate the runway when able, taxi to parking."*

DCS raises a takeoff and a landing event for every aircraft, with the airbase it happened at; DCS-gRPC streams them, the same stream the F10 menu reads. So this needs **DCS-gRPC** and a radio that answers airfield requests, and nothing on the pilots' PCs.

**Which tower speaks:** the one named after the airfield — *Batumi Tower* for Batumi, the way the tower generator above names them (a hand-built radio with that callsign counts too). With no such radio, a single airfield radio speaks for every airfield, but not at a FARP or on a ship. With several and none named for the field, nobody does.

It is **off by default** (`TowerCallsEnabled`, CH4 → *Tower calls on takeoff and landing*), for the reason the greeting is: SRS has no unicast. The rules that keep it quiet:

- **Human pilots only** — an AI flight taking off is nobody's business on the radio.
- **Only when SRS shows the pilot on the tower's frequency.** A call to somebody already on the AWACS frequency is heard by everybody but them. A pilot whose SRS name cannot be matched to their DCS name counts as not tuned (either half of `CALLSIGN | handle` is enough).
- **No welcome for a touch-and-go:** it waits a few seconds after the landing and is dropped if the pilot is airborne again; the takeoff right after a landing is not called either.
- **Once per pilot and kind within a minute** — a bounced landing raises several landing events.
- Not for the other coalition when the bot keeps to its own; queued behind whatever the radio is saying, like any reply.

`{handoff}` names the tactical radio only when exactly one exists; otherwise the sentence does without it. Both texts are editable, and an empty one switches that call off. Everything is logged as `[Tower]`.

### Taxi networks: where the routes come from

The routes of the [taxi instructions](#taxi-instructions) come from DCS's own taxi networks. Check what the bot makes of your map:

```
Darkstar.exe --taxi-check
```

Run it on the server while a mission is running (DCS-gRPC with `evalEnabled = true` in `dcs-grpc.lua`, as for the runway in use — see [8.4](#84-runway-in-use-and-atis)). It writes `taxi-check\taxi-check-<map>.html` next to `Darkstar.exe`: for every airfield whether a network was found, sample routes from three stands to the holding point of every runway direction and back to a free stand — in the words the tower uses — and a drawing of the field: every route in light blue, one of them bold, red dots where to hold short of a runway, the runway's stretch past its painted ends dashed, and lines the reader had to drop dashed purple (listed in the text with what was wrong with them).

`Darkstar.exe --taxi-check Batumi` checks one airfield. The first line, in the console and in the report, says which `Darkstar.exe` ran (your user folder written as `%USERPROFILE%`, so a report you pass on does not carry your Windows user name), when it was built and the taxi check format — if a report looks unchanged after an update, an older copy ran (the installed one, while you built a new one elsewhere).

**Where the networks come from:** every map ships one file per airfield, `Mods\terrains\<map>\AirfieldsTaxiways\*.rn4`, which DCS uses to taxi AI aircraft. The bot reads them from the DCS installation **on its own machine** and never copies them anywhere. Their format is not documented; the reader follows the work of DCS-ATC, whose author worked it out. They contain no taxiway names, so instructions name distances and turns, not *via Alpha, Bravo*.

### Airfield charts: letters and frequencies

DCS-gRPC reports neither the letters on the holding point signs nor the towers' frequencies. Darkstar brings both along, by map:

| Maps | Holding points | Tower frequencies |
|---|---|---|
| Persian Gulf | Al Ain, Al Minhad, Havadarya; the rest from your DCS | yes |
| Caucasus | Batumi, Vaziani; the rest from your DCS | yes |
| Syria, Kola, Nevada, Normandy, The Channel, Sinai, South Atlantic, Afghanistan, Mariana Islands | from your DCS | yes |
| Germany Cold War | yes, 86 airfields | yes |

**Reading the holding points of your maps in** takes one click, once: CH8 → **Airfield & taxi** → **Airfield charts** → **Look for installed maps** → **Read all of them** (or **Read in** for one). Darkstar takes them from the taxiway signs that stand in the map, so the bot says what the pilot sees. It needs DCS on the PC the editor runs on, but no mission. Do it again after a DCS patch that changes a map. Where an airfield has no signs (Kutaisi, for one) there is nothing to read; a map whose signs are built differently says so and keeps what it had.

**The letter is said only when it is certain.** The sign has to stand near the end of the route, measured along the taxiways, with no other letter nearly as close. Expect it for some holding points, not for all: on four Persian Gulf airfields checked against DCS's own networks it named 9 of 22, and 6 of the others have no letter on their sign in DCS either. Everywhere else the instruction is what it was: *"taxi to holding point runway two seven"*. The log's diagnostics and the taxi check say why. The taxiways on the way are not named.

**Changing and adding:** CH8 → **Airfield & taxi** → **Airfield charts**. Pick a map, **Edit** an airfield: frequencies, and per holding point its letter, runway and position. **Add one where my aircraft stands** takes the position from the running mission — taxi to the sign, press it, type the letter. Your changes go to `airfield-charts.json` (see [5.5](#55-airfield-chartsjson)) and win over what ships.

**Trying it:** CH8 → **Airfield & taxi** → **Try taxi instructions** → **Load the airfields**. Pick the airfield and the runway, click a parking spot on the drawing, and the instruction is there to read and, with **Listen**, to hear; the drawing shows the route and the letters of the signs. *Has landed, taxi to parking* does the way back. Beside it stands which sign named the holding point, or why none did. It needs a running mission on that map with `evalEnabled` (chapter 8.1) — any mission, nobody has to be in it — and DCS on this PC. The words are the ones a pilot gets, except for the QNH at the end. Nothing is transmitted.

Airfields you edited are left alone when a map is read in. The frequencies are those of DCS as in [pydcs](https://github.com/pydcs/dcs).

**One mission per map:** the check needs a running mission on the map it reads, but nothing in it. `dcs\Missions\TaxiCheck` next to `Darkstar.exe` holds an empty mission for each map — Caucasus, Nevada, Normandy, Persian Gulf, The Channel, Syria, Mariana Islands, South Atlantic, Sinai, Kola, Afghanistan, Iraq — with no units, an observer slot per side (a dedicated server greys out a mission nobody could join) and one trigger that loads DCS-gRPC at the start, as DCS-gRPC's own example mission does.

Load them one after another on the server (WebGUI, or copy them into the server's `Missions` folder), run `Darkstar.exe --taxi-check` each time, and every map gets its own `taxi-check-<map>.html`. A map that is not installed is refused by DCS; skip it.

That trigger runs `GRPC.load()` in `pcall`: if DCS-gRPC is already started by `autostart = true` (chapter 8.1), the second start fails harmlessly and `dcs.log` gets one line, `Darkstar taxi check: GRPC.load: …`. The mission must not be paused — a server set to pause without clients answers nothing until you unpause it. If the WebGUI still greys a mission out, the lines around `unsupported mission` in `dcs.log` say why.

**Finding DCS:** `DcsInstallFolder` (CH8), or automatically — the folder the chat bridge hook reports (update the hook on CH8 to get this; it writes `dcs-folder.txt` into the bridge folder), the registry, Steam and the usual folders. A bot running as a Windows service sees none of your registry, which is what the hook is for. The report lists every place it looked.

### Giving a frequency a job

By default every radio answers everything. Splitting the jobs is how you get a tower: on **CH4 Radios**, each radio has a three-way switch for **tactical requests** (bogey dope, picture, threat check, threat circle) and for **airfield requests** (runway in use, ATIS).

| | Meaning |
|---|---|
| **Default** | Follow the global switch — what every configuration did before this existed. |
| **On** | This radio answers them. |
| **Off** | This radio never does, whatever the global switch says. |

A two-frequency plan then looks like this:

| Frequency | Wake word | Callsign | Tactical | Airfield |
|---|---|---|---|---|
| 251.000 | Overlord | Overlord | On | **Off** |
| 252.000 | Tower | Batumi Tower | **Off** | On |

Ask the tower for a bogey dope and you get sent where you should have called:

> *"Tower, bogey dope."*
> *"Punch 1-1, this is Batumi Tower… Contact Overlord on two five one decimal zero."*

That only happens when **exactly one** other radio serves the request. With two towers configured there is no single right answer, so the bot doesn't invent one — the transmission falls through to `phrases.json` as any other would. Clearing `WrongChannelReply` switches the handoff off entirely.

The global switches stay the master: a radio can narrow what the bot does, never widen it. Turn `DcsAirfieldEnabled` off and no radio answers ATIS, however its own switch is set — the config editor greys the buttons out and says so. Phrases and free answers always work on every radio.

The startup log states each radio's job, which is the quickest way to check the plan is what you meant:

```
Wake word detection active (Vosk, offline), 2 radio(s):
  251.000 MHz (AM): wake word "Overlord", callsign "Overlord", answers: tactical
  252.000 MHz (AM): wake word "Tower", callsign "Batumi Tower", answers: airfield
```

### Things that are normal

- **The bot doesn't hear itself.** Its own voice is ignored on every radio — otherwise it would answer its own answer forever. Pilots are heard while it talks: a call into a running reply is answered after it. Its voice gets back in only when a pilot presses the key while a loudspeaker next to the microphone plays the reply; a headset prevents that.
- **A reply takes a moment.** Transcription plus generation is typically 2–5 seconds. The standby acknowledgement (`AckEnabled`) exists to bridge exactly that gap.
- **It only listens while somebody presses the transmit key in SRS.** On a monitored frequency, that is; it has no access to any microphone, and between transmissions nothing runs. The intercom is not heard.
- **It only reacts to the wake word.** Every transmission is transcribed locally to look for it; one without it is ignored — unless the radio is set to [answer without it](#120-the-transmit-key-is-enough).

---

## 8. Live mission data via DCS-gRPC

DCS-gRPC is a separate, free server component that exposes a running mission over the network. The bot uses it for the tactical replies and for the mission data explorer in the GUI.

### 8.1 Installing DCS-gRPC (on the DCS side)

Per the [official documentation](https://github.com/DCS-gRPC/rust-server):

1. Download the release archive and extract it into your DCS **Saved Games** folder (typically `C:\Users\<name>\Saved Games\DCS` or `…\DCS.openbeta_server`). Afterwards you have `Scripts\DCS-gRPC\`, `Mods\Tech\DCS-gRPC\` and `Scripts\Hooks\DCS-gRPC.lua` there.

2. Add this line to `MissionScripting.lua` in the DCS install folder (`…\DCS World\Scripts\MissionScripting.lua`), directly after `dofile('Scripts/ScriptingSystem.lua')`:

   ```lua
   dofile(lfs.writedir()..[[Scripts\DCS-gRPC\grpc-mission.lua]])
   ```

3. Create `Saved Games\DCS\Config\dcs-grpc.lua` so the server starts with every mission:

   ```lua
   autostart = true
   host = "127.0.0.1"   -- "0.0.0.0" if the bot runs on a different machine
   port = 50051
   ```

4. Start DCS and load a mission. To verify, look for `GRPC` entries in `Logs\dcs.log`, or for a `Logs\grpc.log` file.

> **Note:** DCS-gRPC 0.7.x has no authentication of its own. If the host listens on `0.0.0.0`, anyone who can reach that port can read mission data — restrict it with your firewall.

### 8.2 Connecting the bot

1. GUI → **CH8 DCS-gRPC → Server & test** → switch **Enable DCS-gRPC** on, check address and port.
2. **Test connection.** A successful test also proves that a mission is actually running, because it asks for the mission's in-game time.

### 8.3 Turning on the tactical replies

Still on CH8, now under **Tactical replies**:

- Switch **Answer tactical requests from mission data** on.
- **Contact source** and **AWACS unit name:** together they decide where contacts may come from — see below.
- Adjust range, group count and the trigger phrases as you like.
- **"Try it without flying"** shows the exact sentence the bot would speak, plus where the data came from — nothing is transmitted.

Switching this on also enables the requests that are about **people** rather than the enemy, and both of those are answered before the contact query, so they keep working when the sensor source is unusable:

- **Alpha check** — the caller's own position from the bullseye. On by default with the tactical replies; its trigger phrases sit in the same card.
- **Friendly positions** — where another human player on the caller's own side is. Its own card, and deliberately **off** even once tactical replies are on: see [7 → Where is somebody](#where-is-somebody) for why, and for what it refuses.

A **radio check** needs none of this and works without DCS-gRPC entirely, but gains a line about whether the bot has the caller on scope once it is connected — which is the fastest way to find a name mismatch between SRS and DCS.

#### Where the contacts come from

Two settings decide this: **Contact source** (`DcsIntelContactSource`) and the **AWACS unit name**.

| Mode | AWACS sensors | God's eye | "Sensors see nothing" means |
|---|---|---|---|
| **AWACS sensors, mission data as fallback** (default) | used when a unit is named | used as fallback | fall back to mission data |
| **AWACS sensors only** | required | **never** | a clean picture is reported |
| **Mission data only** | ignored | always | — |

In the **default** mode the bot asks the unit's sensors first and uses plain mission data whenever they deliver nothing — on an error, a missing unit, *and* on an empty detection table. That last case matters: DCS only fills the detection table for **AI-controlled** units, so a player-flown AWACS always returns an empty list, and over the API "currently sees nothing" is indistinguishable from "can never see anything". Taking it at face value would make the bot call "picture clean" while ten bandits are inbound. The price of that safety is that while your AWACS detects nothing, you silently get god's eye.

**AWACS sensors only** turns that off: what the unit detects is what gets reported, and an empty table is answered honestly as "picture clean". This is the realistic setting — but only with an **AI** AWACS, since a player-flown one will always look blind. If the sensor call fails, or no unit is named, the bot says "no tactical data" instead of pretending the sky is empty, and a threat circle skips that sweep rather than implying the airspace is clear.

**Mission data only** ignores the unit name entirely and always reports every hostile aircraft.

Which source was actually used is in every `[Intel]` log line (`source=AWACS 'Overlord-1' sensors` or `source=mission data (god's eye)`), and *"Try it without flying"* shows the same — the quickest way to check you aren't silently running on the fallback.

### 8.4 Runway in use and ATIS

On CH8 → **Airfield & taxi**, under **Answer "runway in use" and ATIS calls**. Once it is on, a pilot can ask:

> *"Overlord, Batumi, runway in use."*
> *"Batumi, runway in use one three, wind one three zero at one niner knots."*

> *"Overlord, Kobuleti ATIS."*
> *"Kobuleti information, wind two one zero at eight knots, temperature one five, QNH one zero one three, altimeter two niner niner two, runway in use two five."*

#### You don't have to pronounce the airfield

Airfield names are the weakest part of this: "Mineralnye Vody", "Kobuleti", "Batumi" are exactly the words speech recognition gets wrong, and a mis-transcription that happens to match a *different* airfield gives a confidently wrong answer.

So the bot uses **where you are** first, and the name only as a tiebreaker. Sitting on the ramp at Batumi:

> *"Overlord, active runway for Punch 1-1."*
> *"Punch 1-1, this is Overlord… Batumi, runway in use one three, wind one three zero at one niner knots."*

No airfield spoken at all. Two things make that work:

- **Within `DcsAirfieldAtFieldNm` (5 NM by default) of an airfield's centre, your position decides** — parked, taxiing or in the circuit. A garbled word that looked like another airfield's name is ignored. Naming a *different* airfield deliberately still works: it is reported, and the log notes that you were somewhere else.
- **Saying your own callsign identifies you**, as a second route when your SRS name and your DCS name don't line up. "for Punch 1-1" and "for Punch one one" both work — spoken digits are turned back into figures before matching, and two pilots named in one transmission is refused rather than guessed at. This helps the tactical replies too: the same lookup decides whether a bogey dope can give BRAA from your aircraft or has to fall back to bullseye.

Airborne and more than `DcsAirfieldMaxDistanceNm` (60 NM) from anything, with no airfield named, the bot asks which one rather than reporting a field hundreds of miles away as if it were yours.

The reply always names the airfield it used, and the log line says how it was chosen (`the pilot is at it, 0.3 NM from the centre` / `named in the request` / `nearest to the pilot, 12 NM`) — so a wrong pick is audible and traceable rather than silent.

#### One setting on the DCS-gRPC server

Wind, temperature and pressure have proper DCS-gRPC calls. **Runway headings do not.** They exist only as `Airbase.getRunways()` inside DCS, which DCS-gRPC exposes exclusively through its `Eval` method — and `Eval` is **disabled by default**.

So, on the machine DCS-gRPC runs on, in `Saved Games\DCS\Config\dcs-grpc.lua` — on a dedicated server the Saved Games folder of the server, e.g. `Saved Games\DCS.server\Config\` — add the line:

```lua
evalEnabled = true
```

The file is optional and often does not exist yet: then create it as a plain text file with just this line (with Notepad, watch that it does not become `dcs-grpc.lua.txt`). If it exists, change an existing `evalEnabled = false` rather than adding a second line. Lines already in it, such as `autostart = true`, stay.

DCS-gRPC reads the file when it starts, so restart the mission (or DCS) afterwards. Without it the bot still reports the weather and says *"runway unknown"* — and writes one log line naming exactly this setting rather than failing silently.

Since `Eval` runs arbitrary Lua, it is worth knowing what the bot actually does with it:

- The Lua is a **constant in the source** — `DcsAirfieldService.RunwayQueryLua` for the runway in use, `TaxiData.QueryLua` for taxiing and the taxi check (runways and parking spots of all airfields). Nothing a pilot says, and nothing from any configuration field, is ever pasted into it — the snippet asks for *all* airfields at once precisely so that no airfield name has to be interpolated.
- It only **reads**. No unit is spawned, no flag is set, no message is sent.
- The runway query runs **once per mission**: runways don't move, so the result is cached until the DCS session changes. The airfield query of the taxi requests runs at most every 30 seconds, and only while pilots ask for taxi — stands fill and empty during a mission.

A test asserts these properties on every build.

#### How the runway is chosen

Each runway strip can be used from either end. For every end the bot works out the wind component along it and picks the most headwind — which is what "runway in use" means. Exact ties (dead calm, or a pure crosswind) are broken by the smaller crosswind first, then the longer runway, so the answer doesn't depend on the order DCS happened to list the strips in.

The designator is the magnetic heading rounded to the nearest ten, with 0 becoming 36. Where DCS supplies its own name for the strip and it agrees to within one, that name is used instead — it is what the terrain's charts and your kneeboard show, including a `L`/`R` suffix. DCS names only one end; the other is that number plus 18 with `L`/`R` swapped (Krymsk `4` → `04` and `22`), not the heading rounded again, which with the declination can land on a number no chart has. Always two digits.

Bearings follow `DcsIntelMagneticBearings` like everywhere else: the wind DCS reports is true, and is converted to magnetic for the report unless you turned that off.

#### Settings

| | |
|---|---|
| **Runway / ATIS triggers** | The phrases that ask for each. ATIS is checked first, so a call containing both gets the fuller answer. |
| **Altimeter setting** | `Both` reads QNH in hectopascals and then the inches setting — the practical choice for a mixed flight. Or pick one. |
| **Try it without flying** | Runs a real request and shows the sentence plus which airfield was used, the wind, and why that runway won. Nothing is transmitted. |

#### What is not possible

**Taxiway names.** DCS exposes no taxiways to a mission — not through gRPC, not through its own scripting API. The bot reads them from the terrain's own files instead ([Taxi networks](#taxi-networks-where-the-routes-come-from)), and those carry no names: taxi instructions say distances and turns, never *via Alpha*. Only the holding point can have its letter, from the [airfield charts](#airfield-charts-letters-and-frequencies).

### 8.5 The mission data explorer

Below the tactical settings, the explorer shows what a running mission exposes — as raw JSON, with 38 queries across mission, time, world, coalition, players, units, weather and live event streams. It is strictly read-only: only `Get`/`Stream` calls are made, nothing in the mission is changed, so it is safe to use on a live server with players on it.

- **Run snapshot** runs every query that needs no input in one go.
- Names found in results (units, groups, airbases) are offered as autocomplete in the name fields, so you can drill down from *Groups* → *Units of a group* → *Detected targets*.
- Results can be copied or saved to `grpc-dumps\` in the config folder.

This is the tool to use when you want to know what else could be built on top of the mission data.

### 8.6 The F10 menu, for when the radio route does not work

Speech recognition is the one part of this bot that fails for reasons a pilot cannot fix in the air: an accent the model was not trained on, a noisy cockpit, a wake word that simply did not register. Until now the answer to "it does not hear me" was to try again, louder. This is the way through.

Switch on **F10MenuEnabled** (CH8 → F10, chat & wheel, *The F10 menu*) and the bot's calls appear in the pilot's **communications menu**: open it with the comms key (`\` unless your pilots rebound it), then **F10 → Darkstar**. This is the radio menu, not the F10 map — a script can only add entries under the comms menu's F10 "Other" branch, never to F1–F9, which belong to the aircraft's own radios. Pick one, get the same answer. **Nothing is installed on any pilot's machine** — the menu is built over the DCS-gRPC connection the tactical replies already use, so if those work, this works.

| Setting | Default | What it decides |
|---|---|---|
| `F10MenuEnabled` | `false` | Whether the menu exists at all. |
| `F10MenuRootName` | `Darkstar` | What pilots look for under F10. |
| `F10ReplyMode` | `Both` | Radio, on-screen text, or both. |
| `F10TextSeconds` | `20` | How long the on-screen answer stays up. |
| `F10EchoEnabled` | `true` | Read the call back in a pilot voice before answering, so the frequency hears both halves. |
| `F10EchoVoice` | `""` | Which voice does that. Empty picks a different one from the radio's by itself. |
| `F10MenuMaxGroups` | `24` | How many flights may hold a menu. |
| `F10MenuRefreshSeconds` | `20` | How often the menus are brought up to date. |

**Leave the reply mode on `Both`.** "The radio does not work" covers two different faults, and only one of them leaves the radio able to carry the answer:

- **Speech recognition is the problem.** The request gets in by menu, the answer comes back over SRS as always.
- **SRS itself is silent.** The request gets in, and an answer sent only over SRS is an answer nobody hears — which is precisely the situation somebody reaches for the menu in.

**What is in the menu** follows the radio plan and the situation, so the entry you want is usually `F1`:

- An airfield radio offers *Runway in use*, *ATIS* and *Divert*, on the ground near a field also *Request taxi*, *Taxi to parking* and *Say again taxi*; a tactical one offers *Bogey dope*, *Threat check*, *Picture* and *Alpha check*, with ground targets on also *Target near me* and *Target on my route*. With all of them, DCS puts the last entries on a second page (*Next page*).
- On the ground near a field, the airfield calls come first — a BRAA call from the ramp is noise.
- Airborne, the tactical calls come first.
- *Radio check* is always there and always last. It is the call you make when you suspect nothing works, not one you want to scroll past.

**Some calls stay spoken-only**, for two reasons:

- **They carry something a menu entry cannot.** *Where is …* needs another pilot's name, a *declare* needs a point, a *spike* needs a bearing, a *target near waypoint* needs its number. A submenu of twelve bearings is twelve keypresses for a two-second sentence.
- **They are kept per pilot under their SRS name**, while a menu click identifies a DCS group: the *threat circle*, and *check in* / *check out* / *say again*. Keying that both ways is a change to the service pilots notice fastest when it misbehaves. For a repeat it hardly matters anyway — if you missed an answer you got from the menu, click the same entry again.

**The frequency hears both halves.** A click is silent, so without help the other pilots get an answer to a question nobody asked — which on a shared frequency reads as a call to somebody else. So the call goes out first, in a second voice:

> **Punch 1-1:** *"Overlord, Punch 1-1, bogey dope."*
> **Overlord:** *"Punch 1-1, this is Overlord. Bogey, bearing zero, niner, zero, thirty five miles…"*

The pilot voice is picked for you (`F10EchoVoice` empty): one of a different gender from the radio's where this machine has one, otherwise simply a different one. **With only one voice installed the read-back switches itself off** and says so in the log — both halves in the same voice sounds like the controller answering themselves, which is worse than no read-back at all. [Chapter 7 → voices](#different-voices-per-radio) covers where more voices come from. Switch the whole thing off with `F10EchoEnabled`.

> **The menu is not just the fallback.** An F10 request identifies the aircraft outright, because DCS reports which group clicked — no matching an SRS name against a DCS name, which is the step that silently turns a BRAA call into a bullseye call. These answers give BRAA from the pilot's own aircraft even where a spoken call would not.

Menus are rebuilt rather than added to: one root entry, removed and written again whenever its contents change, so a pilot who changes slot twice does not end up with three of them. Only the menus that actually changed are rewritten, so the refresh interval is the delay before a pilot who just took off sees the tactical calls move up — not work done every tick.

### 8.7 Requests typed into the chat

The F10 menu takes five keypresses. The chat takes one line: a pilot types **`@Overlord picture`** into the DCS chat and gets exactly the answer the F10 entry *Picture* gives — over the radio, read back in the pilot voice first, and on screen when the F10 menu is on as well. It is also the way in for the radio wheel, which sends the same line for you.

It needs one small file **on the server**, and nothing on any pilot's machine. **The editor installs it for you:** open it on the server, go to CH8 → F10, chat & wheel, *Requests typed into the chat*, and press **Search this PC for DCS folders**. It lists every DCS Saved Games folder it finds — in every Windows profile it may read, a dedicated server's first, marked when DCS-gRPC is installed there — with whether the hook is in it. **install here** on the server's folder copies the hook into its `Scripts\Hooks`, sets `ChatBridgeFolder` to match and switches the bridge on; then **Save changes** and restart the DCS server and the bot. A folder the search misses goes in with **Pick a folder by hand…**.

Doing the same by hand:

1. Copy `dcs\Scripts\Hooks\Darkstar-ChatBridge.lua` — it sits next to `Darkstar.exe`, and in the repository — into `Scripts\Hooks` of the **server's** Saved Games folder and restart the server. A dedicated server started without `-w` usually uses `Saved Games\DCS.dcs_serverrelease` — the name in the server window's title bar is the one that counts.
2. Point **`ChatBridgeFolder`** (CH8 → F10, chat & wheel, *Requests typed into the chat*) at the folder the hook writes to: `Darkstar\ChatBridge` next to that `Scripts` folder, for example `…\Saved Games\DCS.dcs_serverrelease\Darkstar\ChatBridge`. Picking the server's Saved Games folder, or the `Scripts\Hooks` folder you just copied the hook into, works too — the bot turns either into that folder and says so in the log.
3. Switch on **`ChatBridgeEnabled`** and restart the bot.

| Setting | Default | What it decides |
|---|---|---|
| `ChatBridgeEnabled` | `false` | Whether requests from the chat are answered at all. |
| `ChatBridgeFolder` | `""` | The folder the server hook and the bot share. Not guessed — see below. |
| `ChatBridgeMaxAgeSeconds` | `15` | A request older than this when the bot gets to it is dropped, not answered. |

**What a pilot types:** a marker — `@`, `>>` or `»` — then one of the bot's callsigns (the global one or any radio's own), then the name of an F10 entry: *picture*, *bogey dope*, *threat check*, *alpha check*, *runway in use*, *ATIS*, *divert*, *radio check*. Case and punctuation do not matter, so `@overlord bogey dope` and `>> Overlord: Bogey dope` are the same request. Anything else after the callsign gets the `FallbackResponse` over the radio, so the pilot at least knows it arrived.

**Threat circle by chat:** `@Overlord threat circle 40` asks for a threat circle of 40 NM, `@Overlord cancel threat circle` ends it. It works like the spoken request: the bot answers on the first radio that gives tactical calls, and the pilot voice reads the request back there first.

**Everybody else sees nothing; the pilot who typed it sees their own line.** The hook hides the message from all other players, but DCS shows a player's own chat on their screen before the server is asked, and no hook can take that back. That is why the request is meant to be readable — its author is going to read it. A line that does *not* start with a marker and a callsign is never touched.

**When the bot is not running, nothing is hidden.** The bot rewrites `callsigns.txt` in that folder every ten seconds; once it is more than a minute old, the hook lets every message through. A request nobody will answer is better shown than swallowed. The same file is how the hook knows which callsigns count, so renaming a radio needs no change to the hook. Beside it the bot keeps `wheel.txt` — whether any radio answers tactical and airfield calls, and who has a threat circle running — from which the hook tells radio wheels what to grey out ([8.8](#88-the-radio-wheel-for-the-pilots-pc)).

**The folder is not guessed**, because the bot cannot tell which of several Saved Games folders belongs to the server that is running, and a wrong guess fails silently: the hook writes into one folder, the bot reads another. The bot warns at startup when the hook is not two levels above `ChatBridgeFolder`, where it would have to be — the editor shows the same warning, but it may be running on a different PC from the server.

The same rules as on the radio apply: `RestrictToOwnCoalition`, the rate limit, and the radio roles — the request is answered on the radio whose callsign was typed when that radio serves the call, otherwise on the first one that does. Every call except the radio check needs DCS-gRPC, exactly as in the F10 menu. Each request is one `[Chat]` line in the log.

### 8.8 The radio wheel, for the pilot's PC

The radio wheel is a small program on the **pilot's** PC. It shows the bot's calls as a wheel over DCS; a pick goes out exactly like a request typed into the chat ([8.7](#87-requests-typed-into-the-chat)), so the chat bridge has to be running on the server first. The server only needs `Darkstar-ChatBridge.lua` from 8.7; it also tells each wheel what the bot answers right now, so the wheel can grey out what would go unanswered.

**Setting it up on a pilot's PC:**

1. Run **`DARKSTAR-Wheel-Setup-<version>.exe`** — the server operator builds it together with the server installer and hands it out (see below). No administrator rights needed. On the *DCS hook* page, tick every DCS the pilot flies with; the setup lists what it finds under `Saved Games` (`DCS`, `DCS.openbeta`, …) and puts `Darkstar-Wheel.lua` into its `Scripts\Hooks`. Restart DCS once.
2. Leave *Start the radio wheel with Windows* ticked, so the wheel is there whenever DCS is. Only a missing .NET 8 Desktop Runtime makes Windows ask for permission, to install it.
3. Start the wheel (it starts at the end of the setup). The first time, its **status window** opens by itself — see below. **Scroll Lock** opens the wheel unless you learn another key; a HOTAS button is optional. Later the window opens by double-clicking the icon in the notification area, by *Status and keys…* in its menu, or by starting the wheel again from the Start menu.
4. If the server's bot is not called *Overlord*, right-click → *Open the settings file* and change `Callsign`.

DCS has to run **windowed or borderless** (the default). An exclusive full-screen DCS covers every other window, the wheel included.

**The status window** says what opens the wheel and whether a pick can reach the server:

- **Opens the wheel:** the key and the joystick button, each with a lamp that lights while it is held — press it and watch. *Learn key* and *Learn button* wait 15 seconds for the press (`Esc` cancels); *No key* and *No button* clear one. The box below decides whether that joystick's hat picks slices.
- **Checks**, green, orange or red, each saying what to do: the keyboard hook, the joystick plugged in, the hook in every DCS under `Saved Games` (missing, or older than the one the wheel came with), whether DCS runs, what the server last said it answers, and picks that were never sent — *Discard unsent picks* deletes those, so an old pick does not go out at the next mission start.
- **Try the wheel** opens it over this screen without DCS, with every key, the hat and the button working — and sends nothing; the hub says what would have gone out. `Esc` closes it.
- **Reset…** offers *Keys, button and size* (Scroll Lock, no button, the hat on, the normal size, no last call; the callsign stays) or *Everything* (the callsign, marker and radii too). The file before is kept as `wheel.json.bak`. The Start menu has the first one as *Reset the Darkstar Radio Wheel's keys* — for a key learnt that cannot be pressed any more.

| Input | What it does |
|---|---|
| Wheel key or wheel button | Opens the wheel. Pressed again: sends the highlighted slice, or closes the wheel when none is highlighted. |
| `1`–`7` (top row or numpad) | Picks that slice at once: sends it, or opens its sub-wheel. |
| Hat, or ← / → | Highlights a slice — the hat by direction, slice 1 at the top. `Enter` or the wheel button picks it. In a sub-wheel the hat has to return to the centre first, so the push that opened it does not pick as well. |
| `Enter` with nothing highlighted, or `0` | Sends the last call again — the hub shows which one next to an *ENTER* key. Kept across restarts. |
| `+` / `-` (main keyboard or numpad) | Makes the open wheel a step bigger or smaller; the size is kept for next time. |
| `Backspace`, or the wheel button with nothing highlighted in a sub-wheel | Back to the top level. |
| `Esc` | Closes the wheel. |

Seven slices, always in the same place so a thumb finds them without looking, each with a hat direction of its own: *Bogey dope*, *Threat check*, *Picture*, *Position ▸*, *Threat circle ▸*, *Airfield ▸*, *Radio check*. The three with ▸ open a sub-wheel: *Position* offers *Alpha check*, *Target near me* and *Target on my route* (the [ground targets](#high-value-ground-targets)); *Threat circle* offers the radii from `ThreatCircleRadii` (20, 30, 40, 60, 80 NM) and *Off*; *Airfield* offers *Runway in use*, *ATIS*, *Divert*, *Request taxi*, *Taxi to parking* and *Say again taxi*.

Tactical slices are amber, airfield slices blue, the radio check grey; the hub shows the highlighted line as it will be typed and what the pilot voice will say. Long labels shrink to fit their slice; the font is Bahnschrift where Windows has it. Keys only reach the wheel while DCS is in front and the wheel is open — everywhere else they type normally.

**Greyed-out slices.** A slice the bot would not answer stays where it is — the hat still finds it blind — but is drawn dim, with the reason underneath: *not answered on this server* when no radio answers tactical or airfield calls, or for the two target slices when the server has ground targets off; *no threat circle running* for *Off*. Picking it only shows that reason; nothing is sent. *Radio check* is never greyed. When the bot is not running at all, the hub says *Darkstar is not running on this server* and nothing is greyed, so a pick still goes out as before.

Where that comes from: after a pilot's first pick from the wheel, the server hook sends that pilot — only them — a line such as `» Overlord wheel: tactical on, airfield off, threat circle off, ground targets off`, again whenever it changes. Their client hook hands it to the wheel. Before the first pick, or with an older server hook, the wheel greys nothing. A typed line of that form is hidden and ignored, so nobody can grey out another pilot's wheel.

**What the pilot sees:** the request in their own chat, as `» Overlord: Picture` — nobody else sees it, as in 8.7 — and the server's `» Overlord wheel: …` line when the state changes. When a pick was not sent, a notification from the tray icon says so within three seconds: DCS has to be in a multiplayer mission, **connected to a server as a client**, with the hook installed. A pilot hosting the mission is the server and cannot use the wheel that way.

| Setting in `wheel.json` | Default | What it decides |
|---|---|---|
| `Callsign` | `Overlord` | Which of the bot's callsigns the wheel addresses. One is enough: the bot answers on the radio that serves the call. |
| `Marker` | `»` | What the line starts with. `>>` and `@` work too. |
| `KeyCode`, `KeyName` | Scroll Lock | The wheel key. Set by *Learn key*; *No key* clears it (`0`). |
| `JoystickId`, `JoystickButton` | none | The wheel button. Set by *Learn button*; *No button* clears it. |
| `UseHat` | `true` | Whether that joystick's first hat picks a slice. A hat DCS also uses moves in DCS as well. |
| `Size` | `0.5` | The wheel's size as a share of the DCS window's height, 0.25–0.95. `+` and `-` change it in steps of 0.05. |
| `LastLabel`, `LastChatText`, `LastSpoken`, `LastGroup` | empty | The last call sent, for `Enter` and `0`. Written by the wheel; empty means there is nothing to repeat yet. |
| `ThreatCircleRadii` | `[20, 30, 40, 60, 80]` | The radii the threat circle's sub-wheel offers, in NM. At most six, each 1–150; anything else is dropped, an empty list gives the defaults. |

The file is `%LOCALAPPDATA%\Darkstar\wheel.json` on the pilot's PC. The joystick is read through Windows' own game controller interface, which sees the first 32 buttons and the first hat of a device. A button already held when the wheel starts (a switch left on) does not open it; only the next press does.

**A picture of the wheel**, without DCS: `Darkstar.Wheel.exe --wheel-png wheel.png` draws three views (top level, a greyed slice, the threat-circle sub-wheel) with the pilot's own `wheel.json` into one PNG and exits — handy for a squadron briefing or a bug report. A running wheel is not disturbed.

**Building it for a squadron:** `build-installer.ps1` builds `installer\output\DARKSTAR-Wheel-Setup-<version>.exe` next to the server installer — the one file to hand to the pilots. Updating is running the newer setup; it closes a running wheel first and keeps `wheel.json`. Uninstalling removes the hooks it wrote, but not `wheel.json`. Without the setup: copy the wheel's folder and `dcs\Scripts\Hooks\Darkstar-Wheel.lua` by hand. See [building the installer](building-the-installer.md#the-radio-wheels-setup).

---

## 9. Running as a Windows Service

As a service the bot runs in the background and after every reboot, with nobody logged in.

The comfortable way is GUI → **CH2 SERVICE**:

- The panel shows the live state, the start type and **which executable is actually registered** — with a warning when that differs from the configured path, which is how a stale installation gets spotted.
- **Install**: the executable path is pre-filled with `Darkstar.exe` next to the config folder. Optionally with delayed auto-start (so the network and the SRS server are up first) and optionally started right away.
- **Stop and remove**: asks for confirmation, stops the service, waits until it has really stopped, and only then deletes it. That order matters — deleting a running service only marks it for deletion and leaves a ghost entry behind until the next reboot.
- **Start / Stop** for the installed service.

Every operation that changes a service asks for administrator rights via UAC; the editor itself does not need to run elevated. Reading the status needs no rights at all.

Two things worth knowing:

- **The service runs the executable you registered**, and reads `config.json` from *that* folder. If you keep a second copy of the bot somewhere for testing, make sure you're editing the config the service actually uses — the panel shows the registered path for exactly this reason.
- **A service has no console window.** Use the log files under `logs\` to see what it's doing — or the live tail on CH10 Logging, which is the same data without leaving the editor.
- **The log is written as it happens**, forced to disk about once a second. If Explorer shows the current log as 0 bytes, that is Windows not updating the directory entry for an open file; the content is there. Read it with the CH10 tail, a tail tool (`Get-Content -Wait`), or any editor — not by trusting the size column.

Alternatively the installer can register the service during installation, or you can do it by hand with `sc.exe`.

---

## 10. Files, logs and backups

Everything lives next to the bot's executable:

| Path | Contents |
|---|---|
| `config.json` | All settings. |
| `phrases.json` | Fixed question/answer pairs. |
| `vocabulary.json` | Transcription hints. |
| `corrections.json` | Your own corrections: words the transcriber writes, and what was meant. See 5.4. |
| `airfield-charts.json` | Holding points and tower frequencies you read in or changed. See 5.5. |
| `speech-review.json` | What the bot heard and did not understand, commonest first — written by the bot while logging is on, read by the config editor (CH7). Safe to delete. |
| `logs\` | Timestamped log files, one per start, named `darkstar_<date>_<time>.log`. Verbose per-packet detail only with `DebugLogging`; an error always brings the last 200 verbose lines with it. |
| `recordings\` | Only with `SaveRecordings` on. One WAV per transmission, roughly 100 KB per second of speech. |
| `Backup\` | Automatic timestamped copies made before any automatic change, and the backups made on CH3 (`Darkstar-Backup-<date>_<time>.zip`). |
| `grpc-dumps\` | JSON results saved from the mission data explorer. |
| `Profiles\` | Saved `config.json` variants, one file per profile. Written and read by the config editor's CH3 only — the bot never looks in here. See [the editor's guide](gui.md#ch3--profiles--backup). |

**Neither folder grows forever.** At start and once an hour the bot deletes its own old files: recordings after `RecordingRetentionDays` (7) or once `recordings\` passes `RecordingRetentionMaxMb` (500), logs after `LogRetentionDays` (30) or `LogRetentionMaxMb` (200). Age first, then size: what survives the age limit is trimmed oldest-first until the folder fits. The three newest log files are never deleted whatever the limits say, so a 1 MB budget set by mistake cannot delete the log being written to. Set a limit to `0` to switch it off. Every deletion is logged with its reason:

```
[Retention] Removed 12 recording(s), freeing 340.5 MB (9 past the age limit, 3 over the size budget).
```

Nothing else is ever touched — only `*.wav` in `recordings\` and `*.log` in `logs\`. `Backup\` and `grpc-dumps\` are left alone on purpose: those exist precisely because you might need them later.

**A backup of the whole setup** is made in the config editor, on **CH3 Profiles & Backup**: one ZIP file with `config.json`, `phrases.json`, `vocabulary.json`, `corrections.json`, `airfield-charts.json` and, if switched on, the profiles — as they are on disk, so save first. It goes to `Backup\` or, with **Back up to a file…**, anywhere else, such as a USB stick. With **Leave out keys and passwords** the Gemini key, the DCS-gRPC key, the Discord webhook and the AWACS password are blanked in the copy; without it, keep the file like a password.

**Restoring** checks every file in the backup the way the bot reads it before anything is changed, and backs up the current state first as `…-before-restore.zip` — restoring that one undoes it. Profiles that are not in the backup stay. A backup made without keys keeps the keys configured on the PC it is restored on. Restart the bot afterwards.

The log is the first place to look when something is off. A healthy startup looks roughly like this:

```
Settings read from: K:\Darkstar\BOT_SRS
  config.json      7.8 kB, last changed 2026-10-17 11:04:02
  phrases.json     412 bytes, last changed 2026-09-02 19:33:10
  vocabulary.json  96 bytes, last changed 2026-09-02 19:33:10
N fixed reply phrase(s) loaded from phrases.json.
Wake word detection active (Vosk, offline), 2 radio(s):
  251.000 MHz (AM): wake word "Overlord", callsign "Overlord"
  127.500 MHz (AM): wake word "Texaco", callsign "Texaco"
Connecting to SRS server 127.0.0.1:5002, monitoring: ...
Connected. Waiting for hotword...
```

And during a request:

```
[Hotword Detected] 251.000 MHz: starting recording (sender: "Enfield 1-1 | maverick" -> callsign "Enfield 1-1", ...)
[Recording finished] 251.000 MHz: 96000 bytes of PCM, transcribing...
[STT] "overlord bogey dope"
[Intel] 251.000 MHz: BogeyDope request answered from mission data (source=..., contacts=3, reference=unit 'Enfield-1-1')
[Reply] 251.000 MHz: "Enfield 1-1, this is Overlord... Bogey, bearing ..."
```

The `[STT]` lines are the most useful of all: they show what the bot actually *understood*, which answers most "why did it do that?" questions immediately.

### Which build is running

The first line of every log says it, and so does the config editor's title bar:

```
D.A.R.K.S.T.A.R. 1.2 (built 2026-10-08 14:33 UTC) - Digital Assistant for Radio Keyword-...
```

`Darkstar.exe --version` prints the same line and exits without starting anything, which is the
quickest check on a server where the bot runs as a service.

The version and the build time are stamped in by `build-installer.ps1`, so they identify one
specific installer. A build made in the IDE or with plain `dotnet run` reports **`0.0.0-dev`** and
the log says so in a second line — normal when running from source, worth a second look on a
server that should be running a release.

This exists because of a failure that was invisible without it: a source file dated earlier than
the previous build's output is skipped by the compiler, so the installer could contain older code
than the tree it was built from, with nothing anywhere to show it. The build script now prevents
that and verifies it ([building-the-installer.md](building-the-installer.md)) — and these two
lines are how you check the result rather than trust it.

### Every tag the log uses

Each line is tagged with the part of the bot it came from. A startup line says what a feature is set to; the lines during a request say what it did.

| Tag | Written when | Worth knowing |
|---|---|---|
| `[SRS]` | Connecting, connected, connection attempt failed, retrying | The bot retries **every 5 seconds, forever**. A server that comes back is picked up without a restart. |
| `[SRS UDP]` | The voice connection dropped, or the receive loop hit an unexpected error | A dropped connection is not fatal either; it goes back through `[SRS]`. |
| `[Watchdog]` | A recording was ended because no further audio packets arrived | Normal when somebody stops transmitting abruptly instead of trailing off into silence. |
| `[Hotword]` | At startup, and when a pilot came close to the wake word | Whether the speech model knows the wake word, automatic gain, and near misses with the spelling to add — see [chapter 12](#12-wake-word-accuracy). |
| `[Hotword Detected]` | The wake word fired: frequency, SRS name, parsed callsign | The start of every request. |
| `[Recording finished]` | The transmission ended, with how much audio there was | |
| `[STT]` | What the transcription understood — or that nothing was intelligible | The single most useful line in the file. |
| `[Phrase Match]` | A known trigger decided the answer, or none did and the fallback was used | |
| `[Intel]` | Tactical replies: the startup state, and per request the kind, trigger and data source | Also says when `DcsIntelEnabled` is on while DCS-gRPC is off, which answers that question before it is asked. |
| `[Menu]` | The F10 menu: how many menus were written, removed or skipped at the cap, and every click with the call, the flight and the frequency it was answered on | Silent while nothing changes, so a line here means a menu was rebuilt or a pilot used one. |
| `[Chat]` | Requests typed into the chat: the folder and callsigns at startup, every request with the call and the frequency it was answered on, and requests dropped for being too old or not a request | A request that never shows up here never reached the bot — check that the hook is installed and that `ChatBridgeFolder` is the folder it writes to. |
| `[Correct]` | A transcript was corrected before use, with each change and its reason (spelling, `corrections.json`, callsign); at startup, every correction that turns words into a request | Next to `[STT]`, this is what was heard and what was used. |
| `[Confirm]` | The bot asked back about a request it was not sure of, and what the pilot answered: confirmed, disregarded, or a new request instead | A question nobody answered simply runs out after 30 seconds; nothing is carried out. |
| `[Piper]` | At startup, every Piper voice the configuration uses and whether it is ready; on a transmission, when Piper failed and the default voice was used instead | If a radio suddenly sounds like Windows again, the reason is here. |
| `[Speech]` | Which engine transcribes, and with Whisper selected the model check plus its hints | One line at startup. The place to look when the bot hears but answers nothing. |
| `[Privacy]` | One line at every start naming what reaches the internet with the current settings, and a line per item | Empty of items means nothing does. The place to look before telling your squadron the server is offline. |
| `[Airfield]` | Runway in use and ATIS: the startup state, each request, and gRPC errors underneath | |
| `[RadioCheck]` | A radio check was answered, with the trigger that matched | |
| `[Roster]` | A pilot checked in or out, or asked for a repeat — with the trigger that matched and how many pilots are on file | Says whether a "say again" had anything on file. A warning held back by `DcsIntelCheckInGatesCalls` is a `[ThreatCircle]` debug line, not a `[Roster]` one. |
| `[ThreatCircle]` | A circle armed, cancelled or expired, each sweep's warnings | |
| `[Radio]` | A request arrived on a frequency that does not serve it; or a transmission without the wake word on a radio where the transmit key is enough | Handed off to the right frequency or fell through to `phrases.json`; answered and why, or left alone. |
| `[Coalition Check]` | At startup, and whenever a transmission from the opposing coalition was ignored | |
| `[Rate limit]` | A pilot went over the limit, and when they transmitted again while still over it | The second case is logged but **not** answered — that is the "spoken once, then silent" rule. |
| `[Ack]` | The standby acknowledgement was armed, sent, or could not be sent | |
| `[Greeting]` | A pilot tuned in and was greeted, with the running count | |
| `[Taxi]` | Taxi requests: per map, how many airfields have a taxi network, and what is missing (no DCS installation, no `Eval`) — once, not per request | The request itself is logged under `[Airfield]`, with the route's length, its turns and runways, or why it has none. |
| `[Tower]` | A takeoff or landing call was sent; at startup, whether tower calls are active or why not | With debug logging also the events that stayed silent and why — pilot not on the tower frequency, no tower for that airbase. |
| `[Announce]` | How many F10 markers were placed, or why none were | |
| `[Reply]` | The exact sentence that went out | Together with `[STT]` this is the whole conversation. |
| `[ExternalAudio]` | `DCS-SR-ExternalAudio.exe` exited with an error code | The first place to look when the bot answers in the log but not on the radio. |
| `[Gemini]` | An API error with what happens next, a retry, or a response that could not be parsed | |
| `[Discord]` | Notifications on, or why they are off despite being enabled | |
| `[Retention]` | Old recordings or logs were deleted, with the reason for each | |
| `[Error]` | Processing a recording or handling audio failed | The stack trace comes with it. |

### When the SRS connection drops

The bot does not stop. `[SRS UDP]` records the loss, `[SRS]` retries every five seconds until the server is back, and the first successful attempt logs `Connected.` again — no restart, no intervention.

With Discord notifications on (`DiscordEnabled`), the outage is announced **once**, not once per retry, and the recovery gets its own message. The webhook also carries the start (with the frequencies being monitored), the shutdown, a failed start and an unexpected stop — which is what makes a bot running as a Windows Service visible at all.

A reconnect does **not** produce a burst of tune-in greetings: the bot still knows who it has already greeted, and the client list it receives back matches what it had, so nothing looks like an arrival. Pilots who left *during* the outage are forgotten only when SRS reports their disconnect — if that message was missed, their entry lingers until the next restart, which costs a few bytes and nothing else.

---

## 11. Troubleshooting

| Symptom | Likely cause and fix |
|---|---|
| **A setting is plainly filled in, but the log says it is empty** | The bot is reading a different `config.json`. It resolves the file against its own `.exe` folder — a Windows Service would otherwise look in `C:\Windows\System32` — and says so at startup: `Settings read from: …`, followed by each file's size and when it was last changed. If that is not the file you edited, edit the one named there. A second copy turns up easily: a `bin\Debug\net8.0` build beside the repository, an old installation beside a new one, or a config the editor found by searching upward (it shows its own folder as *Loaded from …*). A `last changed` date from weeks ago when you saved a minute ago means the same thing. Every validation warning carries the full path for this reason. |
| **Bot stops right after starting, log says "the wake word model could not be loaded"** | The folder in `VoskModelPath` is missing or doesn't hold a Vosk model. The log names the folder and what to do; a model folder contains `am\`, `conf\`, `graph\` and `ivector\`. After a `-slim` install the model has to be downloaded separately. |
| **Bot doesn't appear in the SRS client list** | Wrong `SrsHost`/`SrsPort`, server not running, or firewall. Check the log for the connection line. |
| **Bot keeps mishearing the same words** | Open CH7 in the config editor: the list of misses shows what it heard, commonest first. *Correct it* turns one into a correction in `corrections.json` (5.4). For callsigns, check that the pilot's SRS name is spelled the way it is said — near misses are corrected towards the SRS name. |
| **Bot answers the wrong request when it didn't understand you** | A trigger phrase is sitting in `vocabulary.json` — see [5.3](#53-vocabularyjson). The bot warns about this at startup and the config editor marks it in red. The `[STT]` line in the log shows what was actually transcribed, and the `[Intel]` line below it names the trigger that fired. |
| **Bot reacts to nothing** | `VoskModelPath` empty or wrong (the log says so at startup), wrong frequency/modulation, or a wake word the speech model does not know — look for a `[Hotword] WARNING` at startup and see [chapter 12](#12-wake-word-accuracy). |
| **Wake word is only recognized sometimes** | Look for `[Hotword]` lines first: they name what was heard instead, ready to be accepted. Then the model — switch to `Standard` (`-VoskModelSize Standard`) and delete the old model folder first; the small one is by far the most common cause. To measure it rather than guess: [chapter 12](#12-wake-word-accuracy). |
| **A radio reacts to the wrong wake word** | Almost always a mis-transcription by a weak model — check `[STT]`. Keywords are matched as whole words, so a longer word containing the keyword won't trigger it. |
| **No reply, log shows a Gemini error** | Key missing/invalid, or quota exhausted. Set `GeminiFallbackModel`, or wait for the quota to reset. |
| **Reply is generated but never heard** | `ExternalAudioExePath` wrong, or TTS voice not installed. Press **Detect SRS installation** on CH1, then test transmitting manually (see [chapter 4](#4-first-start)). The log names the detected path when the configured one doesn't exist. |
| **Bot answers its own replies** | The bot's own voice is ignored, so it comes back through a pilot transmitting next to a loudspeaker: `[Hotword Detected]` names that pilot. A headset cures it. If it names the bot, please report it with the log. |
| **Numbers are rattled off / hard to understand** | Switch `DcsIntelSlowSpeech` on (GUI: CH8 → **Tactical replies** → *Slow, clearly spoken numbers*). If the voice itself is too fast overall, try a different `VoiceName`, or a speaking-rate flag via `ExternalAudioExtraArgs` if your SRS version supports one. |
| **The tower says nothing after takeoff or landing** | Check the startup line `[Tower] Tower calls active` — otherwise DCS-gRPC or an airfield radio is missing. With debug logging, `[Tower]` says why each event stayed silent: usually the pilot was not on the tower's frequency in SRS, or the airbase has no tower named after it while several airfield radios exist. |
| **A Piper voice speaks in the Windows voice instead** | The `[Piper]` line says why: Piper or the voice not downloaded, or Piper failed. Download on CH5 → Piper voices, in the editor that works on the bot's own folder — Piper is looked for only in its `piper\` subfolder. |
| **A radio went silent after a voice was set** | The voice name isn't one this machine has. Press **List available voices** on CH4 and use a name from that list — Windows' "natural" voices are usually not among them. The startup log names each radio's voice, and `[ExternalAudio:ERR]` lines show the tool's own complaint. |
| **"Where is X" is answered with "say again, which aircraft?"** | The name has to follow the trigger phrase: *"where is Springfield 2-1"*, not *"Springfield 2-1, where is he"*. See [7 → Where is somebody](#where-is-somebody). |
| **"Where is X" gets "unable to identify your coalition"** | The caller isn't on Red or Blue in the SRS client list — a spectator slot, typically. This one request refuses rather than guessing a side. |
| **"Where is X" never finds an AI wingman** | By design: only human players are reported. |
| **The bot answers "standby, working other traffic" and then ignores me** | The per-pilot rate limit. The log says how long the wait is (`[Rate limit]`). Raise `RateLimitMaxRequests` or lower `RateLimitWindowSeconds` on CH5 if it is too tight for your server. |
| **All radios speak with the same voice** | `Radios[].Voice` is empty on each of them, so they all fall back to the global `VoiceName`. Set it per radio on CH4. |
| **Reply arrives very late** | Normal for 2–5 s. Turn on the standby acknowledgement so pilots know they were heard. |
| **Threat circle warnings never arrive** | Check the log for `[ThreatCircle]` lines: they show every sweep result. Most often the pilot's aircraft can't be matched to their SRS name (the circle needs it as its centre), or the circle already expired. |
| **Tactical requests say "no tactical data"** | DCS-gRPC not running, no mission loaded, wrong address, or `DcsGrpcEnabled` off. Test it on CH8 → **Server & test**. |
| **Tactical replies always use bullseye instead of BRAA** | Your SRS name couldn't be matched to a DCS player name. Make the two similar, or use the separator convention (`CALLSIGN 1-1 \| handle`). Quickest way to confirm it: call *"radio check"* — *"no radar contact on you"* means exactly this. |
| **`recordings\` or `logs\` filled the disk** | Should no longer happen: both are pruned at start and hourly. Check the `[Retention]` lines in the log, and that `RecordingRetentionDays`/`RecordingRetentionMaxMb` aren't both `0`. |
| **A `radio check` reply is not the one configured on CH6** | A `radio check` row in `phrases.json` takes priority over the built-in reply, by design. Delete the row to get the built-in behaviour. |
| **"Picture clean" although enemies are up** | The configured AWACS unit is player-flown or doesn't exist, plus a range limit that's too tight. Clear `DcsIntelAwacsUnitName` for a test, or raise `DcsIntelMaxRangeNm`. |
| **Service won't start** | Usually a path problem: check the registered executable on CH2, and that `config.json` sits in *that* folder. |
| **Service can't be removed** | Something still holds a handle on it (services.msc, Task Manager). Close both and retry; a reboot always clears it. |
| **GUI shows "config.json exists but has invalid JSON"** | Deliberate: the editor refuses to overwrite a broken file with defaults. Fix the syntax (the log names the position) and reload. |
| **Transmission to a remote SRS server doesn't arrive** | `DCS-SR-ExternalAudio.exe` is currently called without a server parameter, so it transmits to `127.0.0.1`. With a remote SRS server the replies stay local. Check `--help` for the right parameter name and ask for it to be wired in. |
| **Radio wheel: a notification says *"Picture" was not sent*** | DCS is not connected to a server as a client (single player, or hosting the mission yourself), or the hook is missing from the DCS being flown. Run the wheel setup again and tick that DCS, then restart DCS. |
| **Radio wheel: the request shows in my chat, but no answer comes** | The server side: `ChatBridgeEnabled` off, `ChatBridgeFolder` wrong, or the server hook not in place — the server log shows a `[Chat]` line for every request it got. Also check that `Callsign` in `wheel.json` is one of the bot's callsigns. |
| **Radio wheel: a slice is greyed out** | The bot has no radio that answers that kind of call (CH4: *Tactical*, *Airfield*), or for *Off*, no threat circle of yours is running. The reason is under the slice. If the server's state looks wrong, a pick from another slice makes the server send it again. |
| **Radio wheel does not open** | It only reacts while DCS is in front, and DCS has to run windowed or borderless. Check that the tray icon is there (autostart is a choice in the setup), then open its status window: the lamp shows whether the key or button is noticed at all, the checks what else is missing. A key learnt by mistake: *Reset…* there, or *Reset the Darkstar Radio Wheel's keys* in the Start menu. |

Still stuck? The log file plus the `[STT]` lines around the failure usually explain it, and are what to include in a bug report (with `GeminiApiKey`, `DiscordWebhookUrl` and `DcsGrpcApiKey` redacted).

---

## 12. Wake word accuracy

A wake word that is missed, or that fires when nobody said it, is the most common complaint about a setup like this. Four things decide it, in this order — or it need not matter at all:

### 12.0 The transmit key is enough

The surest cure for a missed wake word is not needing one. **CH4 Radios → "The transmit key is enough — answer without the wake word"** (`Radios[].AnswerWithoutWakeWord`) lets the transcription engine decide instead of the small offline model. Press the key, ask, release: *"Request bogey dope."*

- **Answered:** every request this radio serves, fixed phrases, radio check, *say again*, check-in — and anything with the wake word or the callsign in the transcript, in any spelling the radio accepts.
- **Left alone:** everything else. Pilots talking to each other get no "say again" and no fallback reply; the log has a `[Radio] … not answered` line.
- **A free question** ("how is the weather over the target") needs the callsign: *"Overlord, how is …"*.

It is meant for a frequency of the bot's own. On a squadron frequency, a pilot telling his wingman about a *picture* asks for one as far as the bot can tell.

> **With Gemini, every transmission on that frequency goes to Google** and counts against the quota, conversations between pilots included. The `[Privacy]` lines at startup name the frequency. With Whisper it all stays on your machine.

There is no "standby" while such a request is worked out, and the pilot's request limit counts it only once it is known to be one.

### 12.1 The model size (biggest effect by far)

The small model (~40 MB) is a compromise for machines that have nothing to spare. It mis-transcribes readily, and every mis-transcription is a chance to either miss your keyword or invent it. Switching to `Standard` (~1.8 GB) usually settles the matter:

```powershell
.\setup-dev-environment.ps1 -VoskModelSize Standard    # from source
.\build-installer.ps1 -VoskModelSize Standard          # into a new installer
```

Delete the old model folder first, then point `VoskModelPath` at the new one.

### 12.2 Audio preparation (CH5 Speech → "Audio preparation")

SRS delivers 48 kHz audio; Vosk wants 16 kHz. Getting from one to the other means discarding two of every three samples — and anything above 8 kHz in the original doesn't simply disappear when you do that. It folds back down into the audible range as a mirror image: 10 kHz reappears at 6 kHz, 11 kHz at 5 kHz, 12 kHz at 4 kHz. That is precisely the band where consonants are told apart, which is why the effect shows up as words being misheard rather than as audible noise.

| Setting | What it does |
|---|---|
| **Low-pass** (default) | Filters the audio first, so there is nothing above 8 kHz left to fold down. Measured against test tones, fold-over products land 60–79 dB down. |
| **Average** (old) | The previous behaviour: average three samples, drop two. Measured the same way, fold-over products land only 5–22 dB down, i.e. most of it still gets through. |

`Average` is kept for one purpose: comparing the two on your own recordings (see 12.4). There is no reason to run it otherwise.

### 12.3 Quiet pilots (optional)

**"Even out quiet pilots"** amplifies transmissions that arrive too quiet for the recogniser. It is off by default on purpose: any automatic gain also lifts background noise, and noise lifted into speech range is exactly what produces wake words nobody said. If you turn it on, watch the false-trigger rate afterwards. It never touches the audio that gets transcribed or saved — only what the detector hears.

### 12.3b A second look at missed calls

You hear the wake word clearly in a `_missed_` recording and the bot did not? That is how the detector works: it transcribes, every English word competes, and a wake word in an accent loses against the ordinary words that come closest. So a missed transmission is gone over once more (**CH5 → "Second look at missed calls"**, `HotwordSecondLook`, on by default), where only the wake word and "something else" are allowed.

This finds more and is wrong more often, so it never answers by itself. The transmission is transcribed, and answered only if the text holds the wake word, the callsign or a request this radio serves. The log shows `[Hotword] … second look at "Enfield 1-1"`, then `[Radio] … answering` or `not answered`. With Gemini, that is one more transmission sent to Google each time.

Listening for the wake word alone needs a **small** model; a large one follows up near misses only.

### 12.4 What the log already tells you

Before setting anything up: the bot keeps score of its own listening while it runs, and says so in the log. A line every twenty-five transmissions, and the full picture when it shuts down:

```
[Speech] 143 transmission(s): 118 answered as a call, 9 as a fixed phrase, 14 matched nothing, 2 unintelligible.
[Speech] 83% were understood as a call.
[Speech] 11 transmission(s) were a pilot trying again within 20 seconds of something that was not
         answered as a call - the clearest sign of a miss, because the pilot is the one saying so.
[Speech] Heard but matched nothing, commonest first - a spelling here is a candidate for the
         trigger list or for KeywordVariants:
[Speech]   6x  "Overlord, boogie dope"
[Speech]   3x  "Overlord, bogey dobe"
```

**The repeat count is the honest one.** Everything else is the bot's own opinion of how it did; a pilot keying up four seconds later is the pilot saying the answer was no good. If that number is high while the percentage looks fine, the bot is confidently answering the wrong thing — which is a different fault from not hearing at all.

**The list at the bottom is the actionable part.** Those are the words the transcriber really produced, so a spelling there can be pasted straight into a trigger list or into `KeywordVariants` ([12.5](#125-accents-accepting-how-the-word-is-really-heard)). The six mishearings above are six calls that silently fell through to Gemini.

Percentages start at ten transmissions, because one understood call out of one is not a hundred percent of anything. Nothing needs switching on, and the last 2,000 transmissions are kept.

This covers stages 2 and 3 — transcription and matching. A wake word that never fires leaves nothing to count, and that is what the rest of this chapter is for.

### 12.4b Measuring the wake word

**The log says when somebody came close.** A transmission without the wake word but with something like it gets one line per radio and spelling:

```
[Hotword] 251.000 MHz: "Enfield 1-1" was heard saying "overload", which is close to "overlord" but not accepted. If that was a call, add it under "Also accept as the wake word" (CH4/CH5).
```

With debug logging on, every transmission without the wake word is listed with what was heard. To measure properly, use recordings:

Turn on **"Save every transmission to `recordings\`"** (CH5 Speech) and fly normally for a while. The bot writes one WAV per transmission, tagged with what happened:

- `..._hit_...` — the wake word fired.
- `..._missed_...` — someone transmitted and it did not fire. These are the interesting ones, and they are the reason this exists. They hold the whole transmission, up to 20 seconds. Older versions kept only its last two seconds, usually without the wake word: delete those files before measuring.

Then let the bot grade itself:

```powershell
Darkstar.exe --test-hotword recordings --compare
```

This runs every recording through the real detector, in the same 20 ms frames the live path uses, with both audio preparations side by side — and prints how many came out as expected. It connects to nothing, so it is safe to run while the service is live.

```
file                                   expected  Average   LowPass
------------------------------------------------------------------
..._0.000MHz_missed_Enfield 1-1.wav    trigger   MISSED    ok
..._0.000MHz_hit_Springfield 2-1.wav   trigger   ok        ok

Average: 4 of 6 as expected (67%), 2 missed, 0 fired when they shouldn't.
LowPass: 6 of 6 as expected (100%), 0 missed, 0 fired when they shouldn't.
```

`2nd look` in a column means: missed at first, found by the [second look](#123b-a-second-look-at-missed-calls).

All the options, none of which touches `config.json`:

| Option | Effect |
|---|---|
| `--verbose` | Prints what Vosk actually transcribed. Usually the moment it becomes obvious what went wrong. |
| `--compare` | Runs both audio paths and prints them side by side. |
| `--filter LowPass\|Average` | Runs just one of the two paths. |
| `--keyword <word>` | A different wake word. Without it, each recording is tested against the wake word of the radio whose frequency is in its name. |
| `--variants <a,b,c>` | Different accepted spellings — try a variant list before committing to it (see [12.5](#125-accents-accepting-how-the-word-is-really-heard)). |
| `--suggest-variants` | Proposes spellings from the recordings that were missed. Implies `--verbose` and always exits 0. |
| `--model <folder>` | A different Vosk model, which is how you compare model sizes on your own recordings. |
| `--autogain` | Also applies the optional gain for quiet pilots, to see whether it helps here. |

`Darkstar.exe --test-hotword` with no path uses the `recordings` folder. Exit code 0 means every expectation in the file names was met, 2 means at least one wasn't — so it can be used as a check in a script.

A rename is all it takes to add your own cases: a file with `_silence_` in its name is expected *not* to trigger, so you can keep a set of recordings that must never wake the bot — engine noise, other pilots' chatter, the bot's own voice.

> Recordings cost roughly 100 KB per second of speech. They are pruned automatically (see [chapter 10](#10-files-logs-and-backups)), but turn the setting back off once you have measured what you needed.

### 12.5 Accents: accepting how the word is really heard

This is the section for a server whose pilots are mostly not native English speakers — most German-speaking servers, for instance.

The wake word goes through a small **English** model. "Overlord" from a German mouth typically comes back as one of:

```
over lord      ← only the space differs: always accepted
oberlord
of a lord
```

The first one needs nothing from you: where the recognizer puts a space does not matter, `over lord` is *Overlord* and `dark star` is *Darkstar*. The others are different words to it, and no amount of speaking more clearly fixes that.

So a radio can accept **several spellings** of its wake word — `VoskKeywordVariants` globally, `Radios[].KeywordVariants` per radio, or the *"Also accept as the wake word"* field on CH4/CH5:

```json
"VoskKeyword": "Overlord",
"VoskKeywordVariants": ["oberlord", "overload"]
```

This is not training the model. The model still hears what it hears; the bot simply stops insisting on one spelling of it. (The request phrases have worked this way for a while — `DcsIntelBogeyDopeTriggers` ships `"bogie dope"` and `"bogey dobe"` on purpose.)

The towers have a list of their own, `TowerKeywordVariants`. An abbreviation written in capitals, up to four letters, needs no entry for being spelled out: `ATC` also accepts `a t c`, and `eighty see`, which are the same sounds.

**Variants follow the word, not the radio.** A radio using the global wake word also uses the global variants. A radio with its own `Keyword` starts from an empty list, because inheriting would mean a tanker on "Texaco" quietly answering to "oberlord".

#### Don't guess the list — read it off the recordings

Every variant you accept also raises the false-trigger rate. So the list is meant to come from measurement, and the bot will work it out for you:

```powershell
Darkstar.exe --test-hotword recordings --suggest-variants
```

It takes the recordings that were supposed to trigger and didn't, collects what the model actually heard on them, and proposes the spellings that resemble your wake word — ranked by how often they occurred:

```
Variant suggestions from 7 missed recording(s), checked against 12 recording(s) where nobody called:

  phrase                       missed files  edits  note
  --------------------------------------------------------------------------
  oberlord                     5             1
  overload                     2             1
  of a lord                    3             3      ALSO heard when nobody called - would cause false triggers

  For config.json (add to the radio's KeywordVariants, or VoskKeywordVariants globally):

    "VoskKeywordVariants": ["oberlord", "overload"]
```

Two things about that output are worth understanding:

- **`edits` is the distance to your wake word with the spaces removed.** The lower, the more it really is your word misheard, and the safer it is to accept.
- **The `note` column is the whole point.** A candidate that also appears on recordings where nobody called the bot is listed but *not* recommended, and kept out of the paste-ready line. Accepting it would buy hits at the price of the bot talking over people.

Then run it again with the new list. The missed recordings should now be hits — and your `_silence_` recordings should still be quiet. **That second number is the one that decides whether a variant was worth it**, so keep a set of files named `_silence_`: engine noise, other pilots' chatter, ordinary crosstalk.

> **Never put wake words or trigger phrases in `vocabulary.json`.** That list tells the transcriber to snap anything that merely *sounds like* an entry onto its exact spelling, which turns unintelligible audio into a command nobody gave — see [5.3](#53-vocabularyjson). Pronunciation variants belong in the variant and trigger lists, never in the vocabulary.

The startup log names every accepted spelling, so a radio reacting to something surprising can be traced to what it was allowed to react to:

```
251.000 MHz (AM): wake word "Overlord" (also: "oberlord", "overload"), callsign "Overlord", answers: tactical
```

#### Words the model does not know

Vosk only ever produces words from its model's vocabulary. An invented or German wake word may not be in it and can then never be recognised, however clearly it is spoken. The bot asks the model once at startup:

```
[Hotword] The speech model has no word "darkstar"; "Darkstar" will be recognized as "dark star".
[Hotword] WARNING: the speech model has no word "adlerhorst", so "Adlerhorst" can never be recognized as written. ...
```

The first is fine. On the second, choose a wake word made of ordinary English words, or add the spelling the model produces instead.

#### What this does not fix

If the transcripts in `--verbose` don't contain anything resembling the wake word at all, variants won't help — the model isn't getting there. That is a model-size problem (12.1) or an audio problem (12.2). A wake word that is a common English word also tends to arrive intact more often than an invented one, which is worth considering when picking one for a non-English-speaking crew.

### 12.6 If it is still wrong

| Symptom | Where to look |
|---|---|
| Fires on other words | A larger model. Keywords are matched as whole words already, so a longer word containing yours cannot trigger it — `--verbose` will show what was really heard. |
| Never fires for one particular pilot | First the `[Hotword]` lines with their name. Without any: their level, not your settings — check with a recording, then consider 12.3. |
| Fires on the bot's own replies | Its own voice is ignored, so a pilot transmitting next to a loudspeaker sent it; `[Hotword Detected]` names the pilot. A headset cures it. |
| Two radios react to each other's keyword | Almost always a mis-transcription by a weak model; `--verbose` confirms it. Also check the accepted variants in the startup log — a variant of one wake word can overlap another. |
| Misses only for non-native speakers | [12.5](#125-accents-accepting-how-the-word-is-really-heard) — accept the spellings the model really produces, worked out from the recordings. |

---

## 13. Costs, limits and privacy

- **What costs money:** nothing, in normal use. Vosk, SRS and DCS-gRPC are free and local; the Gemini free tier is enough for testing and small groups. Heavy use can exceed the free daily quota — that's what `GeminiFallbackModel` is for.
- **What leaves your machine:** with Gemini, the recorded transmission after the wake word triggered — every one, because it has to be transcribed before the bot knows what was asked, and those without it on a radio with `AnswerWithoutWakeWord` or when a second look (`HotwordSecondLook`) suspects it was there — and, with `SpeechMissionHints` on, the callsigns of the pilots on SRS and the mission's airfield names as spelling hints. The search for the wake word happens entirely locally. With `SpeechEngine` set to Whisper, nothing of this leaves the machine. The `[Privacy]` line at every start says what does with your settings.
- **What is logged:** the recognized text of every processed request lands in the log file. If that matters in your group, say so — or turn logging off with `LoggingEnabled`.
- **Limits worth knowing:** replies use Windows TTS, so quality depends on the installed voices. Vosk works best on English speech. The tactical replies are only as good as the mission data DCS exposes.

---

## Further reading

- [README.md](../README.md) — project overview
- [configuration.md](configuration.md) — configuration reference
- [gui.md](gui.md) — the configuration editor in detail
- [contributing.md](contributing.md) — development notes
- [building-the-installer.md](building-the-installer.md) — building the installer
- [changelog.md](changelog.md) — what changed

License: GPL-3.0 — see [LICENSE](../LICENSE).
