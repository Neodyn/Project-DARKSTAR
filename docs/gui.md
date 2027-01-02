# Config Editor GUI (`Darkstar.Gui`)

A desktop editor for `config.json`, `phrases.json`, `vocabulary.json`, `corrections.json` and
`airfield-charts.json` — an alternative to hand-editing JSON.

Built as a **Blazor Hybrid** app: a WPF window hosting a WebView2 pane that renders Razor
components. That lets the interface reuse plain HTML/CSS while calling straight into
`Darkstar.Core` — the same `AppConfig`, `PhraseBook` and `VocabularyBook` classes the bot itself
runs on, with no serialization boundary between them.

- **Executable:** `Darkstar.ConfigEditor.exe`, `net8.0-windows`
- **Needs:** the WebView2 Runtime (installed by `setup-dev-environment.ps1` or the installer)
- **Title bar** carries the build: `1.2 (built 2026-10-08 14:33 UTC)`, or `0.0.0-dev` for one built
  from source. Small and grey on purpose — reference information, not a headline, but always
  visible, because the question it answers only comes up when something is already wrong.

## Shared config with the bot

On startup the editor looks for the same files the bot service reads:

1. its own folder,
2. every folder above it,
3. any `bin\` subfolder of those, searched recursively.

Step 3 is what finds the bot's real output folder (`bin\Debug\net8.0\`), which is a sibling branch
rather than an ancestor. If nothing is found anywhere, it falls back to its own folder and offers
to create fresh files there.

The footer has two buttons:

- **Discard** — reverts every unsaved change by reloading from disk.
- **Save** — writes all four files back, backing the previous version of each up to `Backup/`
  first (see [configuration.md](configuration.md#backups)).

## The sidebar

Styled after a radio's channel selector, one channel per settings panel. The channels are grouped
by the question you are answering, and they count straight up:

| Group | Channels, in sidebar order |
|---|---|
| **SERVER** | CH1 Connection, CH2 Windows Service, CH3 Profiles & Backup |
| **RADIO & SPEECH** | CH4 Radios, CH5 Speech, CH6 Phrases, CH7 Vocabulary (with the corrections) |
| **MISSION DATA — CH8** | Server & test, Tactical replies, Airfield & taxi, F10, chat & wheel, Mission explorer |
| **MONITORING** | CH9 Discord, CH10 Logging |

Three things about that table are deliberate:

- **The order is the numbers.** A group comes before another when its lowest channel number is
  lower, and inside a group the numbers ascend — so the sidebar reads 1 to 10 with no jumps. That
  is the whole rule, and it means a new panel has exactly one place to go.
- **CH8 is five entries rather than one.** It had grown into a thousand-line page holding the
  connection, every reply setting, two test buttons and a 38-query explorer; no amount of grouping
  in the sidebar helps a page nobody can find anything on. Split in three first, the middle part
  grew taxi, the F10 menu, the chat and the radio wheel and was split again by subject. All five
  are still CH8.
- **A panel does not change its number.** This documentation names the channels in about three
  hundred places, so the number is part of the panel's identity.

That last rule was broken exactly once, to get the first one. Two earlier versions kept the
original numbers and sorted the groups by how a setup is actually done; both left a sidebar that
jumped — 1, 9, 10, 2, 3, 4, 5, 8, 7, 6 at worst — and both were wrong, because the numbers are
what people navigate by and a channel selector counts upwards. So the numbers were reassigned in
one pass, every reference with them, and they are fixed again from here.

The suite asserts the exact order **and** the rule behind it, so neither a stray panel nor a
reordering with the expected list "fixed" to match gets through; see `EditorPanelTests`.

An entry is marked **off** when the thing it configures is switched off in the configuration. That
means "you turned this off", never "this is unreachable right now" — a connection that cannot be
reached is a different problem, reported on the panel itself.

## Search

The box on top of the sidebar, focused from anywhere with **Ctrl+K** (`wwwroot/js/editor.js`, the
editor's one script). Typing replaces the sidebar with up to ten results, each with the page and
card it is on; ↑ ↓ and **Enter**, or a click, open the page, and the script scrolls to the field and
flashes it — found by the text the panel shows, inside the named card, since labels like
*MODULATION* occur twice on a page. A field hidden behind a switch that is off falls back to its card.

The index is `EditorSearch` in `Darkstar.Core`: a table of every heading, card title, switch and
field label, generated from the panels, with the `config.json` names each one edits, plus German
synonyms (*Stimme* → voice, *Funkrad* → wheel). Every word typed must match; a setting's exact name
ranks its field first. `EditorSearchTests` holds the table against the panels — every label must be
on its page, and every setting a panel uses must be findable there by its name — so a field added
without an entry fails the suite.

## Setup checklist

The entry above the channels, and the start page while a required step is open
(`SetupChecklist` in `Darkstar.Core`, `ChecklistPanel.razor`). Ten steps, the first five required:
SRS server, `DCS-SR-ExternalAudio.exe`, the Vosk model, transcription (Gemini key or Whisper model),
radios (with a frequency, and a voice this PC has); then DCS-gRPC, the chat bridge hook, the Windows
service, a backup and Discord. Each is judged from the settings on screen and the files on disk with
the same checks the bot makes at startup, and links to the page that fixes it.

What `config.json`
does not say — service installed, voices on this PC, backups — is gathered when the page opens; a
fact that cannot be found out is said to be unknown, not guessed. Below the steps: every warning
`AppConfig` would log at startup. The sidebar entry carries the count of required steps still open.

## Colours: dark and light

**☾ DARK** and **☀ LIGHT** in the title bar switch the whole editor; the choice is remembered in
`editor.json`. Every colour in `app.css` is a variable defined twice, once per theme, and the
panels use only those variables — `EditorPanelTests` fails on a colour written anywhere else,
because it would look right in one theme and wrong in the other. The light colours are not the dark
ones inverted: amber, teal and green had to get much darker to stay readable as text on white.

## Buttons

Everything that can be clicked looks like a button, in one of three kinds:

| Kind | Looks | Used for |
|---|---|---|
| Main action | Filled teal, white or dark text | The one thing a card is for: **Detect SRS installation**, **Test connection**, **Search this PC…**, **Back up**. At most one per card. |
| Other actions | Framed, tinted, teal icon | Everything else: **Pick a folder**, **Show reply**, **Add radio**, **Refresh**. |
| Text button | Underlined text | **Cancel**, **Close**, **Forget it** — in red for removing something. |

Remove and restore buttons that change something for good are red. Small framed buttons in list
rows (**activate**, **restore…**, **✕**) turn red under the mouse when they remove something.
Several buttons sit together in a row; a button that is working shows a turning spinner instead of
its icon. Teal means "can be clicked" and nothing else: badges such as *installed* or *in use* are
grey with a coloured dot, and the keyboard focus is an amber ring on whatever has it.
**Save changes** at the bottom keeps its amber, as the one button that writes the files.

## Path fields have a Browse button

Every setting that holds a path has **Browse…** beside it, opening Windows' own picker:

| Channel | Field | Picks |
|---|---|---|
| CH1 | ExternalAudio.exe path | a file, filtered to `*.exe` |
| CH5 | Whisper model file | a file, filtered to `*.bin` |
| CH5 | Vosk model folder | a **folder** |
| CH2 | Bot executable | a file, filtered to `*.exe` |
| CH3 | Config folder | a **folder** |
| CH8 | Chat bridge folder | a **folder** |

Which of the two it is matters: a Vosk model is a directory containing `am\`, `conf\`, `graph\`
and `ivector\`, and the usual way to get that setting wrong is to point it at a file inside the
directory, or at the zip's outer folder, which contains only the model folder. A Whisper model is
a single `.bin`. The pairing of field to picker is asserted in the suite, because a folder field
wired to a file picker looks perfectly normal in a screenshot.

The picker starts in the folder the field already names, when that folder exists, and a file is
preselected so correcting a path is one click. Cancelling leaves the field untouched. On CH3 the
picked folder is only filled in — **Use this folder and load** still has to be pressed; on the
"not loaded" screen it loads straight away, since there is nothing on screen to lose.

Typing a path by hand works exactly as before. If a picker ever fails to open, the log says so and
the text box is still there. CH3's **Back up to file** and **Restore from file** use the same pickers
(a save dialog and an open dialog for `.zip`).

If anything in the editor fails in a way nothing else caught, the editor stays open, says so once in
a message box, and writes the details to `%LOCALAPPDATA%\Darkstar\editor-errors.log` — the file to
send along with a bug report.

---

## CH1 — Connection

| Setting | Notes |
|---|---|
| SRS host and port | |
| Client name | As it appears in the SRS client list. |
| EAM password | Only if the server requires external AWACS mode with one. |
| `DCS-SR-ExternalAudio.exe` | With a **Detect SRS installation** button, see below. |
| Callsign separator | How a pilot's callsign is cut out of their SRS name. The hint spells out the fallbacks and why `-` is never one. |
| Own coalition | Blue / Red / Spectator, as three buttons. |
| Restrict to own coalition | Ignore the opposing side entirely. |

**Detect SRS installation** looks the executable up instead of having it typed:

1. It first makes sense of whatever is already in the field — a folder, whether the SRS directory
   or the `ExternalAudio` folder itself, is resolved to the executable inside it.
2. Failing that, it searches both `Program Files` folders, per-user install locations and every
   fixed drive for the layouts SRS is known to use.

It reports what it found, says so when the configured path was already correct, and leaves the
field untouched when there is nothing to find. The probing lives in `src\Darkstar.Core\SrsPaths.cs`,
which the installer mirrors in Pascal script.

## CH2 — Windows Service

Installs, removes, starts and stops the bot's Windows Service, so it runs in the background and
after every reboot without anyone logging in.

The panel shows the live state (not installed / running / stopped), the display name, the start
type, and **which executable the service is actually registered to run** — with a warning when
that differs from the path configured below it, which is how a stale installation pointing at an
old folder gets spotted. On startup it checks the known service names (`Darkstar` and the
installer's `D.A.R.K.S.T.A.R.`) and preselects whichever exists.

| Button | What it does |
|---|---|
| **Install** | Registers the executable — pre-filled as `Darkstar.exe` next to the resolved config folder, since the service reads the config from its own folder — optionally with delayed auto-start so the network and SRS are up first, and optionally starts it right away. |
| **Stop and remove** | Asks for confirmation, stops the service, waits until it has really reached "Stopped", and only then deletes it. Deleting a running service merely marks it for deletion and leaves a ghost entry until the next reboot. |
| **Start / Stop** | Controls the installed service without removing it. |

Every operation that changes a service needs administrator rights, so Windows shows a UAC prompt
each time; the editor itself does not have to run elevated, and reading the status needs no
elevation. A dismissed prompt is reported rather than failing silently, and the output of the
elevated commands is shown in a details box when something goes wrong.

Internally this goes through PowerShell (`Get-Service` / `New-Service` / `Start-Service`) rather
than parsing `sc.exe` output, because `sc.exe` localizes its field labels — screen-scraping it
would break on a German Windows.

## CH3 — Profiles & Backup

Three things live here: which folder the bot's settings are in, several named `config.json` files
kept side by side, and a backup of all of it.

### The config folder

The field at the top is the folder the bot reads `config.json`, `phrases.json` and
`vocabulary.json` from — the one its `Darkstar.exe` sits in. Until this panel existed the editor
found that folder by searching near its own location on every start, and could only be corrected
before loading. The search is right on a normal installation and wrong in exactly the case that
brings somebody here: two copies of `config.json` on the machine, with the bot reading one and the
editor editing the other.

**Use this folder and load** switches to it and remembers it, so the next launch starts there — the
panel shows `remembered` once it does, and **Forget it** goes back to searching. A folder that no
longer exists is refused rather than created: a typo would otherwise produce an empty folder with a
fresh default `config.json`, and the editor would look like it had worked while the bot went on
reading the folder it always did. A remembered folder that has gone away (an unplugged drive) falls
back to the search.

The bot names the folder it actually used in the first lines of its own log — *Settings read from:
…* — so the two can be compared directly. See the first entry in the manual's
[troubleshooting table](manual-en.md#11-troubleshooting).

### Profiles

A profile is a whole `config.json`, saved under its own name in a `Profiles` subfolder of the
config folder. Activating one copies it over the `config.json` the bot reads.

| Action | What it does |
|---|---|
| **Save as profile** | Writes the settings **currently in the editor** — including changes not yet saved to `config.json` — to `Profiles\<name>.json`. Trying something out and keeping it without touching the live settings is the usual reason to be here. An existing name asks before replacing. |
| **activate** | Copies that profile over `config.json`, backing up the config that was there, and reloads the editor from it. The bot has to be restarted for it to take effect. |
| **delete** | Asks once, then deletes, leaving a copy in `Profiles\Backup\`. |

Deliberate limits, each for a reason:

- **The bot knows nothing about profiles.** It reads `config.json` and only that, exactly as
  before. All the copying happens in the editor, so there is no second way to point a running
  service at the wrong file.
- **`phrases.json` and `vocabulary.json` are shared**, not part of a profile. Swapping the fixed
  phrases along with a frequency plan is the kind of surprise that gets found mid-mission.
- **A profile that cannot be parsed is refused** before anything is copied, with `config.json`
  left untouched — overwriting working settings with a broken file leaves a bot that will not
  start, which is the opposite of what a profile is for.
- **A name becomes a file name**, so `..\config`, the characters Windows forbids, and the device
  names (`CON`, `COM1`, …) are refused with a message saying which rule was hit, rather than
  silently cleaned up.

The header line shows which profile was activated last, and whether `config.json` still holds what
that profile holds — *Active: Training* against *Active: Training — config.json has been edited
since*. That comparison is made on the settings rather than on the file text, so re-indenting a
file, or a `config.json` that predates a setting an update added, does not read as a change.

The editor's own memories — the chosen folder, the active profile, the colour theme and the Listen buttons' test sentence — are
kept in `%LOCALAPPDATA%\Darkstar\editor.json`, not in `config.json`. Keeping them in `config.json`
would carry them into every profile, and activating a profile could then change where the editor
looks.

### Backup and restore

A backup is the whole setup at one moment, in one ZIP file: `config.json`, `phrases.json`,
`vocabulary.json`, `corrections.json`, `airfield-charts.json` (if there is one) and, if **Include the profiles** is on, every profile. It is taken from the files
**on disk**, not from the screen — a backup is something to go back to, so it has to be a state the
bot has actually run with. Save first if the edits on screen belong in it.

| Action | What it does |
|---|---|
| **Back up to the Backup folder** | Writes `Backup\Darkstar-Backup-<date>_<time>.zip`, next to the automatic `.bak` copies. |
| **Back up to a file…** | The same, to a place you choose — a USB stick, another PC's share. |
| **Leave out keys and passwords** | Blanks `GeminiApiKey`, `DcsGrpcApiKey`, `DiscordWebhookUrl` and `ExternalAwacsPassword` in the copy, for one you hand to somebody. Without it the file holds all four: keep it like a password. |
| **restore…** / **Restore from a file…** | Reads and checks the backup, then asks: what it holds, when and by which build it was made, whether its keys are in it. Nothing changes until **Restore it**. |

What a restore does, in this order:

1. **Every file is parsed the way the bot reads it.** A broken `config.json`, phrases that are not
   a list of phrases, a backup from a newer version, an entry over 5 MB: refused, with nothing
   written. Half a restore — a `config.json` from one day beside a `phrases.json` from another —
   would be worse than either.
2. **The current state is backed up**, as `…-before-restore.zip` in the same list. Restoring that
   one undoes the restore.
3. **The files are written**, the profiles first and `config.json` last, each through a temporary
   file and with the usual `.bak` of what it replaces. Profiles that are not in the backup stay —
   a restore brings settings back, it does not delete work done since.
4. **The editor reloads**, so what is on screen is what the bot will read. Unsaved edits are gone,
   which the question before says. The bot needs a restart.

A backup made without keys keeps the keys already configured: restoring a shared copy must not
cost anybody their API key. The archive decides nothing about paths — only the three file names
and `Profiles/<name>.json` with a name the profile rules accept are restored; anything else is
listed as ignored and never written. An archive somebody zipped by hand, without the backup's own
`darkstar-backup.json`, is still accepted.

## CH4 — Radios

Manages the `Radios` list. The page is in two parts, so that a server with a tower per airfield —
twenty radios — is still a page you can find something on.

**The list.** Each radio is one line: frequency, modulation, callsign (the global one, marked
*default*, when it has none), its own wake word and voice if it has them, and three pills for what
it answers — **Tactical**, **Airfield**, **Positions** — lit when the radio answers that, outlined
when it only follows the global default, struck through when it does not. A tower and an AWACS
frequency are told apart at a glance. ✕ removes the radio without opening it. Generated towers are
listed under their own heading below the hand-built radios. **Add radio** sits at the top and opens
the new radio's form; with only one radio, that one is open from the start.

**The rest of the page** is a column of sections that open on a click and say in their head
whether they are on: *Voices on this machine*, *Calls on the wrong frequency*, *One tower per
airfield*, *Announce the frequencies in game*, *Greet a pilot who tunes in*, *Tower calls on takeoff and landing* and *Legacy
single-radio fields* (open by itself when there are no radios). The long explanations behind a
field are folded under a **+** line next to it. Search opens whatever section or radio its hit is
in.

Opened, a radio holds:

| Field | Notes |
|---|---|
| Frequency, modulation | MHz as a pilot reads it — `251.000`, typed with a point or a comma — and AM/FM. `config.json` keeps hertz, so nothing changes for an existing installation; a value that is not a frequency is refused with a line above the radios. |
| Wake word, callsign | Per radio. Empty shows what applies instead as a placeholder: the towers' wake word on a tower, else the global one. |
| Three role switches | **Default / On / Off** for tactical requests, airfield requests and friendly positions, with a line underneath stating what this radio ends up answering. |
| The transmit key is enough | Answers requests without the wake word, decided from the transcript. Says so when Gemini would get every transmission on the frequency; the radio's line in the list shows it as a tag. |
| Also accept as the wake word | Extra spellings for how the recognizer really hears it. |
| Voice | So the AWACS, the tanker and the tower sound like three people. Empty falls back to the towers' voice on a tower, else to the global one. |

**Why friendly positions are their own role** rather than part of the tactical one: it is a
different kind of decision. The tactical replies are about the enemy, that one is about your own
people — so a server can put it on a single squadron frequency and nowhere else.

A separate tower frequency is made right here: airfield on and tactical off, the reverse on the
AWACS frequency. The buttons are greyed out when a feature is off globally, since a radio can
narrow what the bot does but never widen it.

**The wake-word variants field** is what a non-English-speaking crew needs: a German speaker's
"Overlord" often arrives as `oberlord`. (`over lord` needs no entry: spacing never matters.) The
hint changes with the radio — one using the global wake word inherits the global variants, one
with its own does not, because variants follow the word rather than the radio. Both say the list
should come from a `--suggest-variants` run rather than from guesswork, since every variant also
raises the false-trigger rate.

**List available voices** (in the *Voices on this machine* section) runs `DCS-SR-ExternalAudio.exe --help` and shows
what this machine really has, as chips and as autocomplete in every voice field. Deliberately an
autocomplete and not a dropdown: with Azure or Google configured the valid names are the
provider's, and a picker would make exactly the best-sounding option impossible to enter. The
panel also says why that list is shorter than the Windows voice settings suggest — ExternalAudio
speaks through SAPI5, which cannot see Windows' modern "natural" voices.

**Pick a voice**, next to each radio's voice field, expands the same list for that radio; clicking
a name writes it in, and `global default` clears the field again. One radio's list is open at a
time, because a generated tower per airfield can mean a hundred radios on this page. The chips in the
*Voices on this machine* section are deliberately *not* clickable: that section belongs to no
radio, so a click there would have no radio to write to. On CH5, where there is only one voice field, the chips do write
into it.

**Listening to a voice.** A speaker button sits beside every voice the editor shows — the chips on CH4 and CH5, each radio's VOICE field, the global voice and CH8's pilot voice. It plays a sample on the PC's speakers through System.Speech, the SAPI5 engine ExternalAudio itself speaks with, so playing here and working on the radio are the same question. A name SAPI does not know is reported as missing, not played in a substitute voice: that substitute is exactly what the radio would *not* do. An empty field plays ExternalAudio's own fallback (by gender and culture, female en-GB unless the extra arguments say otherwise); a radio without a voice plays the global one; the pilot voice plays what `PilotEcho.PickVoice` would choose.

One player serves the whole editor (`IVoicePlayer`, registered once), so a second button stops the first, and every button shows *Stop* only while its own voice talks. The sentence is a picture call with the radio's callsign, or the one typed into CH5's **TEST SENTENCE FOR THE LISTEN BUTTONS**, kept in `editor.json`. Cloud voices cannot be previewed: they exist only at the provider. A `piper:` voice is made with `PiperRunner`, the same call the bot makes before sending, and played from its WAV.

**Piper voices** is a card of its own on CH5. **Download Piper** fetches the 2023.11.14-2 release into `piper\` in the bot's folder — shown on the card, deliberately not a field, so everything of the bot stays in one place (`PiperVoices.FolderIn`); the list below offers fifteen voices from `PiperVoices.Catalog`, each with its licence from the model card (non-commercial ones in amber) and *Download*, or once downloaded a speaker button, *Use as TTS voice* and delete.

One download at a time, cancellable, into a `.part` file that is moved into place only when complete. Downloaded voices join `Store.AllVoices`, so every chip, *Pick a voice* list, autocomplete and the checklist offer them; `Store.TtsVoiceList` stays ExternalAudio's alone, because the pilot voice the bot picks by itself only ever comes from there.

**Where do I get more voices?** is a collapsed block on both panels, from one shared component so
the two can't drift. It is not a download button, because no link reliably produces a voice
ExternalAudio can see: Windows installs OneCore voices, SAPI5 mostly cannot enumerate them, and a
voice that looks installed but isn't visible fails silently. So the block names the three routes
that do work — a language pack, a registry copy out of `Speech_OneCore`, or the third-party
`NaturalVoiceSAPIAdapter` — ordered by what they cost if they go wrong, with the warning attached
to the one that carries it.

The section *Calls on the wrong frequency* holds `WrongChannelReply`, the sentence that sends a pilot to the frequency
that does serve their request. The hint states the rule that makes it safe: it is used only when
**exactly one** other radio serves the request, and emptying the field switches the handoff off.

### Towers: wake word and voice

One place for all towers — every radio with airfield requests on and tactical ones off; the section
says how many that are. Its head shows the word and the voice.

- **Tower wake word** (`ATC`) and the spellings that count as it. Empty shows the global one.
- **Tower voice**, with *Listen* and *Pick a voice* as on a radio; the sample speaks as
  "Batumi Tower". `global voice` clears it.

### One tower per airfield

Reads the airfield list from the mission loaded right now and makes a radio for every airfield. The base
frequency, step, callsign suffix and modulation are editable above the button; its head says how many
generated towers there are.

- **Frequencies** chooses between the airfields' own (VHF or UHF, from the airfield charts) and
  invented ones. First frequency, step and modulation apply to invented ones only; a card says so,
  and that the F10 announcement is the one place to learn an invented number.
- A **+** line also says why all towers share one wake word instead of each taking its airfield's
  name, since that is the first thing somebody would otherwise "improve", and how generated towers
  are recognised.
- Generated radios are added **unsaved**, so they can be reviewed before Save changes.
- Pressed again, the button **replaces** the earlier towers. A notice comes first: how many are
  deleted, how many are made, which ones the running mission does not have, and what is kept.
  *Replace the towers* does it, *Cancel* changes nothing; with no earlier towers there is no question.
- A second button removes the towers that look generated without making new ones. It names how many it found, refuses when the callsign suffix is empty
  (no fingerprint left worth trusting), and leaves hand-built radios alone.

### Announce the frequencies in game

The other half of that feature: the master switch (inside the section; its head shows *on*/*off* and
warns when DCS-gRPC is off), one switch each for the two halves (the durable
F10 marker per airfield, the transient on-screen message at startup) and how long that message
stays up. It says what each half is for, warns when DCS-gRPC is off — writing into a mission needs
it — and notes that the announcement runs after the SRS connection and off the startup path.

This card was added late: the four `AnnounceFrequencies*` settings were documented in three files
and editable only in `config.json`, while the tower card pointed at CH8 for them, where they had
never been.

### Greet a pilot who tunes in

A toggle, the sentence with its three placeholders, and the minimum seconds between two greetings
on one frequency.

It carries a warning card for the same reason the tower generator does — the warning is the
feature's most important documentation. SRS has no unicast, so the greeting is heard by everybody
on the frequency rather than by the pilot who caused it, which is why it ships switched off. The
card says what the throttles guarantee (once per client per frequency for the whole session; one
greeting for a flight of four checking in together) and when to switch it off again.

### Tower calls on takeoff and landing

A toggle and the two sentences — after takeoff (`{pilot}`, `{tower}`, `{handoff}`) and after landing
(`{pilot}`, `{tower}`); an empty one switches that call off. Like the greeting card it ships off and
carries a warning card, here saying which tower speaks (the one named after the airfield, else a
single airfield radio, never at a FARP or on a ship) and when it stays silent: AI traffic, a pilot
SRS does not show on the tower's frequency, a repeat within a minute, the other coalition.

If the radio list is empty, a notice explains that the bot falls back to the legacy single-radio
fields, editable in their own card below.

## CH5 — Speech

Everything about hearing and answering, as sections in the order a transmission goes through
them. Like the sections on CH4 they open on a click and say in their head what is set — the wake
word, the transcription engine and model, the rate limit, the reply voice — so the page reads as an
overview while they are closed. The search opens the one it lands in.

| Section | Holds |
|---|---|
| Wake word (Vosk) | Vosk model folder, global wake word and its variants, silence frames to end a recording, and the pre-roll kept from before the wake word. |
| Wake word accuracy | See below. |
| Fallback hotword | The energy-threshold settings, used only when no Vosk model is configured; its head says whether that is the case. |
| Which engine turns a transmission into text | Gemini by default; picking Whisper reveals the model path, the check button and the language, plus what changes with it: transcription stays on the machine and freely worded replies are off. Hidden entirely under Gemini rather than greyed out. Below it the Gemini fields: API key, primary and optional fallback model, retry count and delay. |
| Understanding requests | Three switches against misunderstandings: tell the transcriber which names to expect (`SpeechMissionHints`), ask back when a request was not clearly heard (`ConfirmUnclearRequests`, with the question, the reply to a no and the yes and no words), and read back what was understood (`ReadBackRequests`). See below. Then the standby acknowledgement: `AckEnabled` / `AckAfterSeconds` / `AckMessage`, with `{pilot}` and `{callsign}`. |
| Rate limit per pilot | Requests per pilot per sliding window, and what to say when somebody goes over. |
| The reply voice | The global TTS voice, with the same **List available voices** button as CH4, a *Listen* button for the voice in the field, clickable chips that write into the field (`let ExternalAudio pick` clears it), each with its own speaker button, the test sentence for every Listen button, the extra arguments for ExternalAudio with the Azure/Google credentials hint, a note that a per-radio voice overrides it, and the **Where do I get more voices?** block. |
| Piper voices | Download Piper and voices, where they live (shown, not a setting) and the pace, the catalogue with licences, and Listen / use / delete per downloaded voice. See below. |

**Understanding requests** is about the step after the wake word. The first switch hands the
transcriber the names in play — the bot's callsigns, the pilots on SRS, the mission's airfields —
and never a request phrase, which would turn mumbling into that request. The second makes the bot
ask "say again, did you request bogey dope?" instead of answering a request Gemini was not sure
of, and carry it out only on "affirm"; its fields are greyed out while it is off, and it does
nothing with Whisper, which gives no verdict. The third starts answers from mission data with the
request understood. Manual chapter 7, "When the bot is not sure", has the pilot's side.

A fourth switch, **Correct known spellings and near-miss callsigns** (`CorrectTranscripts`), fixes
the transcript before anything reads it: radio words spelled the transcriber's way, and words a
letter or two off a callsign on SRS. Request words are never changed. The operator's own
corrections live on CH7 and apply whether this is on or not.

The rate-limit card states its reasoning in the panel rather than in a tooltip: one pilot
repeating the wake word can use up the Gemini quota and hold the frequency at the same time, and
neither failure looks like the pilot who caused it.

**Wake word accuracy** holds the audio preparation (a low-pass anti-alias filter before the
48 kHz → 16 kHz reduction, or the old three-sample average for comparison), the second look at
missed calls, the optional automatic
gain for quiet pilots, and the switch that saves every transmission to `recordings\` — tagged by
whether the wake word fired. That tagging is what lets
`Darkstar.exe --test-hotword recordings --compare` grade a change instead of leaving it to
impressions (see [manual-en.md, chapter 12](manual-en.md#12-wake-word-accuracy)). The two
retention limits for that folder sit next to it.

## CH6 — Phrases

An editable table of trigger/response pairs (`phrases.json`), with:

- a header toggle for `RestrictToKnownPhrases`,
- the fallback response used when nothing matches, and
- `UnintelligibleReply` beside it, for the different case of a transmission that held nothing
  intelligible at all. Asking for a repeat is honest where the fallback would pretend the question
  had been understood.

A **Radio check** card below holds its own toggle, the trigger list and three replies: one for
when no mission data was consulted, one for when the caller was matched to a unit, and one for
when they were not.

It sits on this channel rather than CH8 because it is the same kind of thing as the table above
it, and because it works without DCS-gRPC. The card says so, and also that a `radio check` row in
the table takes priority over all of it.

## CH7 — Vocabulary

A chip editor for `vocabulary.json`: existing terms are removable chips, a text field (with an Add
button and Enter-to-add) appends new ones, deduplicated case-insensitively. The panel notes that
this list only affects transcription accuracy, not what the bot responds to — that is CH6.

Any term that is **also a trigger phrase** is drawn in red above a warning card. The two lists
must stay separate because speech recognition snaps anything that merely sounds like a vocabulary
term onto its exact spelling: a command phrase here turns an unclear transmission into that
command, and the bot answers it instead of asking for a repeat. The check is
`AppConfig.FindVocabularyTriggerConflicts`, and the bot logs the same warning at startup.

### Corrections

Below the vocabulary, the page edits `corrections.json`: one row per correction, **heard** →
**meant**, both editable, with ✕ to remove. **Meant** offers the standard wording of every call
as suggestions. A row that cannot apply (empty, fewer than three letters, heard = meant) is
marked *not applied*; one whose words become a request is marked *request: …*, because that is
the one kind of correction that changes what the bot does rather than how it spells.

**Heard, but not understood** lists `speech-review.json`: what the bot heard and could not answer,
commonest first, with how often and when last. The bot writes it while logging is on; the editor
reads it fresh on **Refresh**. **Correct it** copies a line into the form below the card — cut it
down to the wrong words, fill in what was meant, **Add correction**. Misses a correction already
covers drop off the list. **Clear the list** deletes the file; the bot starts a new one with the
next miss. Corrections are saved with everything else by **Save changes**.

## CH8 — DCS-gRPC

Five sidebar entries, one component:

| Entry | Holds |
|---|---|
| **Server & test** | The connection and the test button. |
| **Tactical replies** | Bogey dope, picture, threat check, alpha check, friendly positions, high value ground targets, the threat circle, and a test button. |
| **Airfield & taxi** | Runway in use, ATIS, divert and the taxi instructions, with their test button. |
| **F10, chat & wheel** | The ways in without the radio: the F10 menu, requests typed into the chat, and the radio wheel. |
| **Mission explorer** | The read-only query browser. |

The split is driven by `DcsGrpcPanel.SectionServer` / `SectionTactical` / `SectionAirfield` /
`SectionMenus` / `SectionExplorer`. The sidebar names a section by constant rather than by string,
and the test suite checks that the declared sections, the blocks rendering them and the sidebar
entries are the same five — a section named in one place and not the other fails silently
otherwise, as a blank page or as settings nothing can reach. An entry is marked *off* while its
master switch is: `DcsIntelEnabled`, `DcsAirfieldEnabled`, or both `F10MenuEnabled` and
`ChatBridgeEnabled`.

### Server & test

A toggle for `DcsGrpcEnabled`, the server address and optional API key (both disabled while the
toggle is off), the DCS installation folder for the taxi networks (empty = automatic; the hint
shows what `DcsInstall.Find` found and how, looked up once and again after the field changes),
and a **Test connection** button.

The test calls `DcsGrpcTester.TestConnectionAsync` against `MissionService.GetScenarioCurrentTime`
— which confirms both that a DCS-gRPC server is reachable and that it is receiving data from a
running mission. Everything else on this channel builds on that connection (see
[manual-en.md, chapter 8](manual-en.md#8-live-mission-data-via-dcs-grpc)).

### Tactical replies

What the bot answers from the running mission about the air picture ("bogey dope", "picture",
"threat check" — see
[configuration.md](configuration.md#tactical-replies-from-live-mission-data)). Under the master
switch the page is a column of sections that open on a click, each with what is set in its head:

- **Where the contacts come from** — the contact source (AWACS sensors with or without a god's-eye
  fallback, or mission data only) with a warning when the chosen mode leaves no usable source, the
  AWACS unit name, and the live air picture from DCS-gRPC's unit stream with how often moving
  aircraft are updated. Its head reads e.g. *mission data · live stream*.
- **How replies are worded** — range, group and timeout limits, magnetic bearings, helicopters,
  naming aircraft types, slow spoken numbers.
- **The calls and their phrases** — the trigger phrases grouped by call: bogey dope, picture and
  threat check with **bullseye** (a word added to a request, not one of its own); declare and spike
  with their replies; **alpha check** with its reply; and the replies for "nothing found" and "no data".
- **Check in, check out, say again** — their phrases and replies, and whether the bot's unprompted
  calls go only to pilots who checked in.
- **Threat circle**, **Friendly positions** and **High value ground targets**, each with its own
  switch as the first line and *on*/*off* in its head.

**Friendly positions** turns on "where is Springfield 2-1?": the master switch, the trigger
phrases, the three refusal replies (pilot not found, nobody named, caller's coalition unknown) and
whether the friendly's heading is included.

It leads with a warning card rather than a hint, because this is the one feature whose default
says something about the server rather than about convenience: it is off, only human players on
the caller's own side are ever reported, and a caller whose coalition cannot be determined is
refused outright.

**High value ground targets** turns on "high value target near waypoint three": the master switch,
the trigger phrases (and the ones that mean the whole route), the name prefixes that mark a target,
whether SAM sites count without one, extra SAM launchers for asset packs, the two search radii, the
coordinate format per aircraft type and the default, whether the coordinates also go on screen and
on the map for the asking flight, and the two refusal replies. It too leads with a warning card:
DCS-gRPC sees every unit, so only what the mission marks — and SAM sites, if allowed — is ever given
away. The test button below offers *near me* and *on my route* while it is on; a test puts no text
or mark in the game.

**Threat circle** configures the standing watch pilots can request by radio: radius defaults and
limits, sweep interval, expiry, how many circles may run at once, how many warnings one sweep may
transmit, the three calls after a warning — merged (with its range and the faster close-range
sweeps), faded (with how long a contact must be gone) and splash, each with its own switch — the
start and cancel phrases, and the four spoken replies (cancelled, nothing was
running, the caller's aircraft could not be found, too many circles active).

**Try it without flying** runs a real request against the running mission and shows the exact
sentence the bot would speak, plus where the data came from and which reference point was used. It
uses the values currently on screen, so settings can be tried before saving, and nothing is
transmitted on SRS. Entering a pilot's SRS name gives BRAA from that pilot's aircraft; leaving it
empty shows the bullseye variant.

### Airfield & taxi

Under the master switch and the note about `evalEnabled`, three sections that open on a click —
*Runway in use and ATIS*, *Divert*, *Taxi instructions*, *Airfield charts*, *Try taxi instructions* — and the test.

**Runway in use and ATIS**, with **Divert** (its phrases, how many airfields and the reply when none is in range): the trigger phrases, whether the altimeter is read
in hectopascals, inches or both, the two distances that let a pilot's own position decide the
airfield instead of its spoken name, the two fallback replies, and a **Show reply** test that
prints the sentence plus which airfield was used, the wind, and why that runway won.

> The panel states that runway headings need `evalEnabled = true` in `Saved Games\DCS\Config\dcs-grpc.lua`
> on the DCS machine — they come from `Airbase.getRunways()`, reachable only through `Eval`.
> Without it the weather still works and the runway is reported as unknown. Taxi networks are
> not in DCS-gRPC: they come from the DCS installation (the folder field under Server & test).

**Taxi instructions**, a section of its own on this page, answers *request taxi*, *taxi to parking* and *say again
taxi*: its switch, the three trigger lists (parking and say-again are checked first) and the three
replies for an aircraft in the air or away from a field, one that could not be found, and a repeat
with nothing on file. The **Show reply** test offers both taxi requests too; they need the pilot's
SRS name in the field, since the route starts where their aircraft stands. **Name the holding point**
switches the letters off.

**Airfield charts** holds what DCS-gRPC does not report: holding point letters and tower frequencies.
It is a file of its own, `airfield-charts.json`, and every change here is written at once rather than
with *Save changes*.

- The list shows the airfields of one map with their frequencies and letters; *edited* and *read in*
  mark what differs from the built-in data. **Edit** opens one in place of the list; *Back to the
  built-in chart* undoes your version.
- Positions are typed the way the F10 map shows them, or taken from an aircraft in the running
  mission. A position or frequency that cannot be right is refused with a line saying which.
- **Look for installed maps** finds the maps of the DCS on this PC (the folder set under Server & test, or the one
  it finds) and reads their taxiway signs, one map or all. Each map is saved when it is done, so *Cancel* keeps
  the ones before it; the list says how many holding points came out, or why none did.
- A damaged file is reported and never written over.

**Try taxi instructions** says what the tower would, without an aircraft. *Load the airfields* takes runways
and parking spots from the running mission and the taxi lines from this PC; then the airfield, *Requests taxi
from a stand* or *Has landed, taxi to parking*, and the runway. A click on a parking spot in the drawing moves
the start there. **Listen** speaks the sentence in the bot's voice. A letter changed under *Airfield charts*
counts with the next click, without loading again.

### F10, chat & wheel

The ways in that need no speech recognition, gathered on one page because they are the same calls
each time; the answers come from the tactical and airfield settings.

**The F10 menu** offers the same calls as a menu in the game, for the pilot the speech recognition
cannot understand: the master switch, the menu's name, whether the answer comes back over the
radio, on screen or both, how long the on-screen text stays up, and the cap and refresh interval.
Switched on with DCS-gRPC off, the card says so in amber rather than appearing to work.

The card spells out two things the fields cannot. First, that nothing is installed on any pilot's
machine — the whole feature rides the DCS-gRPC connection already there, and server owners
reasonably assume a menu means a mod. Second, that two calls stay spoken-only: asking where
another pilot is needs a name, and a threat circle is keyed by SRS name while a click identifies a
DCS group.

**Requests typed into the chat** sits right under it, the same calls once more, and the radio wheel rides on it: a
pilot types `@Overlord picture` into the DCS chat and gets the F10 answer. The card has the master
switch, the setup for the server hook, the folder the hook writes to — a path row with a folder
picker — and how old a request may be before it is dropped.

**Setting up the server hook** (`ChatBridgeSetup` in `Darkstar.Core`): **Search this PC for DCS
folders** looks into the Saved Games folder of every Windows profile it may read — this user's
asked from Windows, since it can be moved — and lists each DCS folder, recognised by DCS's own
files rather than by name, because a server started with `-w Anything` uses `Saved Games\Anything`.
The likeliest server comes first: a dedicated server's folder name, then DCS-gRPC's hook, then a
`serverSettings.lua`, then the most recent `dcs.log`.

Each row says whether the hook is there,
current or older, and which one `ChatBridgeFolder` points at. **install here** writes the hook
(embedded in `Darkstar.Core`, so the bot-only setup has it too) and sets `ChatBridgeFolder` and
`ChatBridgeEnabled` in the same step — the two halves that have to agree, and the ones that did not
when this was done by hand. Profiles Windows does not let the editor read are named, with the hint
to start it as administrator. The search runs on request only and sees only this PC. It says where the hook goes, warns in amber when DCS-gRPC is
off, and when the hook is not where the folder says it must be. That last check runs from the PC
the editor is on, which may not be the server, so the bot repeats it at startup.

### Mission data explorer

Shows exactly which data a running mission exposes through DCS-gRPC, as raw JSON — every field,
including empty and default values.

It is strictly **read-only**: only `Get*`, `Is*` and `Stream*` calls are made. Nothing that spawns
units, sends messages, sets flags, kicks players or pauses the mission is ever called, so it is
safe to use on a live server.

**Run snapshot** runs every query that needs no input in one go — mission name, file and
description, scenario and timer times, session ID, paused state, theatre, airbases, F10 marks,
groups, player units, static objects, connected players, server state, and the bullseye of both
coalitions — and combines them into one JSON document keyed by query ID. A failing call does not
abort the snapshot; its entry carries the error instead, typically the `Hook` calls, which need
DCS-gRPC's hook part running on the server.

**Single query** is a picker grouped by category, each showing the underlying RPC and a short
description. Only the inputs the selected query needs are shown:

| Category | Queries | Inputs |
|---|---|---|
| Mission | name, file, description, scenario start/current time, session ID, paused, trigger user flag | flag name (user flag only) |
| Time | model time, absolute time, time zero, real time | — |
| World | theatre, airbases/FARPs/carriers, F10 map marks | coalition (airbases) |
| Coalition | bullseye, groups, player-occupied units, static objects | coalition, category (groups) |
| Players & server | connected players, multiplayer?, is server?, ban list, ballistics count | — |
| Group & unit | units of a group, unit details, position, transform, descriptor, player in unit, radar status, detected targets | group or unit name |
| Environment | wind, wind with turbulence, temperature & pressure, magnetic declination | lat/lon/alt |
| Live streams | mission events, unit movements | listen duration, poll rate, category |

Four things make it usable rather than merely complete:

- **Name suggestions** — every `name` value found in any result is collected and offered as
  autocomplete in the unit and group fields, so you can drill down from *Groups* → *Units of a
  group* → *Unit details* without typing mission-editor names by hand.
- **Take position from unit** — for the environment queries: looks up that unit's position and
  fills in latitude, longitude and altitude.
- **Live streams** listen for a configurable number of seconds (max 120) or 500 messages,
  whichever comes first, and can be cancelled. Each message carries a `receivedAfterSeconds` mark.
- **Copy JSON** / **Save to file** — the latter writes `grpc-dumps/<timestamp>_<query>.json` in the
  config folder. Large results are truncated in the on-screen view only; what is copied or saved
  is always complete.

Built against the `RurouniJones.Dcs.Grpc` 0.7.1 bindings. A server running a newer DCS-gRPC still
answers these calls; RPCs added later appear once the package is updated.

## CH9 — Discord

A toggle for `DiscordEnabled` and the webhook URL, which stays greyed out while the toggle is off
— the integration is entirely opt-in.

The panel lists the five events that send a message:

| Event | |
|---|---|
| Started and connected | With the frequencies it monitors. |
| SRS connection lost / restored | Once per outage, not once per five-second retry. |
| Shutting down | |
| Start failed | With the reason. |
| Stopped unexpectedly | With the error. |

The last two are the ones that matter on a server nobody is watching: a bot that never came up is
otherwise indistinguishable from a quiet frequency.

## CH10 — Logging

- Toggles for `LoggingEnabled` and `DebugLogging`. The latter is off by default because per-packet
  logging is expensive — and an error dumps the last 200 verbose lines by itself, so turning it on
  is only needed to watch something live.
- The resolved log folder and its two retention limits (`LogRetentionDays` / `LogRetentionMaxMb`),
  with a note that the three newest files are never deleted; the one being written is among them.
- The file currently being shown, and a tail of its last 40 lines read straight from disk — so a
  bot running as a service can be watched without leaving the editor. A **Live** switch re-reads
  every two seconds, which is as fresh as it gets: the bot forces its log to disk about once a
  second.

**The file is picked by the timestamp in its name**, not by its modification time. That matters
more than it sounds. Windows does not update a file's size or modification time while a handle is
open on it, so the log being written looks older — and 0 bytes long — next to a finished one from
an earlier run. Sorting by modification time therefore showed the *previous* run's log until the
bot was stopped. See `LogFiles.PickNewest` in `Darkstar.Core`.

## Known build requirements

All already applied in this repo, but worth knowing if something breaks after an update:

- **The `Microsoft.NET.Sdk.Razor` SDK**, not the plain `Microsoft.NET.Sdk`. Otherwise `.razor`
  files are not compiled at all, which surfaces as missing-type errors for
  `BlazorWebView`/`RootComponent` at runtime.
- **`Microsoft.AspNetCore.Components.WebView.Wpf` version `8.0.100`** (not `8.0.10`, which does not
  exist), and no pinned `Microsoft.Web.WebView2` version — let it resolve transitively to avoid a
  mismatch.
- **An explicit `@namespace` directive** as the first line of every `.razor` file (`Darkstar.Gui`
  for root components, `Darkstar.Gui.Pages` for panels). A documented workaround for a Blazor
  Hybrid + WPF namespace-derivation bug ([dotnet/maui#5861](https://github.com/dotnet/maui/issues/5861))
  that otherwise produces "Cannot find the type 'local:Main'".
- **WPF files in the GUI project folder** (`App.xaml(.cs)`, `MainWindow.xaml(.cs)`), not in the
  bot's console-app folder, which has no WPF support.

See [contributing.md](contributing.md) for the general dev-environment setup.
