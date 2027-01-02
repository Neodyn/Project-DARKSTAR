# Contributing to D.A.R.K.S.T.A.R.

Thanks for your interest in contributing! This is a small hobby project, so the bar for contributing is low, but a few conventions keep the codebase consistent.

## Ground rules

- **All source code, comments, and log/console strings must be in English.** No exceptions — this keeps the project approachable for contributors and users who don't speak German (or whichever language a given contributor is most comfortable in). Discuss issues/PRs in whatever language you like; the code itself stays English-only.
- **Keep `Darkstar.Core` UI-agnostic.** Anything used by both the bot service and the GUI (config, phrases, vocabulary, logging, backups, the DCS-gRPC tester) belongs in `Darkstar.Core` and must not depend on WPF, Blazor, or console-specific APIs.
- **Never break `config.json`/`phrases.json`/`vocabulary.json` backward compatibility silently.** Adding a new field to `AppConfig` is fine and self-heals existing installs (see `MergeMissingFields` in `AppConfig.cs`); renaming or repurposing an existing field without a migration path is not.
- **Validate, don't crash.** Bad or out-of-range config values should produce a `WARNING` in the log (see `ValidateValues` in `AppConfig.cs`) rather than throwing. The bot should degrade gracefully wherever practical (e.g. missing Vosk model → falls back to an energy-threshold placeholder detector with a clear warning).
- **Never commit anything the bot wrote while running.** `recordings\` holds the recorded voices of other players with their names in the file names, `logs\` holds transcripts and positions, and `config.json` holds the API keys in plain text. All of it is in `.gitignore`, and the test suite checks that it stays there — add a new output folder to both in the same change. Note that a `.gitignore` cannot help with the author name and e-mail in your commits: set a noreply address and turn on *Keep my email addresses private* on GitHub if you would rather not publish them.
- **Back up before overwriting.** Any code path that writes `config.json`, `phrases.json`, or `vocabulary.json` must call `BackupUtils.BackupBeforeWrite` first.

## Project layout

See the [README](../README.md#project-structure) for the folder layout. The projects:

- **`Darkstar.Bot`** (`src/Darkstar.Bot/`, builds `Darkstar.exe`) — the bot itself: SRS connection, audio pipeline, hotword detection, Gemini calls, reply construction. Runs as a console app or Windows Service.
- **`Darkstar.Core`** (`src/Darkstar.Core/`) — shared library, referenced by both the bot and the GUI. UI-agnostic by rule (see above).
- **`Darkstar.Gui`** (`src/Darkstar.Gui/`) — Blazor Hybrid (WPF host + WebView2) configuration editor. One panel per channel under `Pages/`; `Pages/Main.razor` holds the sidebar as data (`NavGroup`/`NavEntry`) rather than as markup, so adding a panel means adding one entry. Buttons use the classes `btn` (framed), `btn primary` (filled, the card's main action), `btn text` (underlined) and `danger`, with an icon from `Pages/BtnIcon.razor`; a new icon is one more path in its table.

  Four rules the test suite enforces here:

  - A panel's **channel number never changes** — the documentation is full of "on CH4 Radios".
  - CH8's five sidebar entries must match the five `Section*` constants in `DcsGrpcPanel` (server, tactical, airfield, menus, explorer), and the editor search and the setup checklist name the same keys. A mismatch shows a blank page and fails nowhere.
  - The **whole sidebar order** is asserted verbatim, so a panel cannot change place by accident.
  - Every path setting sits in a `path-row` with a Browse button wired to the right picker, folder or file.
  - Nothing bound in a panel may be a local field holding a setting: Save would never see it.

  The Listen buttons go through `IVoicePlayer` the same way: `WindowsVoicePlayer` holds the System.Speech code (and plays `piper:` voices through `PiperRunner`), one instance for the whole editor, and `Pages/VoiceListen.razor` is the button every panel uses. What it says and what a failure means is `VoicePreview` in Core.

  The pickers go through `IPathPicker`, implemented by `WindowsPathPicker` over WPF's `OpenFolderDialog`/`OpenFileDialog`/`SaveFileDialog`. An interface rather than a direct call, because the offline harness compiles the panels against plain `net8.0` with no WPF — a panel that opened a dialog itself could not be checked there at all. The methods are **asynchronous and awaited**: a click reaches a panel inside WebView2's message callback, and a modal dialog opened right there runs a nested message loop WebView2 does not support, so the dialog is queued on the dispatcher and opens once the click has been handed back.

  `EditorCrashLog` (installed first thing in `App`) catches what nothing else did: it writes the whole exception to `%LOCALAPPDATA%\Darkstar\editor-errors.log` and the editor's log, and on the UI thread keeps the editor open with one message box instead of letting it vanish.
- **`Darkstar.Wheel`** (`src/Darkstar.Wheel/`, builds `Darkstar.Wheel.exe`) — the radio wheel for the **player's** PC: a tray program that draws the bot's calls as a wheel over DCS and turns a pick into a chat line for the client hook `dcs/Scripts/Hooks/Darkstar-Wheel.lua`. Windows Forms, because a click-through layered window is what it is. Its logic lives in `RadioWheel` in `Darkstar.Core`; the window, the keyboard hook and the joystick poll here cannot be tested without a desktop and are kept thin for that reason.
  - `WheelPainter.cs` draws the wheel — the window and `WheelPreview.cs` (`Darkstar.Wheel.exe --wheel-png <file>`) share it, so the PNG shows exactly what DCS would.
  - `WheelStatusWindow.cs` is the status window (keys with live lamps, learning, checks, *Try the wheel*, *Reset…*); what it lists comes from `WheelChecks` in Core. `Program.cs` handles `--reset` and hands a second start to the running wheel, which opens the window.
  - Fonts are made once per wheel size and the bitmap is kept between frames; the hat reports 30 times a second, and an unchanged highlight is not redrawn.
- **`Darkstar.Tests`** (`src/Darkstar.Tests/`) — the test suite. References `Darkstar.Core` only; see below.
- **`dcs/Missions/TaxiCheck/`** — the empty missions for `--taxi-check`, one per map, linked into the bot's output like the chat bridge hook. They are generated: change `tools/taxi-check-missions/make_missions.py` (standard library only, byte-identical output on every run) and run it, never edit a `.miz` by hand. A new map is one line in its `MAPS` list, with the theatre name from that terrain's `entry.lua` (`self_ID`). What a dedicated server needs to start one was learnt from a mission that does start there: a slot (observer slots need no aircraft, so they work on every map) and the editor's format; keep both when changing the script.

### Where things live

Every project sits in its own folder under `src/`. The repository root holds the solution, the
licence, the two front pages and the folders, and no code at all — a test asserts that, because a
stray `.cs` in the root is how the old arrangement crept back once before.

```
Darkstar.sln   README.md   README.de.md   LICENSE
src/     Darkstar.Bot/  Darkstar.Core/  Darkstar.Gui/  Darkstar.Tests/  Darkstar.Wheel/  Darkstar.ico
docs/    the manuals, the configuration reference, images/, kneeboard/
installer/   Setup.iss (server) and Wheel.iss (pilots) and what they need
dcs/     files that go into a DCS Saved Games folder - Scripts/Hooks/Darkstar-ChatBridge.lua (server),
         Scripts/Hooks/Darkstar-Wheel.lua (player)
```

`src/Darkstar.ico` sits beside the projects rather than inside one because both embed it through
`<ApplicationIcon>`, and two copies would drift. It holds seven sizes and two crops — tighter for
16–48 px so the rotodome reads at taskbar size, wider above that for the wings and engines. See
[docs/images/README.md](images/README.md) for where it came from.

The bot (`src/Darkstar.Bot/`):

| File | What it does |
|---|---|
| `Program.cs` | Generic Host setup, console-vs-service hosting, unhandled-exception logging, CLI entry points. |
| `BotService.cs` | The `BackgroundService`: per-radio sessions, recording state machine, the order requests are classified in, transmitting. The biggest file, and the one to read first. |
| `SrsConnection.cs`, `SrsModels.cs`, `SrsAudioPacket.cs` | SRS external-AWACS protocol: TCP JSON sync, UDP voice packets. |
| `OpusCodec.cs` | Opus decode, one decoder per sender GUID (decoder state is per stream and not thread-safe). Decode only: replies go out through ExternalAudio, which encodes them itself. |
| `HotwordDetector.cs`, `VoskHotwordDetector.cs` | The Vosk implementation of `IHotwordDetector`, including getting the last words out of it when a transmission ends, and the energy-threshold fallback. |
| `HotwordSecondLook.cs` | A missed transmission heard again with a recogniser restricted to the wake word. Never answers by itself; the transcript decides. |
| `TaxiCheckRunner.cs` | `--taxi-check [airfield]`: loads the running mission's airfields and the map's taxi networks and writes the HTML report (`TaxiCheck`). Reads only. |
| `HotwordTestRunner.cs` | `--test-hotword`: replays recordings through the real detector, compares audio paths, proposes wake-word variants. |
| `GeminiClient.cs` | Transcription + reply in one call, retries, fallback model, the prompt itself. |
| `ExternalAudioSender.cs` | Runs `DCS-SR-ExternalAudio.exe` to transmit, with the per-radio voice. |
| `SpeechServices.cs`, `WavUtils.cs` | Speech-service glue and PCM/WAV handling. |
| `DiscordNotifier.cs` | Optional webhook notifications. |

`Darkstar.Core` — configuration and infrastructure:

| File | What it does |
|---|---|
| `AppConfig.cs` | Every setting, plus `RadioConfig`, schema-merge, validation, and the vocabulary/trigger conflict check. |
| `PhraseBook.cs`, `VocabularyBook.cs` | `phrases.json` and `vocabulary.json`. |
| `Logger.cs` | Console + file logging, the debug ring buffer, throttled flush-to-disk. |
| `LogFiles.cs` | Picking the newest log by the timestamp in its **name** — see the comment in there about why not by modification time — and reading its last lines from the end of the file, for the log panel. |
| `FileRetention.cs` | Pruning `recordings\` and `logs\`. Pure decision function plus a best-effort driver. |
| `BackupUtils.cs` | The pre-write backup every config writer must call. |
| `SrsPaths.cs` | Finding `DCS-SR-ExternalAudio.exe`. Mirrored in Pascal by the installer; `srstest` asserts the two stay in sync. |
| `TtsVoices.cs` | Reading the available TTS voices out of ExternalAudio's `--help`. |
| `PiperVoices.cs` | Piper voices: what a `piper:` name means, the download catalogue with licences and its pinned Hugging Face revision (`v1.0.0`, the set the last Windows Piper understands — see the class comment), where the files live — always `piper\` in the bot's folder, with `voices\` and `temp\` inside, never a setting — and the startup check (`UsedBy`, `Problem`). `PiperSetup` carries folder and pace. |
| `PiperAudio.cs` | Piper's WAV read chunk by chunk, and encoded as Ogg Vorbis (OggVorbisEncoder, pure .NET) with a short silent tail, because ExternalAudio's `--file` takes only MP3 or Ogg. |
| `PiperRunner.cs` | One `piper.exe` run: text on stdin, WAV out, then the Ogg file, both in Piper's `temp\` (`CleanTemp` removes leftovers at startup). Shared by the bot's sender and the editor's Listen buttons, so both make the voice the same way. |
| `PiperInstaller.cs` | The editor's download buttons: Piper's release zip and the catalogue voices, via `.part` files; unpacking refuses entries that would land outside the Piper folder. The bot never calls it. |
| `VoicePreview.cs` | The editor's Listen buttons, the testable half: the sample sentence and the operator's own (`{callsign}`), what an empty voice stands for (ExternalAudio's `--gender`/`--culture` fallback), and the line shown when a voice is missing or a cloud voice. The player is `WindowsVoicePlayer` in the editor. |
| `VoskModelCheck.cs` | Validating a Vosk model folder *before* the native call, which is uncatchable if it fails. |
| `RadioListener.cs` | Who is heard on a radio: every speaker with a recogniser of their own, where a transmission ends, recording, misses, and telling pilots from the bot's own voice. Also `IHotwordDetector`. |
| `KeyedRequest.cs` | Whether a transmission without the wake word was meant for the bot, from its transcript (`AnswerWithoutWakeWord`). |
| `AudioFrontEnd.cs` | The anti-alias filter, decimation and optional auto-gain feeding the detector; `AudioRing`, the ring buffer holding a speaker's current transmission. |
| `HotwordVariants.cs` | Accepting several spellings of a wake word whatever the spacing, proposing them from recordings, and near misses for the log. |
| `RadioIdentity.cs` | A radio's wake word and voice: its own, else the towers', else the global ones. Ask this, never `Keyword` or `Voice` alone. |
| `WakeWordVocabulary.cs` | Whether the speech model can produce the wake word at all. |
| `RateLimiter.cs` | Keeping one pilot from using the whole Gemini quota and the frequency. |
| `TowerPlan.cs` | Turning a mission's airfields into one tower radio each. Pure; the GUI applies the result. |
| `FrequencyAnnouncer.cs` | F10 markers and the startup message that tell pilots the generated frequencies. |
| `TuneInGreeting.cs` | Greeting a pilot who tunes onto a frequency — and, mostly, deciding when not to. |
| `TaxiNetwork.cs` | One airfield's taxi network from DCS's `.rn4` file — the reader follows DCS-ATC's reverse engineering of the undocumented format (Rollnetz.cs, GPL-3.0) — plus snapping to it and Dijkstra routing along usable edges. Nodes are 4x4 matrices whose rows 0–2 are the node's frame — not always a clean rotation: on a slope DCS tilts the forward row without re-normalising the others (Sas Al Nakheel) — and row 3 the position; the reader takes rows of 0.8–1.2 length with w exactly 0 and the up row mostly up. **Topology from the header's node numbers, line from node A over the inner points to node B** (`Build`): the first and last point DCS stores lie beyond the nodes, like spline handles — one 100 m out at Krasnodar-Center. `Edge.A` is always the node at the line's first point. A line much shorter than the straight way between its header's nodes cannot connect them (DCS-ATC #62); it is attached to the nodes within 10 m of its inner ends instead (at Vaziani such a line is the only way to a runway end), and dropped only when none fit. The same goes for a line whose header names nodes that exist but more than 15 m from its inner ends (a shift of the node numbers, Sas Al Nakheel); `Reattachments` keeps what was named and what was found, for the report. A line of six or more points between nodes at most 15 m apart (`ShortLink`) is always kept: there DCS's points bunch up, and those links hold the airfield together. |
| `TaxiAirfield.cs` | Runways, stands and airfields in map coordinates (x north, z east, as DCS and the `.rn4` files use), the Eval query that reads them, matching networks to airfields by content, and merging runways DCS lists twice on one strip (`MergeOverlapping`). |
| `TaxiPlanner.cs` | Routes without names: the holding point drawn on the hold line nearest the start of the runway, the route there or to the nearest free stand, the turns at junctions and every runway crossed with where to hold short. Runway lines (`LayoutOf`, including those running past the painted ends — `RunwayZone`; a piece inside the strip is never more runway) are expensive for a route (`RunwaySurcharge`), not forbidden: where the only way across is over the runway or its overrun (Kobuleti), the route takes it and holds short; distances to a runway are to its stretched centreline, so a taxiway joining at an end has a holding point too. A stretch along a runway is one `Crossing` with its `Travel` (a backtrack), and two visits close together are joined (`JoinBacktracks`). |
| `TaxiClearance.cs` | The taxi instruction as words: to the holding point of the runway in use, or to a free stand; the route said as distance, first turn, hold short or backtrack. Pure. Falls back to the bare instruction without a network. `TaxiClearanceMemory` keeps each pilot's last one for *say again taxi*. |
| `AirfieldCharts.cs` | Holding point signs and tower frequencies per map: the built-in layer (`Data/airfield-charts.json`, embedded) and the user's `airfield-charts.json` on top (`AirfieldChartBook`), and reading positions as text (`GeoText`). |
| `TaxiTry.cs` | Taxi instructions from any stand or after a landing, for the editor's *Try taxi instructions* (`TaxiTryCard.razor`); the drawing is the taxi check's (`TaxiCheck.Svg`, `TaxiCheck.FrameOf`). |
| `TaxiSignReader.cs` | The holding points of an installed map from its taxiway signs: which tiles make a board (DCS has two ways, the Germany map's being the other), what it says, which two boards belong together, which airfield they stand on. To add a map to the built-in data, read it in with the editor and copy its airfields over from `airfield-charts.json`: the format is the same. |
| `SceneryFile.cs` | Picking objects by name out of a terrain's `.scn5`, without loading it. The format follows the notes of dcs-terrain. |
| `MapProjection.cs` | DCS map coordinates to latitude and longitude and back without a mission: fitted to the map's `Beacons.lua`, else from a list. |
| `TaxiSigns.cs` | A sign's latitude and longitude onto DCS's map without a projection table, which holding point a route ends at — or that it is not certain — and saying the letter. |
| `DcsInstall.cs` | Finding the DCS installation (config, chat bridge hook, registry incl. other users' profiles, Steam, usual folders) and a map's folder under `Mods\terrains` (via `entry.lua` when the names differ). |
| `DcsTaxiService.cs` | Map, airfields and declination from DCS-gRPC plus the map's networks, in one snapshot; a reload for the same map reuses the networks already read. |
| `TaxiCheck.cs` | The `--taxi-check` report: per airfield the match, sample routes with the clearance text, and an SVG drawing. |
| `TowerCalls.cs` | The tower that notices takeoffs and landings: which radio is that airbase's tower, whether SRS shows the pilot on it, the sentences, and the state that keeps touch-and-goes, bounces and duplicates quiet. |
| `DcsFlightEvents.cs` | Takeoff and land events from DCS-gRPC's event stream, in their own subscription, turned into `TowerCalls.FlightEvent`. |
| `LiveAirPicture.cs` | Every aircraft kept current by two `StreamUnits` subscriptions; live only once the opening snapshot is through, otherwise the intel service reads per request. |
| `DcsCombatEvents.cs` | Kill, crash and dead events from DCS-gRPC's event stream, in their own subscription, turned into `CombatEvent` for the splash calls. |
| `VersionInfo.cs` | Which build this is: the version and build time the installer script stamped in. |
| `WindowsServiceManager.cs` | Install/start/stop/remove the service, via PowerShell rather than parsing localized `sc.exe` output. |

`Darkstar.Core` — understanding and answering requests:

| File | What it does |
|---|---|
| `TriggerMatcher.cs` | Whole-phrase, word-boundary trigger matching. **Every** new trigger list goes through this, never `Contains`. |
| `PilotNames.cs` | Matching an SRS name to a DCS player, and speaking callsigns. Read the rule order before touching it. |
| `DcsIntelService.cs` | Tactical replies: bogey dope, picture, threat, alpha check, friendly positions, ground targets. Also the bearing/range/altitude helpers. |
| `FriendlyPosition.cs` | "Where is Springfield 2-1?" — target extraction and the safety rules. |
| `GroundTargets.cs` | High value ground targets: which groups count (name prefix, SAM launcher table), the pick (longest SAM reach, then nearest; near a point or along the route), the waypoint in the call, the read-only route Lua and the reply. Pure; `DcsIntelService` fetches and shows. |
| `Coordinates.cs` | Latitude/longitude as DMS, DDM and MGRS, for the screen and spoken figure by figure. MGRS is its own WGS84 UTM conversion with the Norway and Svalbard zones — checked against an independent library in the tests. |
| `RadioCheck.cs` | "Radio check", answered on every radio. |
| `ThreatCircleService.cs` | The standing watch and its watch loop: per-circle pace (faster with a jet close by), the splash queue, the loss-event reader. |
| `ThreatCircleCalls.cs` | Merged, faded, splash: what a circle says after the warning, decided purely from a sweep or a loss and the circle's memory. |
| `DcsAirfieldService.cs`, `AirfieldReport.cs` | Runway in use, ATIS, divert and the taxi requests (classified first; the aircraft located, checked to be on the ground at a field, the taxi data loaded at most every 30 s), including the runway-query Lua. |
| `RadioRoles.cs` | Which frequency serves which kind of request, and the handoff. |
| `WhisperClient.cs` | Local transcription through whisper.cpp, used when `SpeechEngine` is `Whisper`. Reduces 48 kHz to the 16 kHz Whisper wants through the same anti-alias filter the wake word uses, resetting it per transmission; one decode at a time; strips Whisper's `[BLANK_AUDIO]`-style annotations before anything matches a trigger against them. |
| `NetworkUse.cs` | What, if anything, leaves the machine for the internet with the current settings. A pure function of the config, logged at every start as a list rather than a verdict — "we run this offline" is kept or broken by four unrelated settings, and a list can be checked where a claim has to be trusted. |
| `WhisperTranscript.cs` | Turns what Whisper emits into what a pilot said: strips `[BLANK_AUDIO]`-style annotations and Whisper's leading space. In Core rather than beside the client so the suite tests the shipped code and not a copy of the expression. |
| `WhisperModelCheck.cs` | Checks a Whisper model file before the native library gets it. Reads the size and the ggml marker, because the failure that happens is the half-finished download, not the missing file. File system injected, so the suite tests it without a 466 MB model on disk. |
| `DcsMenuService.cs` | The F10 menu: building it per flight over DCS-gRPC, reading the clicks back out of the event stream, and the on-screen reply. The decisions are pure and sit at the top of the file; only the connection handling is below. |
| `CallCatalog.cs` | Every call a pilot can make, as one list, and which of them make sense right now. Deliberately knows nothing about *how* the request arrived — spoken, F10 menu, or a radio wheel later — so a second input path is a new front end rather than a second catalogue that drifts from this one. |
| `SpeechQuality.cs` | What the bot works out about its own listening: how many transmissions it understood, how many it guessed at, and how often a pilot simply said it again. That last one is the only figure here that is not the bot grading its own work — the pilot keying up four seconds later is them saying the answer was no good. Pure, so every count can be stated as "these transmissions, that number". |
| `TranscriptCorrection.cs` | Correcting the transcript before anything reads it: the spelling table, `corrections.json` (`CorrectionBook`), near-miss callsigns (`TranscriptFixer`), and the list of misses the editor turns into corrections (`SpeechReview`). Only `corrections.json` may turn words into a request. |
| `SpeechUnderstanding.cs` | Between "the transcriber returned words" and "the bot acts on them": the names the transcriber is told about (`SpeechHints`, never a request phrase), Gemini's instruction and answer schema (`TranscriptionPrompt`), reading the answer (`Hearing`), asking back instead of guessing (`UnclearRequests`) and the read-back (`RequestNames`). |
| `SetupChecklist.cs` | The editor's setup checklist: ten steps judged from the settings and the files on disk, required ones deciding where the editor opens, and the bot's own startup warnings for the same settings. |
| `ChatBridgeSetup.cs` | The config editor's setup for the chat bridge: finds the DCS Saved Games folders in every profile it may read (by DCS's own files, not by name), orders them likeliest server first, and installs the hook - embedded in this assembly from `dcs/Scripts/Hooks` - together with the `ChatBridgeFolder` that matches it. A test keeps the embedded copy equal to the file. |
| `ChatBridge.cs` | The bot's half of the chat bridge: reads the request files the server hook `dcs/Scripts/Hooks/Darkstar-ChatBridge.lua` drops, matches the typed text to a call, and keeps the heartbeat file that tells the hook the bot is running. The two halves never meet in one process, so the format between them is pinned down in `ChatBridgeTests` against the hook's own source. |
| `FrequencyText.cs` | Frequencies as pilots read them, `252.000`, for the editor - shown and parsed with a point on every machine, while `config.json` keeps hertz. A German Windows formats "252,000" otherwise. |
| `RadioWheel.cs` | The radio wheel's logic and the player's `wheel.json`: which slices it has (the F10 menu's calls, always in the same place), the chat line a pick types, which slice a hat direction points at, and the file it hands to the client hook. `WheelState` is what the server last said it answers (`State.txt`, read tolerantly) and which slices that greys out; `WheelSettings` keeps the last call for `Enter`. The window in `src/Darkstar.Wheel` only draws and reads keys; everything it decides is here, where it can be tested without a desktop. |
| `WheelChecks.cs` | What the wheel's status window lists — key, button, keyboard hook, the hook in each DCS under `Saved Games` (`FindHooks`), the server's answer, unsent picks — each with what to do. Pure; the wheel gathers, this judges. |
| `PilotEcho.cs` | The sentence a menu click is read back with, and which voice speaks it. Both are decisions that only show up as "the radio chatter is confusing" after a mission, so both are pure functions here rather than inline in the transmit path — the voice choice in particular prefers a different *gender* over merely a different name, because two male voices in the same accent do not read as two people. |
| `PilotRoster.cs` | Who is on station and what they were last told — the state behind `check in`, `check out` and `say again`. Keyed by SRS name, capped so a server running for weeks does not grow a dictionary per pilot who ever spoke. Knows nothing about DCS, which is why "say again" still works on an installation with no mission connection at all. |
| `TacticalCalls.cs` | The arithmetic and the word choice behind `declare`, `spike` and the picture: reading a bearing and range out of what the pilot said, the cone that decides whether a contact is on a called bearing, and the formation words. Has its own number parser because `PilotNames.NormalizeSpokenNumbers` maps "for" to 4 — correct for callsigns, fatal for "zero three zero **for** four five". |
| `ConfigProfiles.cs` | Several named `config.json` files under `Profiles\`, and the rules for turning a profile name into a file name. The name rules are the substance: a name becomes a path, so `..\config` would write outside the folder and `CON` is not a file on Windows at all. Refuses the forbidden characters from a fixed list rather than `Path.GetInvalidFileNameChars()`, which answers for the machine it runs on — on Linux that is the separator and NUL, so a colon would pass the check here and be refused by the only OS the bot runs on. Activating parses the profile before it overwrites anything, because the alternative is a bot that no longer starts. |
| `ConfigBackup.cs` | The editor's backup and restore: the three settings files and the profiles in one ZIP with a `darkstar-backup.json` note. Restore reads and parses everything the way the bot will before it writes anything, backs the current state up first, and takes only known names and valid profile names from the archive, so an entry like `..\x` is never a path. A copy made without keys blanks the credentials listed in `SecretFields` — a test compares that list with `AppConfig` — and restoring it keeps the keys already configured. |
| `EditorSearch.cs` | The config editor's search: a table of every heading, card, switch and field label of the panels with the settings each edits, German synonyms, and the matching (every word must match; an exact setting name ranks its field first). Generated from the panels; `EditorSearchTests` fails when a label is not on its page or a setting a panel uses cannot be found there. |
| `EditorSettings.cs` | The things the config editor remembers about itself between launches — the chosen config folder, the last activated profile, the colour theme and the Listen buttons' test sentence — in `%LOCALAPPDATA%\Darkstar\editor.json`. Deliberately not in `config.json`: that file gets copied around by the profiles, so the editor's own state would ride along and activating a profile could change where the editor looks. Never throws; an unwritable file means the editor forgets, not that it fails. |
| `StartupPaths.cs` | The folder the settings were read from, the three files in it, their sizes and when they were last changed — logged before any of them is opened. Exists because a warning that says `config.json` is read as a statement about the file on screen, which is wrong the moment a second copy exists (a `bin\Debug` build beside the repository, an old install beside a new one), and then every symptom points at the settings when the question is *which* settings. The formatting is pure; only `Inspect` touches the disk. |
| `DcsGrpcChannels.cs` | Shared `GrpcChannel` per address — a channel owns an HTTP/2 connection and is meant to be reused. |
| `DcsGrpcTester.cs`, `DcsGrpcExplorer.cs` | The connection test and the read-only mission-data browser. |

### Conventions worth knowing before you add a feature

- **Trigger phrases go through `TriggerMatcher`.** A bare `Contains` check is what once made the bot answer "bogey dope" to anything it couldn't make out.
- **Never put a trigger phrase in the default `vocabulary.json`.** That list tells the transcriber to snap similar-sounding audio onto its exact spelling, which manufactures commands nobody gave.
- **Never interpolate user input into the runway Lua.** `DcsAirfieldService.RunwayQueryLua` is a compile-time constant that asks for all airfields at once, precisely so nothing from a transmission can reach `CustomService.Eval`. `atistest` asserts that property.
- **Put decision logic in a pure function.** `FileRetention.Decide`, `HotwordVariants.Suggest`, `FriendlyPosition.CleanTarget` and the bearing helpers are all testable without DCS, SRS or Windows — which is the only reason they are tested at all.
- **A new capability that reveals information needs a reason to be on.** Friendly positions default to off and refuse a caller whose coalition is unknown; the comments in `FriendlyPosition.cs` explain why. Follow that pattern rather than adding an always-on feature.

## Tests

```powershell
dotnet run --project src/Darkstar.Tests
```

One command, a readable transcript, exit code 0 when every assertion held. No SRS server, no DCS, no Gemini key and no speech model are needed — which is the point: a test you can only run with a mission loaded is a test nobody runs.

| File | Covers |
|---|---|
| `Test.cs` | The whole harness: a counter, `Check`, `Eq`, and finding the repository root by walking up to `Darkstar.sln`. |
| `SrsAndVoskTests.cs` | Locating `DCS-SR-ExternalAudio.exe`, validating a Vosk model folder, the detector's wiring. |
| `AudioFrontEndTests.cs` | The anti-alias filter and decimation, measured against test tones. |
| `PilotNameTests.cs` | Matching an SRS name to a DCS pilot, rule by rule, including the cases it must refuse. |
| `AirfieldTests.cs` | Runway selection, ATIS units, the radio roles and the handoff. |
| `TranscriptCorrectionTests.cs` | The spelling table held to spelling only, the operator's corrections and their limits, near-miss callsigns (and that request words never become names), flight numbers said as one number, both files on disk, the list of misses, and where it is all wired in. |
| `TaxiNetworkTests.cs` | A small airfield built in the test and written as a `.rn4` file in the layout DCS uses, handles included (no real file is ever in the repo): reading, lines stored either way and with DCS's outer handle points (one 100 m out), a misread shortcut, runway lines past the ends, one straight segment across a runway, leaving a runway, an island field reached only along its runway (a backtrack, said as one), a header that cannot be right, two aprons joined only over the overrun, a side connector inside the strip, user folders kept out of reports, holding points, routes with turns and crossings, parking, matching, the report, the taxi instruction a pilot hears (with and without a network), say again taxi, finding DCS. Every case from a real report gets one here. |
| `AirfieldChartTests.cs` | Reading a chart, what ships, the user's layer and importing over it, positions as text, the conversion against the full projection, when a holding point is named and when not, reading signs out of a small scenery file made in the test, map coordinates, and the generated towers' frequencies. |
| `TowerCallsTests.cs` | Which tower speaks for which airbase (named, single, FARP, ambiguous), who counts as listening, the sentences, touch-and-go, bounce and repeat rules, the conversion from the DCS event, and the wiring. |
| `PiperTests.cs` | Piper names and the catalogue (pinned revision, licences), the folder rules and what counts as a downloaded voice, the command line, WAV reading and the Ogg stream (closed, no sample short), zip entries kept inside their folder, and the fallback to a spoken reply. |
| `VoicePreviewTests.cs` | The Listen buttons: the sample sentences, `{callsign}` and the length limit, the stand-in for an empty voice, the failure lines, and that the editor plays through one registered player that never throws. |
| `SpeechUnderstandingTests.cs` | The hint list (order, tags off, no request phrase from the mission, the cap), Whisper's prompt, Gemini's instruction and schema, reading its answer, every case of asking back, the yes/no words against the request phrases, the read-back, and that the bot asks before anything reaches the mission data. |
| `BackupTests.cs` | Backup and restore round trips, the copy without keys, and every way a restore must refuse with nothing changed: not a ZIP, no `config.json`, a file the bot could not read, a newer format, a duplicate, an oversized entry, paths outside the folder. |
| `GroundTargetTests.cs` | Coordinates (MGRS against an independent library incl. Norway and Svalbard, DDM/DMS with the carry, spoken), which groups are targets, the pick, the waypoint in the call, the flight-plan JSON and the read-only route Lua, the format per aircraft, the replies, the classifier, the menu and the warnings. |
| `ThreatCircleCallsTests.cs` | Merged, faded and splash sweep by sweep: the merge range and the 30 s limit, helicopters, turned away versus faded, a pop-up after fading, splash once per loss, good kill never for a friend, the event parsing, the words and the settings. |
| `RadioListenerTests.cs` | The wake words that used to be lost: two pilots at once, a call over before the recogniser is, a call while the bot talks; what a recording and a miss contain; spacing, near misses, the vocabulary check. |
| `PerformanceTests.cs` | The cheaper versions give the same answers: the pre-roll ring against the list it replaced, the log tail against reading the whole log, and that mission data is shared between askers and nothing is built for a log level that is off. |
| `HousekeepingTests.cs` | Retention, alpha check, radio check, voices, wake-word variants, friendly positions, rate limiting, the installer's contents, and the documentation checks. |

**Read files through `ReadSource("relative/path")`, never by absolute path.** A test that hard-codes `/home/you/...` or `C:\Users\you\...` passes on your machine and throws on everybody else's, halfway through the run. `Program.cs` checks for that before any suite runs and stops with the file and line, because the alternative is a stack trace where an explanation belongs.

**There is no test framework on purpose.** Most of these assertions are about a spoken sentence, an arithmetic result, or whether a source file still says what a comment claims — none of which needs xUnit, a runner plugin or an attribute vocabulary. A dependency-free test project still builds in five years and can be read start to finish.

Three kinds of assertion appear, and the third is unusual enough to explain:

1. **Behaviour** — call a function, check the answer. Most of the suite.
2. **Numbers with an independent check** — one degree of latitude is 60 nautical miles by definition, so a range calculation can be verified without trusting the formula it was written from.
3. **Arrangement** — reading a source file as text to assert that a radio check is answered *before* the tactical classifier, that no user input can reach the runway Lua, that the coalition guard runs before any player lookup. Those properties live in the order of the code rather than in its behaviour, so there is nothing else to call. They are brittle by nature: if you move code and one fails, check whether the property still holds before re-anchoring the assertion.

The suite also checks the documentation against the code — every setting, every command-line option, every source file in the map above, and every internal cross-reference. Adding a setting without documenting it fails the build.

`Darkstar.Core` grants `InternalsVisibleTo("Darkstar.Tests")`, so helpers can stay `internal` instead of being made public purely to be tested.

## Continuous integration

`.github/workflows/build.yml` runs on every push and pull request:

- **`test`** — restores, builds the whole solution in Release, runs the suite. On `windows-latest`, because `Darkstar.Gui` is WPF and only builds there; a green tick on Linux would simply never have covered the GUI.
- **`bot-only`** — publishes the bot exactly as `build-installer.ps1` does, then checks the output contains nothing but the file types a running bot needs. That catches a NuGet package quietly dropping localized resource folders or XML documentation into what the installer packs, which nothing else would notice.

## Setting up a dev environment

Run `setup-dev-environment.ps1` from the repo root — it checks/installs the .NET 8 SDK, the required Visual Studio 2022 workloads (`.NET desktop development`, `ASP.NET and web development`), the WebView2 Runtime, and a Vosk model, then does a trial `dotnet restore`/`build` of the whole solution. It's safe to re-run any time; every step skips itself if already satisfied.

```powershell
.\setup-dev-environment.ps1 -ProjectRoot "C:\path\to\this\repo"
```

## Making changes

1. Open `Darkstar.sln` in Visual Studio 2022 (don't open an individual `.csproj` directly — see the note in `setup-dev-environment.ps1`'s parameter docs about why the exact folder layout matters).
2. Set `Darkstar` (and/or `Darkstar.Gui`) as the startup project.
3. Build and test locally against a real or test SRS server before opening a PR.
4. **Adding a project?** Put it in its own folder under `src/`, beside the others, and never above another project. The bot used to sit in the repository root with everything else underneath it, which made the SDK compile all of them into the bot — duplicate assembly attributes, "only one compilation unit can have top-level statements", errors that say nothing about the real cause. That needed a blanket `<Compile Remove="*\**\*.cs" />`, which is now gone because nothing nests. A test checks the property generally: any project with another beneath it must exclude subfolder sources.
5. If you touch a `.razor` file in `Darkstar.Gui`, keep the explicit `@namespace` directive at the top of the file — it's a required workaround for a known Blazor Hybrid + WPF namespace-derivation bug ([dotnet/maui#5861](https://github.com/dotnet/maui/issues/5861)), not leftover cruft.
6. If you add a new `AppConfig` field, also add a validation check in `ValidateValues` and document it in [configuration.md](configuration.md) **and both manuals**. This is checked rather than trusted: the test suite reflects over `AppConfig` and `RadioConfig` and fails when a setting is missing from `manual-en.md`, `manual-de.md` or `configuration.md`. It does the same for the `--test-hotword` options, for the source-file map above, and for every internal cross-reference in the documentation — a renamed heading leaves its links dead, which is easy to do and invisible afterwards.
7. **A `.csproj` is XML, and XML forbids `--` inside a comment.** A comment mentioning a command-line switch written with two hyphens makes the file malformed: MSBuild on the command line swallows it and builds happily, while **Visual Studio refuses to load the project**. Write it as "the version switch" or in backticks outside the comment. The test suite parses every `.csproj`, `.xaml` and `.config` in the tree for exactly this reason — nothing else did, because the offline build harness compiles the *sources* through stand-in project files and never reads the real ones.
8. **Numbers a pilot sees or hears are formatted with `CultureInfo.InvariantCulture`.** A frequency is `133.000 MHz` on every machine: it is read off an F10 marker, typed into SRS and compared against `config.json`, none of which have a regional setting. A plain `ToString("0.000")` follows the operator's Windows and writes `133,000` on a German one. Log lines and diagnostics are covered by both applications setting the invariant culture at startup; anything a pilot reads or hears states it explicitly, so it holds wherever the library is hosted. **The test suite runs under `de-DE` on purpose** (`Darkstar.Tests/Program.cs`) — that is what turns this from a rule into a check.
9. A new trigger list goes through `TriggerMatcher` and gets added to `AppConfig.FindVocabularyTriggerConflicts`, so a phrase that also sits in `vocabulary.json` is reported at startup.

## The pilot kneeboard

`docs/kneeboard/` holds the handout players get, in two languages: `darkstar-kneeboard-en.html`
and `darkstar-kneeboard-de.html` are the sources, the PNGs and PDFs beside them are generated by
`build-kneeboard.py`, which always renders both. **Edit the HTML and re-render; never edit the
PNGs.** The calls stay English in the German version - that is what the bot listens for; only the
prose around them is translated. The script refuses to produce a page whose content has grown past 1024 CSS px,
because a kneeboard page does not scroll — it silently loses its bottom, which is how the first
draft shipped without two of its calls.

The test suite checks that every call the bot answers has a spoken wording on the kneeboard, that
every sample phrase can be asked for from it, and that the rendered pages are 1536 × 2048. Add a
call, and it fails until the kneeboard knows about it.

## Pull requests

- Keep PRs focused on one change/feature at a time.
- Describe what changed and why in the PR description; screenshots are appreciated for GUI changes.
- Update [configuration.md](configuration.md), both manuals and [changelog.md](changelog.md) alongside any user-facing change. The documentation checks above will tell you if you missed a setting, but they cannot tell you the prose is right.
- Explain *why* in a comment wherever the obvious implementation would have been wrong. Much of this codebase's value is in those comments — the whole-word trigger matching, the anti-alias filter, the log-file-by-name rule and the coalition guard on friendly positions all look like over-engineering until you know what went wrong without them.

## Reporting issues

Please include your `config.json` (with `GeminiApiKey`, `DiscordWebhookUrl`, and `DcsGrpcApiKey` redacted) and the relevant excerpt from `logs/` when reporting a bug — most issues are much faster to diagnose with the actual log output than a description alone.

## Data from other projects

| What | From | Terms |
|---|---|---|
| How a scenery file (`.scn5`) is laid out | the notes of [dcs-terrain](https://github.com/tritiumgg/dcs-terrain) by tritiumgg | MIT. No code taken. |
| Tower frequencies and airfield positions (`src/Darkstar.Core/Data/airfield-charts.json`) | the values DCS has, as in [pydcs](https://github.com/pydcs/dcs); the Caucasus checked against two published tables | Values only, no code. |

Each map's `Source` in the file says the same, and the config editor shows it.
