# Configuration reference

*Looking for a step-by-step guide instead of a field reference? See the full manual: **[manual-en.md](manual-en.md)** (English) / **[manual-de.md](manual-de.md)** (Deutsch).*

D.A.R.K.S.T.A.R. reads its settings from three JSON files next to the executable, all of which are created automatically with sensible defaults on first run if missing:

- **`config.json`** — connection, radios, speech, and behavior settings (this document's main focus)
- **`phrases.json`** — fixed question/answer pairs
- **`vocabulary.json`** — transcription hint words

One more file belongs to the project but not to the bot: **`wheel.json`**, the radio wheel's settings on each **pilot's** PC — see [the end of this document](#wheeljson-the-radio-wheel-on-the-pilots-pc).

All three are validated on load (out-of-range or missing values produce a `WARNING` in the log, but never block startup) and are always backed up to a `Backup/` subfolder before any automatic edit. When new fields are added in an update, existing files are merged with the new defaults automatically — your existing values are never overwritten, and you'll see a log line listing what was added.

The GUI editor (`Darkstar.Gui`) provides a graphical front-end for all of this and is generally the easier way to change these files.

## `config.json`

### Logging

| Field | Default | Description |
|---|---|---|
| `LoggingEnabled` | `true` | Master kill switch. When `false`, nothing is logged at all (console or file) — saves I/O in performance-critical deployments. |
| `DebugLogging` | `false` | Records verbose/raw messages (every UDP packet, raw TCP JSON, volume readings) to the console **and** the log file. Off, they are not written — the UDP path alone produced about 123 MB of string garbage per hour per talking pilot and wrote the same again to disk, for output nobody was reading. Nothing is lost when it matters: the last 200 verbose lines are kept in memory and written to the log file automatically whenever an error is logged, so a failure always arrives with its run-up. |
| `LogRetentionDays` | `30` | Log files older than this are deleted. `0` disables the age rule. |
| `LogRetentionMaxMb` | `200` | `logs\` is trimmed oldest-first until it fits. `0` disables the size rule. The three newest files are never deleted, so the log being written to cannot be removed by a budget that is too small. |

Both folders are pruned at startup and once an hour, by age first and then by size; `FileRetention.Decide` is a pure function of the file list so the arithmetic is tested with numbers rather than by filling a disk. Only `*.wav` in `recordings\` and `*.log` in `logs\` are ever considered — `Backup\` and `grpc-dumps\` exist precisely because you might want them later, and are left alone.

### Discord notifications (optional)

| Field | Default | Description |
|---|---|---|
| `DiscordEnabled` | `false` | Master switch. Notifications are entirely opt-in — nothing is sent unless this is `true`. |
| `DiscordWebhookUrl` | `""` | Webhook URL. Five events are posted: start (with the monitored frequencies), shutdown, a failed start with its reason, an unexpected stop with its error, and SRS connection loss/recovery — the outage once per outage, not once per five-second retry. Only used when `DiscordEnabled` is `true`. Create one in Discord under a channel's *Settings → Integrations → Webhooks → New Webhook*. |

### SRS connection

| Field | Default | Description |
|---|---|---|
| `SrsHost` | `"127.0.0.1"` | SRS server hostname/IP. |
| `SrsPort` | `5002` | SRS server TCP/UDP port. |
| `ClientName` | `"DARKSTAR"` | Name the bot registers as in the SRS client list. |
| `ExternalAwacsPassword` | `""` | Only needed if the server requires `EXTERNAL_AWACS_MODE` with a password. |

### Radios

| Field | Default | Description |
|---|---|---|
| `FrequencyHz` | `251000000` | Legacy single-radio frequency in Hz (251.000 MHz). Only used if `Radios` is empty. |
| `Modulation` | `"AM"` | Legacy single-radio modulation (`"AM"` or `"FM"`). Only used if `Radios` is empty. |
| `Radios` | `[]` | List of radios to monitor simultaneously. Each entry: `FrequencyHz`, `Modulation`, optional `Keyword`, optional `Callsign`, optional `Voice`. Takes priority over the legacy fields above once it has entries. |
| `Radios[].Voice` | `""` | TTS voice for this radio's replies. Empty falls back to `TowerVoiceName` on a tower, else to the global `VoiceName`. |

Each radio gets its own listener and reply channel — activity on one frequency never affects another, and on one frequency each pilot is heard and recorded on their own (`RadioListener`), up to four at once. `Keyword`, `Callsign` and `Voice` per radio are optional; when left empty, a radio falls back to the global `VoskKeyword`/`BotCallsign`/`VoiceName` below, a tower first to `TowerKeyword`/`TowerVoiceName` (`RadioIdentity`, the one place that decides it). This lets you run, for example, an AWACS frequency answering to "Overlord" and a tanker frequency answering to "Texaco" at the same time, in two different voices:

```json
"Radios": [
  { "FrequencyHz": 251000000, "Modulation": "AM", "Keyword": "Overlord", "Callsign": "Overlord", "Voice": "Microsoft Hazel Desktop" },
  { "FrequencyHz": 127500000, "Modulation": "AM", "Keyword": "Texaco",   "Callsign": "Texaco",   "Voice": "Microsoft David Desktop" }
]
```

The voice is resolved once at startup and travels with the radio that answers, so it applies to tactical replies, ATIS, the standby acknowledgement and fixed phrases alike. The startup log names each radio's voice, which is the only warning you get: a name this machine doesn't have fails silently, with no audio and no error on the radio.

### One tower per airfield, and announcing the frequencies

| Field | Default | Description |
|---|---|---|
| `TowerPlanFrequencies` | `"VHF"` | `VHF` or `UHF`: the airfield's own tower frequency in DCS, from the airfield charts (`AirfieldChartBook`). `Invented`: numbered from the base. Where that one is taken or missing, the airfield's own in the other band is next, then an invented one. |
| `TowerPlanBaseMHz` | `133.000` | Lowest invented frequency. |
| `TowerPlanStepMHz` | `0.500` | Spacing between invented frequencies. |
| `TowerPlanModulation` | `"AM"` | Modulation for invented frequencies; the airfields' own are AM. |
| `TowerPlanCallsignSuffix` | `"Tower"` | Appended to the airfield name. Empty uses the bare name. |
| `AnnounceFrequenciesEnabled` | `true` | Write the frequencies into the running mission at startup. |
| `AnnounceFrequenciesMarkers` | `true` | One F10 map marker per airfield. |
| `AnnounceFrequenciesMessage` | `true` | One on-screen message at startup. |
| `AnnounceFrequenciesMessageSeconds` | `20` | Display time for that message. |

`TowerPlan` in `Darkstar.Core` turns the running mission's airfield list into one `RadioConfig` per airfield; the GUI's CH4 button applies it. Two constraints shape the whole design, and both are limits rather than preferences:

- **DCS-gRPC does not expose an airfield's radio frequency.** The `Airbase` message carries a name, a callsign, a coalition and a position — nothing else, and those frequencies never reach the scripting environment. So the plan *assigns* frequencies from a base and a step. The bot transmits over SRS rather than DCS's own ATIS, so it needs its own plan anyway — but the numbers then exist nowhere a pilot can look, which is why `AnnounceFrequenciesEnabled` defaults to on rather than off like the other features that reach into a mission.
- **The generated towers share one wake word** (`TowerKeyword`). An airfield name as a wake word puts the pronunciation problem that position-based resolution was built to avoid back on the critical path, where a miss means no reaction at all. The frequency identifies the airfield; `ToRadios` therefore leaves `Keyword` empty, and the tests assert that it stays empty.

The plan is deterministic: airfields are sorted by the name DCS uses, so regenerating assigns the same frequency to the same airfield — pilots write these down. Frequencies already configured by hand are treated as taken and skipped, because two radios on one frequency means the second silently replaces the first (sessions are keyed by frequency). `TowerPlan.MaxTowers` (200) is a safety net above every map DCS has; the SRS server keeps a client's radio list at the length it was sent, and the 11 radios in its source are the player client's. An invented frequency that leaves the VHF band goes on at 225.000 MHz.

Generating again goes through `TowerPlan.Replace`: it leaves the earlier towers out before planning, so their frequencies do not count as taken, and returns the complete new list with what is removed — changing nothing itself, so the editor can ask first. A plan without towers removes nothing. `Voice` and `AnswerWithoutWakeWord` are carried over by callsign. `TowerPlan.GeneratedRadios` recognises them by the whole fingerprint — callsign suffix, airfield-only role, no own wake word — rather than by any single trait, and returns nothing at all when the suffix is empty, because at that point a generated tower cannot be told from a hand-built one and deleting configuration on a hunch is worse than making somebody do it by hand.

`FrequencyAnnouncer` writes the markers through `TriggerService.MarkToCoalition` and the message through `OutText`. Marker ids are **deterministic** (`MarkerIdBase + index`) rather than allocated, and the whole range is removed before writing: a restarted bot replaces its markers instead of stacking a second set, and a smaller mission leaves no orphans. Markers are read-only and go to the bot's own coalition. Any failure is logged as `[Announce]` and changes nothing else — the announcement runs off the startup path on purpose, since an F10 marker is not worth delaying the first transmission for.

### Greeting a pilot who tunes in

| Field | Default | Description |
|---|---|---|
| `TuneInGreetingEnabled` | `false` | Say hello when a pilot tunes onto one of the bot's frequencies. |
| `TuneInGreetingText` | `"{pilot}, {callsign}. {tactical} Say {wakeword} to be heard."` | What to say. `{pilot}` the caller, `{callsign}` the channel they reached, `{tactical}` the radios that answer tactical requests, `{wakeword}` the wake word of that channel ("my callsign" when it is the callsign). The default text of older versions is read as the new one. |
| `TuneInGreetingGapSeconds` | `90` | Minimum seconds between greetings on the same frequency. Clamped to 5 at startup. |
| `TowerCallsEnabled` | `false` | The tower speaks up by itself after a takeoff and after a landing. Needs `DcsGrpcEnabled` and a radio answering airfield requests. See [Tower calls](#tower-calls-on-takeoff-and-landing) below. |
| `TowerDepartureText` | `"{pilot}, {tower}, airborne. {handoff} Good day."` | Said after takeoff. `{pilot}` the pilot, `{tower}` the tower's callsign, `{handoff}` "Contact Overlord on two five one decimal zero." when exactly one radio answers tactical requests, empty otherwise. Empty text = no departure calls. |
| `TowerArrivalText` | `"{pilot}, {tower}, welcome back. Vacate the runway when able, taxi to parking."` | Said 8 seconds after landing, unless the pilot is airborne again (touch-and-go). Empty text = no welcome. |

The data this runs on was already arriving and being thrown away: every SRS client reports its radios in the sync and in each radio update, so the bot knows which frequencies somebody has tuned without asking DCS anything. A player's tuned frequency is client-side and is exposed nowhere in the DCS scripting environment or in DCS-gRPC — SRS is the only place it exists.

Everything about this feature is a brake, and the reason is one protocol fact: **SRS has no unicast.** A greeting goes to everybody on the frequency, not to the pilot who caused it. So:

- each client is greeted **once per frequency for the whole session** — a pilot flipping back and forth between two presets causes one greeting, not one per flip;
- `TuneInGreetingGapSeconds` suppresses greetings on a frequency that has just had one, so a flight of four checking in together hears one;
- a client that was already greeted is refused **before** the gap is consulted, so a repeat tune-in cannot push the gap out for the next pilot to arrive;
- the greeting is transmitted through the same path as a reply, so it queues behind whatever that radio is already saying instead of talking over it;
- the bot's own client is filtered out of the list before any of this, and only a *changed* set of frequencies counts as an arrival — SRS sends radio updates for volume and encryption too;
- a radio slot whose modulation says DISABLED is ignored, along with the 1 Hz placeholder frequency that comes with it, so a radio the pilot has not powered up is not a tuning.

`{tactical}` never names the channel the pilot is already listening on, and the greeting is skipped for the opposing coalition exactly like a request would be (`RestrictToOwnCoalition`). Clients are forgotten when they disconnect, so a session that runs for weeks does not grow forever. Everything is logged as `[Greeting]`, including a running count.

It defaults to **off** because an unprompted transmission to everybody on a frequency is the kind of help that costs somebody else their BRAA call. Switch it on while the generated tower frequencies are new to your pilots; switch it off once they know them.

### Tower calls on takeoff and landing

The takeoff and land events come from DCS-gRPC's `MissionService.StreamEvents`, in a subscription of their own. What decides a call (`TowerCalls` in Core):

- **The tower:** a radio answering airfield requests whose callsign is the airfield's, compared the way `TowerPlan.CallsignFor` builds it with `TowerPlanCallsignSuffix` ("Senaki-Kolkhi" → `Senaki Tower`). Failing that, the only airfield radio — but only at an airdrome, never at a FARP or on a ship. Several and none named: none.
- **The pilot:** a human (the unit has a player name), of the bot's coalition when `RestrictToOwnCoalition` is on, and **tuned to that tower's frequency in SRS** — matched by name, either half of `CALLSIGN | handle` (`PlayerNameCallsignSeparator`) enough. Not found = silent.
- **Timing:** the welcome waits 8 seconds and is dropped if the pilot took off again; a takeoff within 90 seconds of a landing is a touch-and-go and not called; the same call to the same pilot within 60 seconds is a duplicate.

Off by default for the same reason as the greeting.

### Bot identity & callsign parsing

| Field | Default | Description |
|---|---|---|
| `BotCallsign` | `"Overlord"` | Callsign the bot uses to identify itself in replies (global default; overridable per radio, see above). |
| `Radios[].AnswerTacticalRequests` | `null` | Whether this radio answers bogey dope, picture, threat check and the threat circle. `null` follows `DcsIntelEnabled`; `true`/`false` decide for this radio alone. The global switch stays the master — a radio can narrow what the bot does, never widen it. |
| `Radios[].AnswerAirfieldRequests` | `null` | The same for "runway in use" and ATIS, against `DcsAirfieldEnabled`. Setting one radio to airfield-only and another to tactical-only is how you get a separate tower frequency. |
| `PlayerNameCallsignSeparator` | `"\|"` | Separator used to parse a pilot's callsign out of their SRS player name. With the default `"\|"`, a player named `Enfield 1-1 | maverick` is addressed as `Enfield 1-1` — everything after the separator (typically the player's real name/handle) is ignored. If the separator isn't found, `/`, `\`, `:`, `;` and `~` are tried as well, and failing that the full name is used. `-` is never treated as a separator, since it belongs to flight numbers like `1-1`. Squadron tags in brackets (`[ISAF] Mobius 1`, `Mobius 1 (VF-1)`) are stripped, so the bot doesn't read them out. |

### Coalition security

| Field | Default | Description |
|---|---|---|
| `Coalition` | `2` | The bot's own coalition: `0` = Spectator, `1` = Red, `2` = Blue. |
| `RestrictToOwnCoalition` | `false` | When `true`, requests from the opposing coalition (looked up from the SRS client list) are ignored entirely — no reply is sent at all, matching realistic radio security. Requests from an unknown/spectator coalition are still answered normally. |

### Known-phrase restriction

| Field | Default | Description |
|---|---|---|
| `RestrictToKnownPhrases` | `true` | When `true`, the bot **only** answers phrases defined as triggers in `phrases.json`; everything else gets `FallbackResponse`. When `false`, unmatched input falls through to a freely generated Gemini reply instead. |
| `FallbackResponse` | `"Sorry, cannot answer that for you."` | Fixed reply used when `RestrictToKnownPhrases` is active and nothing in `phrases.json` matches. |

### Radio check

Answered on **every** radio, before the per-radio role gating and before both classifiers — a tower, an AWACS and a tanker all answer a radio check, and it needs no mission data at all, which is the whole point when you are trying to find out whether anything works. A `radio check` entry in `phrases.json` still wins, so an upgrade never changes wording somebody chose themselves; the default `phrases.json` no longer creates that entry.

| Field | Default | Description |
|---|---|---|
| `RadioCheckEnabled` | `true` | Master switch. |
| `RadioCheckTriggers` | `["radio check", "comm check", "how do you read", "how do you hear me"]` | Matched on word boundaries, like every other trigger list. |
| `RadioCheckReply` | `"Loud and clear."` | No mission data consulted — nothing is claimed about radar. |
| `RadioCheckReplyWithContact` | `"Loud and clear, contact."` | The caller's SRS name was matched to a unit in the mission. |
| `RadioCheckReplyNoContact` | `"Loud and clear, but no radar contact on you."` | It was not — which is the failure that otherwise silently turns every BRAA call into a bullseye call. |

A failed or slow lookup answers with `RadioCheckReply`, never `RadioCheckReplyNoContact`: a pilot whose radio works should not be told the bot cannot see them because DCS-gRPC happened to time out. The lookup is one unit query — no contacts, no declination — so the reply is not delayed by the sensor side of the mission being slow.

### Hotword detection

| Field | Default | Description |
|---|---|---|
| `VoskModelPath` | `""` | Path to an unpacked [Vosk model](https://alphacephei.com/vosk/models) folder. This is the primary (and effectively only supported) wake-word engine. |
| `VoskKeyword` | `"computer"` | Global default keyword the text of each transmission is checked against. Overridable per radio via `Radios[].Keyword`. |
| `VoskKeywordVariants` | `[]` | Further spellings that also count as the wake word. The hotword runs through a small English model, and on a server where most pilots are not native English speakers "Overlord" arrives as `oberlord` or `overload`, so the bot stays silent. Listing what the model really produces fixes that without touching the model; near misses are named in the log (`[Hotword]`). Spacing needs no entry: `over lord` is always accepted. |
| `TowerKeyword` | `"ATC"` | Wake word of every tower without a `Keyword` of its own; replaces `VoskKeyword` there. A tower is a radio with `AnswerAirfieldRequests: true` and `AnswerTacticalRequests: false` (`RadioIdentity.IsTower`) — both set, so a radio on the defaults never changes its wake word with a global switch. Empty = `VoskKeyword`. |
| `TowerKeywordVariants` | `[]` | The variants of that word. Abbreviations in capitals (2–4 letters) also accept their letters, and `ATC` the sound-alikes `eighty c`/`see`/`sea` (`HotwordVariants.SpokenAs`). |
| `Radios[].KeywordVariants` | `[]` | The same, per radio. **Variants follow the word, not the radio:** a radio using the global wake word inherits the global variants, while a radio with its own `Keyword` starts from an empty list — otherwise a tanker on "Texaco" would quietly begin answering to a variant configured for the AWACS. |
| `Radios[].AnswerWithoutWakeWord` | `false` | The transmit key is enough on this radio: a transmission without the wake word is transcribed too, and answered when the transcript holds a request the radio serves, a fixed phrase or the callsign (`KeyedRequest`); otherwise the bot stays silent. For a frequency of the bot's own — with Gemini, every transmission on it goes to Google and counts against the quota. |
| `HotwordAudioFilter` | `"LowPass"` | How 48 kHz radio audio is reduced to the 16 kHz Vosk wants. `LowPass` filters before discarding samples, so content above 8 kHz cannot fold down into the speech range and be misheard (measured: fold-over 60–79 dB down, against 5–22 dB for the old path). `"Average"` is that old path, kept only for comparing the two on the same recordings. See [manual-en.md, chapter 12](manual-en.md#12-wake-word-accuracy). |
| `HotwordAutoGain` | `false` | Amplifies quiet pilots before the wake word is looked for. Off by default: automatic gain also lifts background noise, and lifted noise is what produces wake words nobody said. Never affects the audio that is transcribed or saved. |
| `HotwordSecondLook` | `true` | Goes over a transmission without the wake word again: near misses (`overload`), and with a small Vosk model a recogniser that may only choose between the wake word and *something else* (`HotwordSecondLook`). A find is transcribed and answered only if the transcript confirms it (`KeyedRequest`), so the price is a transcription now and then, not wrong answers. |
| `SaveRecordings` | `false` | Writes every transmission to `recordings\` as a WAV, tagged `_hit_` or `_missed_`, so accuracy can be measured with `Darkstar.exe --test-hotword recordings --compare`. A miss holds the whole transmission, up to 20 seconds. Roughly 100 KB per second of speech, pruned by the two fields below. |
| `RecordingRetentionDays` | `7` | Recordings older than this are deleted. `0` disables the age rule. |
| `RecordingRetentionMaxMb` | `500` | `recordings\` is trimmed oldest-first until it fits. `0` disables the size rule. |
| `HotwordEnergyThreshold` | `2000` | Volume threshold (0–32767) for the placeholder energy-based detector, only used as a last-resort fallback if `VoskModelPath` is left empty. Does not recognize actual words. |
| `HotwordConsecutiveFramesNeeded` | `5` | Consecutive "loud" 20ms frames needed before the placeholder detector fires. Only relevant to the fallback above. |
| `SilenceFramesToStopRecording` | `50` | Consecutive "silent" 20ms frames (1 second at the default) after the hotword that end the recording. |
| `PreRollSeconds` | `2.0` | Seconds of audio always buffered before a hotword match and prepended to the recording, so the start of the actual message isn't cut off while detection is still triggering. |

Every accepted variant also raises the false-trigger rate, so the list is meant to be measured rather than guessed. `Darkstar.exe --test-hotword recordings --suggest-variants` reads the transcripts the model produced on the recordings that were supposed to trigger and didn't, proposes the candidates within an edit distance of the wake word (measured with spaces removed), and flags any candidate that also appears on `_silence_` recordings instead of recommending it. `HotwordVariants` in `Darkstar.Core` holds both the resolution rule and the suggestion logic, both as pure functions so the arithmetic is tested rather than trusted.

Wake words and trigger phrases must **never** go into `vocabulary.json` — that list makes the transcriber snap anything that merely sounds like an entry onto its exact spelling, turning unintelligible audio into a command nobody gave. Pronunciation variants belong here.

### Speech-to-text & reply generation (Google Gemini)

| Field | Default | Description |
|---|---|---|
| `GeminiApiKey` | `""` | API key from [Google AI Studio](https://aistudio.google.com/apikey). Required — without it, transcription and reply generation do nothing. |
| `GeminiModel` | `"gemini-3.5-flash-lite"` | Model used for the combined transcription + reply call. Flash-Lite variants generally have a higher free-tier daily quota than the larger Flash models. |
| `GeminiFallbackModel` | `""` | Optional second model tried if `GeminiModel` keeps failing after all retries (e.g. quota exhausted). Leave empty to disable. |
| `GeminiMaxRetries` | `2` | Retry attempts per model after a transient error (429/500/502/503/504) before giving up. |
| `GeminiRetryDelayMs` | `1000` | Delay in milliseconds between retry attempts. |

### Transcribing locally instead (Whisper)

| Field | Default | Description |
|---|---|---|
| `SpeechEngine` | `"Gemini"` | `"Gemini"` sends the audio to Google and gets the transcript and a reply back in one call. `"Whisper"` transcribes on this machine instead. |
| `WhisperModelPath` | `""` | The ggml model file, e.g. `models\ggml-small.en.bin`. A folder holding exactly one `ggml-*.bin` is accepted and resolved to that file. |
| `WhisperLanguage` | `"en"` | ISO code, or `auto`. English by default because radio phraseology is English whatever the crew speaks — saying so is what stops a German-accented call coming back as German. |

> **A bad model stops the bot rather than reverting to Gemini.** Somebody who chose Whisper did so to avoid an API key, the traffic, or the internet, and silently using the other engine defeats all three. The startup check names the file and what to do; fix `WhisperModelPath` or set `SpeechEngine` back to `Gemini`.

**Whisper only transcribes.** Gemini does transcription and the freely generated reply in one call; Whisper does the first half. Everything above the last rung of the reply chain — the radio check, the mission-data calls, the airfield calls, the handoff, `phrases.json` — needs only the transcript and is unaffected. The freely generated answer is the one thing that needs a language model, and with Whisper selected it becomes `FallbackResponse`. On a server running the tactical replies that is very little; on one that relies on free answers, it is the feature.

**Where the models come from.** The *script* is on GitHub, the *models* are not: [`models\download-ggml-model.cmd`](https://github.com/ggml-org/whisper.cpp/blob/master/models/download-ggml-model.cmd) in the whisper.cpp repository downloads them from [Hugging Face](https://huggingface.co/ggerganov/whisper.cpp). Either route works — the script just saves you picking the right file name.

| Model | Disk | Memory while running |
|---|---|---|
| `tiny.en` | 75 MB | ~390 MB |
| `base.en` | 142 MB | ~500 MB |
| `small.en` | 466 MB | ~1.0 GB |
| `medium.en` | 1.5 GB | ~2.6 GB |

**What the check looks at**, because the failure that actually happens is not a missing file but a half-finished one: the size (anything under 20 MB cannot be a Whisper model) and the first four bytes, which must be the ggml marker. A download interrupted by a dropped connection, or an HTML error page saved under a `.bin` name, both pass a "does the file exist" test and are both caught here — with a message naming the file, rather than `invalid model data (bad magic)` from inside a native library.

> **Check the machine before you plan on this.** The Whisper runtime needs **Windows 11 or Server 2022** and a CPU with AVX2. A DCS server on Server 2019 or Windows 10 cannot run it. It also needs the Visual C++ Redistributable, which the installer already puts there for Vosk.

Vosk keeps doing the wake word under either engine. That runs on every 20 ms frame of every transmission, which is not what either of these is for.

### Understanding requests: hints, asking back, read-back

| Field | Default | Description |
|---|---|---|
| `SpeechMissionHints` | `true` | With every transmission, tells the transcriber which names it is likely to hear: the bot's own callsign and each radio's, the callsigns of everybody on SRS (squadron tags removed, the speaker first), the contents of `vocabulary.json` and — with `DcsAirfieldEnabled` — the airfields of the running mission, refreshed every ten minutes. At most 60 names. Names taken from the mission that are or contain a request phrase are left out. Gemini gets them in its instruction, Whisper as its initial prompt (at most 600 characters). Off: `vocabulary.json` alone, as before. |
| `ConfirmUnclearRequests` | `true` | Gemini only. Gemini answers with the transcript, whether every word was clearly audible (`certain`), the request it thinks was meant (`call`) and the transmission in standard wording (`meant`). If the transcript triggers a request this radio answers from mission data but `certain` is false — or triggers none while `meant` does — nothing is carried out: the bot asks `ConfirmUnclearReply` and waits 30 seconds for the same pilot on the same radio to answer. A yes carries out the request (the transcript, or `meant`); a no gets `ConfirmDisregardReply`; "say again" repeats the question and keeps it open; anything else drops it. Radio checks, say again, check in/out and fixed phrases are never asked about. Without a verdict from the model (an older model ignoring the schema), the bot behaves as before. |
| `ConfirmUnclearReply` | `"Say again, did you request {call}?"` | The question. `{call}` = the request in words ("bogey dope", "the ATIS", "a threat circle"). A text without the placeholder gets the name appended. |
| `ConfirmAffirmTriggers` | `["affirm", "affirmative", "correct", "that's correct", "yes"]` | Whole words that answer yes. The pilot still says the wake word first. A word that is also a request phrase is warned about at startup — it would be taken as that request. |
| `ConfirmNegativeTriggers` | `["negative", "disregard", "no"]` | Whole words that answer no. A transmission with both a yes and a no word is no answer. |
| `ConfirmDisregardReply` | `"Copy, disregard."` | The reply to a no. |
| `CorrectTranscripts` | `true` | Corrects the transcript before anything reads it, in three steps: a fixed table of the ways transcribers spell radio words ("bogie dope", "bulls eye", "A T I S" — only ever another spelling of the same word); `corrections.json` (always, whatever this says); and words within one letter (two for names of eight letters or more) of the word part of a callsign on SRS or of the bot's own, with the same first letter or the same Soundex code, if exactly one callsign is that close. Request words, the yes/no answers and phrase triggers are never changed, callsign words under five letters are never a target, and two words may be one name ("dark star" → "Darkstar"). Every change is logged under `[Correct]`. |
| `ReadBackRequests` | `true` | Answers from mission data start with the request that was understood — "Bogey dope. Bogey, BRAA …", "Runway in use. Negative, no airfield data …". Left out where the answer starts with it already ("Alpha check, …") and for the threat circle and friendly positions, whose answers name themselves. Voice requests only; the F10 menu, the chat and the radio wheel read the request back already. |

The Gemini call for transcription runs at temperature 0 and with a response schema, so the same recording comes back the same way and the answer is always the JSON the bot expects.

### Reply audio

| Field | Default | Description |
|---|---|---|
| `ExternalAudioExePath` | `C:\Program Files\DCS-SimpleRadio-Standalone\ExternalAudio\DCS-SR-ExternalAudio.exe` | Path to the SRS tool used to transmit replies — it lives in the `ExternalAudio` folder of your SRS installation. The installer detects the real location and writes it here; **Detect SRS installation** on CH1 does the same at any time, and startup validation names the path it found when the configured one is missing. List available TTS voices with `DCS-SR-ExternalAudio.exe --help`. |
| `VoiceName` | `""` | TTS voice for any radio that doesn't set its own, e.g. `"Microsoft David Desktop"`. Empty means no `--voice` flag is passed at all, so ExternalAudio picks. A name starting with `piper:` (e.g. `piper:en_US-joe-medium`) is spoken by Piper instead and sent as a file (`--file`) — see [Piper's folder](#pipers-folder) below. |
| `TowerVoiceName` | `""` | The voice of every tower without a `Voice` of its own. Empty = `VoiceName`. |
| `PiperLengthScale` | `0.9` | Piper's `--length_scale`: 1 = the voice's own pace, smaller = faster. Clamped to 0.5–1.5. |
| `ExternalAudioExtraArgs` | `""` | Extra command-line arguments appended to every transmission, for options this bot doesn't set itself. Whether your SRS build has a speaking-rate flag (and what it's called) depends on its version — check `DCS-SR-ExternalAudio.exe --help`, then put it here, e.g. `--speed=-1`. A wrong flag surfaces as an `[ExternalAudio]` error in the log. |

### Piper's folder

Not a setting: Piper always lives in `piper\` inside the bot's folder — the folder `config.json` is in, beside `logs\`, `recordings\` and `models\` — so everything of the bot on a server is in one place, and the service account reaches it.

```
<bot folder>\piper\
    piper.exe, its DLLs, espeak-ng-data\     from the CH5 "Download Piper" button
    voices\<name>.onnx + <name>.onnx.json    one pair per voice, CH5 "Download"
    temp\                                    WAV and Ogg files of the moment; older than an hour = removed at startup
```

The installer creates the empty folder with the bot folder's own permissions (no extra rights: `piper.exe` runs as the service) and removes it with everything in it on uninstall.

**Which voices exist** is not a question about Windows but about ExternalAudio: it speaks through SAPI5, and the modern "natural" Windows 11 voices (Aria, Guy, Ryan…) are OneCore voices that SAPI5 usually cannot see. The authoritative list is what the tool itself prints, which `TtsVoices` in `Darkstar.Core` reads for the **List available voices** button on CH4 and CH5. Note that the tool prints that list from its *argument-error* handler rather than from a dedicated switch, so it is obtained by calling it with `--help` — a non-zero exit code and a page of usage text are therefore the normal, expected case there.

**Azure and Google voices** work today through `ExternalAudioExtraArgs` — `--azureCredentials="KEY;region"` or `--googleCredentials="path\to.json"` — with the provider's own voice name in `VoiceName` or per radio (e.g. `en-US-AndrewNeural`, `en-US-Wavenet-D`). They sound far better than anything installed locally, cost money per character, and never appear in the button's list, which asks this machine. `--gender=male` and `--culture=en-GB` are the alternative when you'd rather request a kind of voice than a specific one — safer on machines whose voice list you don't know.

### "Standby" acknowledgement for slow replies

Transcription plus reply generation can take a few seconds. To keep the pilot from wondering whether the bot heard them at all, the bot can send a short acknowledgement first and follow up with the real reply once it's ready.

| Field | Default | Description |
|---|---|---|
| `AckEnabled` | `false` | Master switch. Off by default — it costs one extra transmission per slow request, which briefly occupies the frequency. |
| `AckAfterSeconds` | `4.0` | How long the bot may stay silent, measured **from the moment the wake word was detected**. If the real reply is ready sooner, no acknowledgement is sent at all. If the pilot is still transmitting when the time is up, the acknowledgement goes out right after their transmission ends — the bot never talks over them. |
| `AckMessage` | `"{pilot}, this is {callsign}, message received, standby."` | Text to speak. `{pilot}` = the requesting pilot's callsign (parsed from their SRS player name via `PlayerNameCallsignSeparator`), `{callsign}` = the replying radio's own callsign. If the pilot's name is unknown, `"{pilot}, "` is dropped automatically. |

### Rate limit per pilot

| Field | Default | Description |
|---|---|---|
| `RateLimitMaxRequests` | `6` | Requests one pilot may make inside the window. `0` or less disables the limit. |
| `RateLimitWindowSeconds` | `120` | Length of the sliding window. |
| `RateLimitReply` | `"{pilot}, standby, working other traffic."` | Spoken once per limited stretch. `{pilot}` and `{seconds}` are substituted; the wait is rounded up, since being refused again at 4.6 seconds after being told "5" reads as a broken bot. |

`RateLimiter` in `Darkstar.Core`, checked in `BotService` after the coalition check and **before** the Gemini call — the coalition check refuses more cheaply still, and the Gemini call is what the limit exists to protect, along with the frequency the reply would occupy.

Three properties are worth knowing because each one is a failure mode avoided rather than a feature:

- **A sliding window, not a cooldown.** A fixed pause after each request punishes the normal case — a pilot asking two or three things in quick succession and then flying for ten minutes.
- **Refused transmissions are not counted.** Counting them would move the window forward on every retry, so a pilot who keeps calling could never get back in. A limit that turns into a ban is not what was configured.
- **The refusal is spoken once, then the bot goes quiet.** Repeating it would occupy exactly the frequency being protected. Both the spoken and the silent case are logged, so a pilot complaining they were ignored leaves a trace. Going quiet without ever saying anything (an empty `RateLimitReply`) is available but a bad idea: a bot that silently stops answering is indistinguishable from a broken one, and the pilot's natural response is to transmit more.

Pilots with no recent requests are forgotten from the watchdog loop, so a server left running does not keep a record for every name that ever connected.

The acknowledgement is per radio and uses that radio's own callsign, so a tanker frequency acknowledges as "Texaco" while the AWACS frequency acknowledges as "Overlord". Acknowledgement and reply can never overlap: transmissions on one radio are serialized.

### DCS-gRPC (optional)

| Field | Default | Description |
|---|---|---|
| `DcsGrpcEnabled` | `false` | Master switch for the DCS-gRPC connection — required for the tactical replies below, the GUI's connectivity test and the mission data explorer. |
| `DcsGrpcAddress` | `"http://127.0.0.1:50051"` | Address of the DCS-gRPC server. Must include the scheme. |
| `DcsGrpcApiKey` | `""` | DCS-gRPC 0.7.x has no authentication of its own — leave empty unless you run it behind a proxy that requires a key. |
| `DcsInstallFolder` | `""` | The DCS installation on the bot's machine (the folder with `bin\DCS.exe` or `bin\DCS_server.exe`), for the taxi networks under `Mods\terrains\<map>\AirfieldsTaxiways`. Empty = `DcsInstall.Find`: the folder the chat bridge hook wrote into `dcs-folder.txt`, the Eagle Dynamics registry keys (also of other loaded user profiles, for a service), Steam libraries, the usual folders on every fixed drive. A folder holding no DCS is warned about at startup. |

Setting up the DCS-gRPC server itself is described in the [manual](manual-en.md#8-live-mission-data-via-dcs-grpc).

### Tactical replies from live mission data

With `DcsIntelEnabled`, the bot answers tactical requests from the running mission instead of from `phrases.json` or Gemini. These replies take priority over both, because they are actually true for the current mission. Everything else keeps working exactly as before.

| Request | Trigger examples | Example reply |
|---|---|---|
| Bogey dope | "Overlord, bogey dope" | *"Bogey, bearing zero niner zero, 35 miles, 22 thousand, hot, group of two."* |
| Picture | "Overlord, picture" | *"Picture: two groups. Lead group, bullseye two seven zero for 40, 25 thousand, two contacts. Second group, ..."* |
| Threat check | "Overlord, threat check" | *"Nearest contact zero niner zero at 35 miles, 22 thousand."* |

Bearings are read digit by digit ("zero niner zero") so TTS doesn't turn `090` into "ninety". Adding the word "bullseye" to a request forces the bullseye format even when BRAA would be possible.

| Field | Default | Description |
|---|---|---|
| `DcsIntelEnabled` | `false` | Master switch. Needs `DcsGrpcEnabled` as well. |
| `DcsIntelContactSource` | `"AwacsThenMissionData"` | Where contacts may come from: `AwacsThenMissionData` (sensors, mission data as fallback), `AwacsOnly` (**god's eye off** — strictly what the unit detects), `MissionDataOnly` (always god's eye, unit name ignored). Anything else falls back to the default with a warning. |
| `DcsIntelAwacsUnitName` | `""` | Mission-editor name of the unit whose sensors decide what may be reported (typically an **AI** AWACS). Empty = god's eye, unless the mode forbids it. A unit the mission does not have is logged **once**; the bot then leaves it alone for 60 s at a time (no call, repeats only in the debug log) and logs once when it appears — a late-activated AWACS or the next mission. |
| `DcsIntelMaxRangeNm` | `120` | Contacts further away than this are not reported. `0` disables the limit. Measured from the pilot's aircraft, or from the bullseye if the pilot couldn't be identified. |
| `DcsIntelMaxGroups` | `3` | How many groups a picture call reports before summarizing the rest as "N further groups not reported". |
| `DcsIntelMagneticBearings` | `true` | Report magnetic bearings (what the pilot reads on their instruments) instead of true bearings, using the map's declination. |
| `DcsIntelIncludeHelicopters` | `true` | Include hostile helicopters, not just fixed-wing aircraft. |
| `DcsIntelLiveUnitStream` | `true` | Two `MissionService.StreamUnits` subscriptions (airplanes, helicopters) keep every aircraft current in `LiveAirPicture`; the mission-data path reads the hostile side from there instead of `GetGroups` + one `GetUnits` per group. A feed counts as live once the snapshot burst it starts with has been quiet for 1 s (or after 10 s with nothing — a mission without such aircraft); before that and whenever a stream is down, the per-request read is used, so a half-filled picture is never reported as clean. Units leave on the stream's *gone*. Not started with `DcsIntelContactSource=AwacsOnly`. |
| `DcsIntelLiveUnitPollSeconds` | `2` | The stream's `poll_rate`, clamped to 1–10 s; `max_backoff` is 10 s (or the poll rate, if higher), so a parked aircraft that starts to move is seen within 10 s. DCS-gRPC polls each moving unit once per interval, counted against its `throughputLimit` (default 600 requests/s). |
| `DcsIntelSayContactType` | `true` | Name the aircraft/helicopter type ("type MiG-29"). DCS variant suffixes are stripped before speaking (`F-16C_50` → `F-16C`); a picture group flying several types is announced as "mixed, lead &lt;type&gt;". |
| `DcsIntelSlowSpeech` | `true` | Paces the numbers so they stay intelligible: a comma between the digits of a bearing (every TTS engine pauses at a comma instead of running "zeroninerzero" together) and ranges/altitudes/counts spelled out as words ("thirty five miles" instead of a rattled-off "35"). Turn off for terser, faster phrasing. |
| `DcsIntelTimeoutSeconds` | `5` | Per-call timeout for the DCS-gRPC queries behind a reply. |
| `DcsIntelBogeyDopeTriggers` | `["bogey dope", "bogie dope", "bogey dobe", "boogie dope", "nearest bandit", "closest contact"]` | Matched case-insensitively anywhere in the transcription. The deliberate misspellings catch common speech-recognition errors. |
| `DcsIntelPictureTriggers` | `["picture", "request picture", "say picture"]` | |
| `DcsIntelThreatTriggers` | `["threat check", "any threats", "threats", "thread check", "any threads", "threads"]` | |
| `DcsIntelBullseyeTriggers` | `["bullseye"]` | Forces the bullseye format instead of BRAA. |
| `DcsIntelAlphaCheckTriggers` | `["alpha check", "position check", "say my position"]` | Reports the caller's *own* position from the bullseye. Answered before the contact query, so it still works when the sensor source is unusable. |
| `DcsIntelNoPositionReply` | `"Negative, no radar contact on you."` | Alpha check, declare from own position, spike or divert when the caller cannot be matched to a unit. |

### Declare and spike

Both ask about one named piece of sky rather than about whatever is nearest, so both are answered before the range filter and before the "clean" shortcut — a declare at bullseye 030 for 45 can be a hundred miles from the pilot, and `DcsIntelMaxRangeNm` would quietly empty the answer.

| Field | Default | Description |
|---|---|---|
| `DcsIntelDeclareTriggers` | `["declare"]` | *"Declare bullseye zero three zero for four five."* Answers **hostile**, **friendly**, **furball** or **clean** for what sits within 5 NM of that point. Say "bullseye" and the point is measured from the bullseye; leave it out and it is measured from the caller's own aircraft. Spoken digits are understood, including "for" as the joiner ("zero three zero **for** four five") and ranges said as words ("forty five"). |
| `DcsIntelDeclareNoPointReply` | `"Say declare with bullseye bearing and range."` | When no bearing and range could be read out of the transmission. A "say again" beats a confident verdict about a guessed point. |
| `DcsIntelSpikeTriggers` | `["spike", "spiked", "nails"]` | *"Spike two seven zero."* Names the nearest contact within 15° either side of that bearing, measured from the caller's aircraft — and says **buddy spike** when the nearest thing out there is one of ours. Nothing on that bearing is answered as *"clean on bearing … , no contact known"*, which is not the same claim as "nothing is there". |
| `DcsIntelSpikeNoBearingReply` | `"Say your spike bearing."` | When the transmission carried no bearing. |

**What a furball depends on.** The verdict needs our own side as well as the enemy's, which is a second contact query with the other coalition. If that query cannot be read — an AWACS-only contact source has no detection table for friendlies — the reply adds *"unable to check friendlies"* rather than reporting "hostile" about a point that may have friendlies sitting on it.

### Standard replies

| Field | Default | Description |
|---|---|---|
| `DcsIntelNoContactsReply` | `"Picture clean."` | Used when nothing matches the filters. |
| `UnintelligibleReply` | `"Say again, your last was unreadable."` | What the bot says when nothing intelligible came out of the transmission. Without it the bot would fall through to the phrase list or a guessed transcript and answer a request nobody made. |
| `WrongChannelReply` | `"Contact {callsign} on {frequency}."` | Said when a request arrives on a radio that doesn't handle it while exactly one other radio does — a handoff rather than a refusal. `{callsign}` and `{frequency}` are filled in from that radio; the frequency is read digit by digit ("two five one decimal zero"). Empty means no handoff: the transmission falls through to `phrases.json`. With two radios serving the same request there is no single right answer, so none is given. |
| `DcsIntelUnavailableReply` | `"Negative, no tactical data available at this time."` | Used when the mission data could not be read at all. |

### Where the contacts come from

`DcsIntelContactSource` decides this, together with `DcsIntelAwacsUnitName`.

| Mode | AWACS sensors | God's eye | "Sensors see nothing" means |
|---|---|---|---|
| `AwacsThenMissionData` (default) | used when a unit is named | used as fallback | fall back to mission data |
| `AwacsOnly` | required | **never** | a clean picture is reported |
| `MissionDataOnly` | ignored | always | — |

In the default mode the fallback also triggers on an *empty* detection table, not just on an error: DCS only fills that table for **AI-controlled** units, so a player-flown AWACS always returns nothing, and "sees nothing right now" can't be told apart from "can never see anything" over the API. The trade-off is that while the AWACS detects nothing, you silently get god's-eye information.

`AwacsOnly` removes that trade-off in the other direction: the bot reports exactly what the unit detects, and an empty table is answered as "picture clean". Use it with an **AI** AWACS — a player-flown one will always look blind. If the sensor call fails outright, or no unit is named, the bot answers `DcsIntelUnavailableReply` ("no tactical data") rather than claiming an empty sky, and a threat circle skips that sweep instead of implying the airspace is clear.

Every `[Intel]` log line names the source actually used (`source=AWACS '<name>' sensors` or `source=mission data (god's eye)`), and the GUI's *"Try it without flying"* button shows the same — the quickest way to check which one you are really running on.

### How the pilot is located

The bot matches the requester's SRS name against the units from `GetPlayerUnits`. Those two names are typed in different places and rarely agree character for character, so matching is tolerant — see `PilotNames` in `Darkstar.Core`. The rules are tried strictest first, and every one is applied across all units before the next is considered, so a weak rule can never beat a strong one:

| Rule | Matches |
|---|---|
| `ExactRaw` | The DCS field equals the full SRS name, character for character. |
| `CanonicalFull` | Equal once case, spaces, hyphens, underscores and squadron tags are ignored — `[ISAF] Mobius 1-1`, `MOBIUS 11` and `mobius_1_1` are one pilot. |
| `CanonicalHandle` | The part behind the separator matches (usually the DCS player name). |
| `CanonicalCallsign` | The part in front of the separator matches the unit's callsign or name. |
| `UniqueSubstring` | Last resort for a handle that differs only by a suffix (`Nomad` against `Nomad_S`). Applies **only** to the DCS player name, never to the unit's callsign — that field holds the *flight's* callsign, shared by every aircraft in it, so a partial match there would hand a wingman's call to the flight lead. Refused outright when more than one player would qualify. |

On a match, bearings are given from the pilot's own aircraft (BRAA including aspect: hot / flanking / beaming / cold). If no match is found, the reply falls back to the bullseye format rather than failing — and, since that fallback is silent on the radio, the log says which rule matched or why none did (`DebugLogging`, `[Intel] Pilot "…"`).

### Friendly positions ("where is Springfield 2-1?")

| Field | Default | Description |
|---|---|---|
| `DcsIntelFriendlyPositionEnabled` | `false` | Master switch. Also needs `DcsIntelEnabled`. |
| `DcsIntelFriendlyPositionTriggers` | `["where is", "where's", "position of", "say position of", "posit on", "locate"]` | The text following the phrase is taken as the aircraft being asked about. |
| `DcsIntelFriendlyNotFoundReply` | `"Negative, no contact on {pilot}."` | `{pilot}` is the name as the caller said it. |
| `DcsIntelFriendlyNoNameReply` | `"Say again, which aircraft?"` | The request named nobody, including when it used a pronoun. |
| `DcsIntelFriendlyNoCoalitionReply` | `"Negative, unable to identify your coalition."` | Refusal when the caller's side is unknown. |
| `DcsIntelFriendlySayHeading` | `true` | Include the friendly's own heading. |
| `Radios[].AnswerFriendlyPositionRequests` | `null` | Three-way per-radio role, like the other two. |

**Off by default deliberately.** A bot that reads out any player's position on request changes how a PvP server plays, which is the server owner's decision rather than a default to hand them. Three properties are not configurable, and `FriendlyPosition` in `Darkstar.Core` documents why each one exists:

- **Human players only.** The query is `CoalitionService.GetPlayerUnits`; AI units are never pulled in, because a candidate list of every AI on the coalition makes misidentification likely — and on this request that means confidently reporting the wrong position.
- **The caller's own coalition only**, which is what the query is scoped to.
- **An unknown sender coalition is refused.** Elsewhere `ResolveFriendlyCoalition` falls back to the bot's own side for an unknown sender, which is harmless when the answer concerns the enemy. Here it would let a spectator ask where the bot's side is, so the guard runs before any player is looked up.

**The target is found by position in the sentence, not by scanning it.** A request like this names two pilots, and `PilotNames.FindMatchInTranscript` deliberately refuses to choose when more than one candidate is named — the safeguard that stopped a wingman being reported as their flight lead. So `TriggerMatcher.FindMatchWithTail` returns what follows the trigger, and only that is searched. Nothing was loosened. The practical consequence is that the name must come after the phrase, and that pronouns are treated as naming nobody.

The reply is built by `BuildFriendlyPosition`, measuring from the caller's aircraft when known and the bullseye otherwise. The friendly's heading is included (half of what a rejoin needs); aspect never is, since it describes a contact closing on you and is meaningless about a wingman.

### High value ground targets ("target near waypoint three")

| Field | Default | Description |
|---|---|---|
| `DcsTargetEnabled` | `false` | Master switch. Also needs `DcsIntelEnabled`. |
| `DcsTargetTriggers` | `["high value target", "hvt", "ground target", "target near", "sam site near"]` | Classified after friendly positions, before declare and spike — the waypoint number must not be read as either. |
| `DcsTargetRouteTriggers` | `["on my route", "along my route", "on route", "on my flight plan"]` | In the same call: search the whole flight plan. |
| `DcsTargetNamePrefixes` | `["HVT-", "HVT_", "HVT "]` | Any case; the longest matching prefix is stripped for the label. In the GUI a prefix ending in a space is written in quotes. |
| `DcsTargetIncludeSamSites` | `true` | Groups with a launcher from the SAM table count without a prefix. |
| `DcsTargetExtraSamTypes` | `[]` | `"DCS type=NATO name=reach in NM"`; wins over a built-in entry of the same type. |
| `DcsTargetNearMeRadiusNm` | `30` | Search radius around the caller. |
| `DcsTargetNearWaypointRadiusNm` | `10` | Search radius around a waypoint, and around each waypoint of the route. |
| `DcsTargetCoordinateFormats` | `["A-10A=MGRS", "A-10C=MGRS", "A-10C_2=MGRS", "AH-64D_BLK_II=MGRS", "OH58D=MGRS", "SA342M=MGRS", "F-16C_50=DDM", "FA-18C_hornet=DDM", "F-15ESE=DDM", "F-14B=DDM", "F-14A-135-GR=DDM", "AV8BNA=DMS", "M-2000C=DDM", "JF-17=DDM", "Ka-50=DMS", "Ka-50_3=DMS", "Mi-24P=DMS"]` | `"DCS type=DMS|DDM|MGRS"`, matched against the caller's unit type (any case). |
| `DcsTargetDefaultCoordinateFormat` | `"DDM"` | Types not in the list. |
| `DcsTargetSendText` | `true` | `TriggerService.OutTextForGroup` to the caller's group, at least 15 s or `F10TextSeconds`. |
| `DcsTargetMarkOnMap` | `true` | `TriggerService.MarkToGroup`, read-only; the group's previous target mark is removed first. Ids from 760000. |
| `DcsTargetNoneReply` | `"Negative, no high value ground targets known there."` | Nothing within the radius. |
| `DcsTargetNoRouteReply` | `"Unable, your flight plan is not available."` | No route for the caller's group, or Eval refused (`evalEnabled = false`). |

**What is a target is the mission's decision.** There is no detection RPC in DCS-gRPC, so the bot cannot know what the caller's side has found. Only two things count: groups and statics carrying a prefix, and SAM sites by launcher type (`GroundTargets.SamSystems`, SA-2 to SA-19 and the western systems, each with its reach in NM). Ships and aircraft never. Ground groups are read with `CoalitionService.GetGroups(Ground)` and `GroupService.GetUnits` (at most 400 groups, cached 30 s); statics with `GetStaticObjects` only when prefixes are set.

**The pick** is one target: highest `ThreatNm` (the SAM reach; 0 for a marked non-SAM target), then nearest. A SAM site is placed on its longest-reach launcher. Along the route, waypoint 0 (the start) is skipped and the nearest waypoint per target is named.

**Waypoints** are read with `CustomService.Eval` of `GroundTargets.RouteQueryLua` — a compile-time constant like the runway query, read-only, with nothing from the call interpolated. It returns every player group's ME route as latitude/longitude (`coord.LOtoLL`); the caller's group is picked in C#. Cached 5 minutes. Numbering is the ME's (start = 0); cockpit edits are not visible. Without `evalEnabled` only *near me* works, and the log says so once.

**Coordinates** are formatted by `Coordinates` (DMS, DDM, MGRS; rounding carries into the next minute or degree, MGRS truncates to the metre). The menu entries `target_near_me` and `target_on_route` pass the search explicitly; `target_near_waypoint` is spoken only.

### Runway in use and ATIS

| Field | Default | Description |
|---|---|---|
| `DcsAirfieldEnabled` | `false` | Answers "runway in use" and ATIS calls from live weather and runway data. Needs `DcsGrpcEnabled`. The runway part additionally needs `evalEnabled = true` in `Saved Games\DCS\Config\dcs-grpc.lua` on the DCS machine, since runway headings are only reachable through `Eval`; without it the weather still works and the runway is reported as unknown. The only Lua the bot ever runs is fixed and read-only, built into the code — `DcsAirfieldService.RunwayQueryLua` (cached per mission) and `TaxiData.QueryLua` (for taxi requests at most every 30 seconds, and for `--taxi-check`); nothing a pilot says reaches it. See [manual-en.md, chapter 8.4](manual-en.md#84-runway-in-use-and-atis). |
| `DcsAirfieldRunwayTriggers` | `["runway in use", "active runway", "runway request", "which runway"]` | Phrases that ask for the runway only. |
| `DcsAirfieldAtisTriggers` | `["atis", "weather", "airfield information", "field conditions"]` | Phrases that ask for the full report. Checked before the runway triggers, so a call containing both gets the fuller answer. |
| `DcsAirfieldPressureUnit` | `"Both"` | `"Both"` reads QNH in hectopascals and then the altimeter setting in inches; `"Hectopascals"` or `"InchesHg"` for one only. |
| `DcsAirfieldAtFieldNm` | `5` | How close to an airfield's centre counts as being **at** it. Inside this the pilot's own position decides which airfield the request is about, even if the transcript contained something that looked like another airfield's name — which is what makes *"active runway for Punch 1-1"* work from the ramp without anyone pronouncing the airfield well enough for a transcriber. |
| `DcsAirfieldMaxDistanceNm` | `60` | How far the nearest airfield may be before the bot asks which one instead of assuming. |
| `DcsAirfieldUnknownReply` | `"Say the airfield you want conditions for."` | When no airfield was named and the pilot couldn't be located. |
| `DcsAirfieldUnavailableReply` | `"Negative, no airfield data available at this time."` | When the airfield data couldn't be read at all. |

### Taxi instructions

*"Request taxi"*, *"taxi to parking"*, *"say again taxi"* — on the airfield radio, with `DcsAirfieldEnabled`. The route comes from the map's taxiway networks read on the bot's machine (`DcsInstallFolder`, `Darkstar.exe --taxi-check`); without one the instruction goes out without the route. See [manual-en.md, Taxi instructions](manual-en.md#taxi-instructions).

| Field | Default | Description |
|---|---|---|
| `DcsTaxiEnabled` | `true` | Answer taxi requests. Rides on `DcsAirfieldEnabled` and a radio's airfield role, like the runway call. |
| `DcsTaxiSayHoldingPoint` | `true` | Name the holding point — *"holding point Alpha, runway two seven"* — where the airfield charts settle which one it is (`TaxiSigns`); otherwise the runway alone. |
| `DcsTaxiRequestTriggers` | `["request taxi", "ready to taxi", "taxi to runway", "taxi clearance"]` | To the holding point of the runway in use: distance, first turn, every runway on the way (hold short, or a backtrack along it), and the QNH. |
| `DcsTaxiParkingTriggers` | `["taxi to parking", "taxi to the ramp", "taxi to ramp", "request parking"]` | To the nearest free stand for airplanes, by taxi distance. Checked before `DcsTaxiRequestTriggers`, so "request taxi to parking" is parking. |
| `DcsTaxiSayAgainTriggers` | `["say again taxi", "repeat taxi"]` | The pilot's last taxi instruction (kept twenty minutes, under their SRS name and their F10 group). Checked first, and the general `DcsIntelSayAgainTriggers` leaves it alone. |
| `DcsTaxiNotOnFieldReply` | `"Negative, taxi instructions are for aircraft on the ground at an airfield."` | More than 50 m above the field, or further than `DcsAirfieldAtFieldNm` from any. |
| `DcsTaxiNoAircraftReply` | `"Unable to find your aircraft, say your callsign."` | The requesting aircraft could not be found. |
| `DcsTaxiNothingToRepeatReply` | `"Negative, no taxi instructions on file for you."` | *Say again taxi* with nothing on file. |

### Divert

*"Vector to nearest."* Bearing, range and field elevation to somewhere to land. Answered before the weather query, so it still works when the conditions are the thing that is broken — which is when somebody is asking.

| Field | Default | Description |
|---|---|---|
| `DcsAirfieldVectorTriggers` | `["vector to nearest", "nearest airfield", "closest airfield", "divert", "vector home"]` | Checked **before** the ATIS and runway triggers: a pilot asking where to land does not want the weather, and a divert call often mentions a runway. |
| `DcsAirfieldVectorCount` | `2` | How many airfields to offer. One is an answer; two gives a choice when the nearest field is behind the pilot. Naming a field in the request answers that one alone. |
| `DcsAirfieldNoVectorReply` | `"Negative, no airfield in range."` | When the nearest field is beyond `DcsAirfieldMaxDistanceNm`. A field the pilot named by name is answered regardless of distance — they asked for it. |

**No TACAN and no tower frequency.** DCS-gRPC does not expose either, and the bot does not invent them: a made-up channel sends a pilot who is already in trouble to tune a dead radio. Bearing, range and elevation are real data and are all that is given. The field elevation is spoken for the nearest option only — a pilot choosing between two fields wants the two bearings, and the second elevation is noise at that point.

### Check in, check out, say again

Three calls about the pilot rather than about the enemy. None of them touch DCS, which is why they are answered before the tactical service is even consulted — a pilot asking for a repeat most often does so when something else is already broken. All three are spoken calls and never F10 entries: they are kept per pilot under their SRS name, while an F10 click identifies a DCS group. The menu makes a repeat largely moot anyway — a pilot who missed a reply can click the same entry again.

| Field | Default | Description |
|---|---|---|
| `DcsIntelSayAgainTriggers` | `["say again", "repeat last", "repeat that"]` | Repeats the last thing **this** pilot was told — any reply, not only a tactical one, because the calls most often missed are the long ones and the longest is the ATIS. Answered on every radio. Repeating does not clear the slot: a pilot who missed it once may miss the repeat. |
| `DcsIntelNothingToRepeatReply` | `"Negative, nothing to repeat."` | When nothing is on file for that pilot. |
| `DcsIntelCheckInTriggers` | `["check in", "checking in", "on station"]` | Coming on station. Answered on a radio that provides a tactical service. |
| `DcsIntelCheckOutTriggers` | `["check out", "checking out", "off station", "returning to base"]` | Going off station. Also drops any threat circle running for that pilot on that radio, rather than leaving a watch sweeping for an aircraft whose pilot has said goodbye. |
| `DcsIntelCheckInReply` | `"{pilot}, radar contact, cleared into the area."` | `{pilot}` is replaced by the caller's name. With no name known, the placeholder and the comma after it are both removed. |
| `DcsIntelCheckOutReply` | `"{pilot}, radar service terminated, good day."` | |
| `DcsIntelCheckInGatesCalls` | `false` | When `true`, the bot's **unprompted** calls — the threat circle warning, which is the only one — go only to pilots who have checked in. Off by default: a pilot who never learns the phrase would otherwise lose a warning they used to get, and lose it silently. Asking for a threat circle counts as checking in, so the request cannot be accepted and then ignored. |

At most 200 pilots are kept on file. A server running for weeks cycles through names all evening, and the oldest entry goes when the cap is reached — whoever has not spoken for longest is the one least likely to ask for a repeat next.

### The F10 menu

The same calls, picked from the DCS F10 menu instead of spoken. For the pilot whose accent, cockpit noise or missed wake word means the radio route does not work — and nothing is installed on their machine: the menu is built over the DCS-gRPC connection the tactical replies already use.

| Field | Default | Description |
|---|---|---|
| `F10MenuEnabled` | `false` | Master switch. Needs `DcsGrpcEnabled`; with it off the bot says so at startup and builds nothing. |
| `F10MenuRootName` | `"Darkstar"` | The entry everything hangs under. One root means one removal clears the lot, which is what stops a slot change leaving a second stale menu behind. |
| `F10ReplyMode` | `"Both"` | `Radio` transmits over SRS like a spoken call, `Text` puts it on screen for that flight, `Both` does each. |
| `F10EchoEnabled` | `true` | Reads the call back in a second voice before the answer: *"Overlord, Punch 1-1, bogey dope."* A click is silent on the frequency, so without it the other pilots hear an answer to a question nobody asked — which on a shared frequency reads as a call to somebody else. Only applies when the reply goes over the radio at all; with `F10ReplyMode` set to `Text` there is nothing to clarify. On by default, and since the menu itself is off by default no existing setup changes by upgrading. |
| `F10EchoVoice` | `""` | Which voice speaks the pilot's half. Empty picks one: a voice of a different gender from the radio's where the machine has one, otherwise simply a different one. A name typed here is used as given, including deliberately the same voice on both sides. With only one voice installed the read-back switches itself off and logs why — both halves in one voice sounds like the controller answering themselves. |
| `F10TextSeconds` | `20` | How long an on-screen answer stays up. |
| `F10MenuMaxGroups` | `24` | How many flights may hold a menu at once. A flight that already has one is never pushed out by the cap. |
| `F10MenuRefreshSeconds` | `20` | Seconds between sweeps. |

**Leave `F10ReplyMode` on `Both`** unless you have a reason. "The radio does not work" covers two faults: if speech recognition is the problem, the radio still carries the answer — but if SRS itself is silent, an answer sent only over SRS is an answer nobody hears, and that is exactly the situation somebody reaches for the menu in.

**What appears in the menu** follows the radio plan and the situation. An airfield radio offers the runway and ATIS calls, a tactical one the bogey dope, threat check, picture and alpha check. On the ground near a field the airfield calls come first, so `F1` is the one you want; the radio check is always present and always last.

Two calls stay spoken-only. Asking where another pilot is needs their name, and a menu entry carries no argument. A threat circle is held per pilot under their SRS name, while a menu click identifies a DCS group — keying that bookkeeping both ways is a change to the service pilots notice fastest when it misbehaves, so it waits.

> An F10 request identifies the aircraft **outright**, because DCS reports which group clicked. These answers therefore give BRAA from the pilot's own aircraft even in the cases where a spoken call falls back to the bullseye — the menu is not only the fallback, it is the more reliable route for position-based answers.

Each sweep rewrites only the menus whose contents actually changed, so `F10MenuRefreshSeconds` is the delay before a pilot who just took off sees the tactical calls move up, not a cost paid every tick.

### Requests typed into the chat

The same calls once more, typed into the DCS chat: `@Overlord picture`. Needs the server hook `dcs\Scripts\Hooks\Darkstar-ChatBridge.lua` (shipped next to `Darkstar.exe`) in `Scripts\Hooks` of the **server's** Saved Games folder; nothing goes on any pilot's machine. The config editor installs it and sets `ChatBridgeFolder` to match (CH8 → F10, chat & wheel, **Search this PC for DCS folders**). The answer goes out exactly like an F10 click's — read back in the pilot voice, `F10ReplyMode` decides radio or screen, and the screen half only when the F10 menu is on. The manual's chapter 8.7 covers what pilots can type.

| Field | Default | Description |
|---|---|---|
| `ChatBridgeEnabled` | `false` | Master switch. Every call except the radio check also needs `DcsGrpcEnabled`; with it off the bot says so at startup. |
| `ChatBridgeFolder` | `""` | The folder the hook and the bot share: `<Saved Games of the server>\Darkstar\ChatBridge`, for a dedicated server without `-w` usually `…\Saved Games\DCS.dcs_serverrelease\Darkstar\ChatBridge`. The server's Saved Games folder, its `Scripts` or `Scripts\Hooks` folder and its `Darkstar` folder are accepted too and turned into that folder. Not guessed — a wrong guess fails silently. The bot warns at startup when the hook is not two levels above it, in `Scripts\Hooks`. |
| `ChatBridgeMaxAgeSeconds` | `15` | A request older than this when the bot gets to it is dropped instead of answered, so a bot restarted after a crash does not answer a minute of old requests in one burst. Measured on the server's clock, never a pilot's. Below 2 is raised to 2. |

The hook also writes `dcs-folder.txt` there once at load: the folder DCS runs from, so the bot finds the DCS installation for the taxi networks even as a service. The bot rewrites `callsigns.txt` in that folder every ten seconds. The hook only hides a message while that file is less than a minute old, so a stopped bot means nothing is hidden — and the file is also how the hook learns which callsigns count.

### Threat circle (standing watch)

A pilot asks for a threat circle and the bot keeps watching a circle of that radius **around the pilot's own aircraft** — it moves with them — warning them on the same frequency as soon as a hostile aircraft or helicopter enters it.

| On the radio | What happens |
|---|---|
| *"Overlord, threat circle forty miles"* | Circle armed. Reply: *"Threat circle active, forty miles."* (plus how many contacts are already inside). |
| *"Overlord, threat circle"* | Same, with `DcsIntelThreatCircleDefaultRadiusNm`. |
| *(a hostile enters)* | *"Enfield 1-1, this is Overlord… Threat, bearing zero, niner, five, twenty two miles, twenty two thousand, hot, type MiG-29."* |
| *"Overlord, cancel threat circle"* | *"Threat circle cancelled."* |

The radius may be spoken as digits or as words ("forty", "twenty five", "one hundred"). Each contact is announced **once per circle** — a bandit loitering at the edge can't turn into a stream of warnings. A circle ends when the pilot cancels it, when its time limit runs out, or when the pilot leaves the mission (slot change, logout, shot down).

| Field | Default | Description |
|---|---|---|
| `DcsIntelThreatCircleEnabled` | `true` | Master switch for the standing watch (needs `DcsIntelEnabled`). |
| `DcsIntelThreatCircleDefaultRadiusNm` | `40` | Radius used when the pilot names none. |
| `DcsIntelThreatCircleMaxRadiusNm` | `150` | Upper limit for a requested radius. |
| `DcsIntelThreatCirclePollSeconds` | `15` | Seconds between sweeps. A sweep reads the hostile aircraft once for all circles (one query per hostile air group, shared for two seconds with any other request), plus each circle's own aircraft — don't set it too low on a busy server. |
| `DcsIntelThreatCircleDurationMinutes` | `30` | A circle expires automatically after this long. |
| `DcsIntelThreatCircleMaxActive` | `8` | How many pilots can have a circle at the same time. |
| `DcsIntelThreatCircleMaxAlertsPerSweep` | `2` | Warnings transmitted per circle and sweep; the rest follow on later sweeps instead of occupying the frequency all at once. |
| `DcsIntelThreatCircleMergedCalls` | `true` | *"Merged, MiG-29A."* when a hostile **jet** comes within `DcsIntelThreatCircleMergedRangeNm`. Once per contact, at most every 30 s per circle; one call covers every jet merging in the same sweep; a jet that appears already merged gets this instead of a warning. |
| `DcsIntelThreatCircleMergedRangeNm` | `3` | Clamped to 0.5–10 NM. |
| `DcsIntelThreatCircleCloseRangeNm` | `10` | A circle with a hostile jet this close is swept every `DcsIntelThreatCircleClosePollSeconds`; never less than the merged range. Only with merged calls on. |
| `DcsIntelThreatCircleClosePollSeconds` | `3` | Clamped to 2–60 s. Each such sweep costs the pilot lookup; the hostile picture is shared for 2 s across all circles and requests. |
| `DcsIntelThreatCircleFadedCalls` | `true` | *"Faded, MiG-29A, last seen bearing 045, 12 miles."* when a tracked contact is missing from the whole hostile picture (not just the circle) for `DcsIntelThreatCircleFadedSeconds`. It is then forgotten, so a return is warned about as a new threat. With AWACS sensors this is radar contact lost; with mission data, the aircraft left the mission. |
| `DcsIntelThreatCircleFadedSeconds` | `30` | Clamped to 10–600 s. |
| `DcsIntelThreatCircleSplashCalls` | `true` | *"Splash one MiG-29A."* for a tracked contact, whoever shot it; *"Good kill, splash one …"* for any hostile aircraft whose kill event names the pilot's unit as shooter (never for a friend). From `MissionService.StreamEvents` kill, crash and dead events on a subscription of their own (`DcsCombatEvents`) — not unit-lost, which need not mean destroyed. Once per contact. |
| `DcsIntelThreatCircleTriggers` | `["threat circle", "threat ring", "set threat circle", "thread circle", "thread ring", "set thread circle"]` | Start phrases. |
| `DcsIntelThreatCircleCancelTriggers` | `["cancel threat circle", "stop threat circle", "threat circle off", "cancel threat ring", "cancel thread circle", "stop thread circle", "thread circle off", "cancel thread ring"]` | Cancel phrases, checked before the start phrases. |
| `DcsIntelThreatCircleNoPilotReply` | `"Unable to set the threat circle, cannot locate your aircraft."` | The circle follows the pilot, so it can't be armed without finding their aircraft. |
| `DcsIntelThreatCircleBusyReply` | `"Unable, too many threat circles active at the moment."` | |
| `DcsIntelThreatCircleCancelledReply` | `"Threat circle cancelled."` | |
| `DcsIntelThreatCircleNoneActiveReply` | `"No threat circle active for you."` | |

## `phrases.json`

A list of fixed trigger/response pairs. If a trigger substring (case-insensitive) is found anywhere in the transcribed text, the matching response is used verbatim instead of a Gemini-generated reply — the transcription call still always happens (the recognized text is needed to match against), only the *reply* is replaced.

```json
[
  { "Trigger": "radio check",   "Response": "Radio check, loud and clear, five by five." },
  { "Trigger": "say again",     "Response": "Copy, say again your last transmission." },
  { "Trigger": "status",        "Response": "All systems nominal." },
  { "Trigger": "check in",      "Response": "Copy your check-in." },
  { "Trigger": "request weather","Response": "Weather is clear, visibility unrestricted." },
  { "Trigger": "request rtb",   "Response": "Copy, cleared to RTB." }
]
```

First match wins. Empty or duplicate triggers are flagged as warnings on load. See `RestrictToKnownPhrases` above to control what happens when nothing matches.

## `vocabulary.json`

A plain list of terms passed to Gemini as a transcription hint alongside the audio — it doesn't change what the bot can talk about, it only improves recognition accuracy for words that aren't common English (aircraft types, callsigns, unit names, jargon):

```json
["Viggen", "Overlord", "Batumi", "Texaco", "Enfield"]
```

The pilots on SRS, the bot's callsigns and the mission's airfields no longer need to be in here: `SpeechMissionHints` adds them for every transmission. With Whisper, the list (plus those names) becomes its initial prompt.

## `corrections.json`

The operator's own corrections — words the transcriber writes, and what was meant — applied to every transcript (whole words, any case) after the spelling table and before the callsign step:

```json
[
  { "Heard": "boogie dub", "Meant": "bogey dope" },
  { "Heard": "dark star", "Meant": "Darkstar" }
]
```

Created empty at the first start. Unlike the automatic steps, a correction may turn words into a request; the bot lists those at startup under `[Correct]`, and the editor marks them. A `Heard` with fewer than three letters or digits, or equal to its `Meant`, is not applied (and warned about at startup). Not part of a profile — shared like `phrases.json` and `vocabulary.json` — but part of every backup.

**`speech-review.json`** sits beside it: what the bot heard and could not answer, grouped case- and punctuation-insensitively, commonest first, at most 50 lines — the source the editor's CH7 makes corrections from. Written only while `LoggingEnabled` is on, because it holds what pilots said; deleting it is always safe. Both files are in `.gitignore`.

## `airfield-charts.json`

Holding point signs and tower frequencies per map, on top of what is built in. Written by the config editor (CH8 → Airfield & taxi → Airfield charts); absent until something is changed or read in there. The bot reads it with the taxi data, so a change needs no restart. Part of every backup, not of a profile.

```json
{
  "Format": 1,
  "Maps": [ {
    "Theatre": "Caucasus", "Title": "Caucasus", "Source": "…",
    "Airfields": [ {
      "Name": "Batumi", "Code": "UGSB", "Lat": 41.6095833, "Lon": 41.6002333,
      "TowerVhfMhz": 131, "TowerUhfMhz": 260, "Edited": true,
      "Signs": [ { "Taxiway": "C", "Runways": "13-31", "Lat": 41.6051, "Lon": 41.6081 } ]
    } ]
  } ]
}
```

`Theatre` is DCS's own name for the map. An airfield replaces the built-in one of the same name; `Edited` keeps it when the map is read in again. A `Taxiway` left empty is a sign without a letter: never named, but it stops the bot from using its neighbour's. `Runways` may be empty; the sign then counts for the nearest runway.

## `wheel.json` (the radio wheel, on the pilot's PC)

Not read by the bot. The radio wheel keeps its own settings in `%LOCALAPPDATA%\Darkstar\wheel.json` on the PC of the pilot using it; it is created at the first start and written whenever a key or button is learnt or cleared, the hat switched, the size changed with `+`/`-`, a call sent (for the repeat), or the settings reset — a reset keeps the file before as `wheel.json.bak`, and `Darkstar.Wheel.exe --reset` (the Start menu's *Reset the Darkstar Radio Wheel's keys*) does the same for key, button, hat, size and last call without opening anything. Uninstalling the wheel keeps it. Field names are case-insensitive, because the file is meant to be edited by hand; anything unusable is repaired to its default rather than refused, since a pilot in a cockpit cannot fix a JSON file.

| Field | Default | Description |
|---|---|---|
| `Callsign` | `Overlord` | Which of the bot's callsigns the wheel addresses. One is enough: the bot answers on the radio that serves the call. Empty means `Overlord`. |
| `Marker` | `»` | What each line starts with. The server hook accepts `»`, `>>` and `@`. |
| `KeyCode` | `145` (Scroll Lock) | The key that opens and closes the wheel, as a Windows virtual-key code. `0` = no key. Set by *Learn key* in the status window (or *Learn…* in the tray menu); *No key* clears it. |
| `KeyName` | `Scroll Lock` | The key's name, for the tray menu. Written when the key is learnt. |
| `JoystickId` | `-1` | Which joystick the button and hat belong to (0–15). `-1` = none. Set by *Learn button* (or *Learn…*); *No button* clears it. |
| `JoystickButton` | `0` | The button that opens the wheel and confirms a slice, counted from 1 (up to 32). `0` = none. |
| `UseHat` | `true` | Whether that joystick's first hat picks a slice while the wheel is open. |
| `Size` | `0.5` | The wheel's diameter as a share of the DCS window's height, 0.25–0.95. `+` and `-` in the open wheel change it in steps of 0.05 and save it. |
| `ThreatCircleRadii` | `[20, 30, 40, 60, 80]` | The radii the threat circle's sub-wheel offers, in NM. At most six, each 1–150, sorted and without duplicates; an empty list gives the defaults. |
| `LastLabel` | `""` | The last call sent, as the hub shows it next to *ENTER* (`Threat circle 40 NM`). |
| `LastChatText` | `""` | What that call typed after the callsign. Empty = nothing to repeat; `Enter` with nothing highlighted and `0` send it again. Kept to one line. |
| `LastSpoken` | `""` | What the pilot voice says for it. |
| `LastGroup` | `Tactical` | `Tactical`, `Airfield` or `Radio` — its colour, and which server state greys it out. Anything else is reset to `Tactical`. |

What the wheel types is `<Marker> <Callsign>: <request>`, e.g. `» Overlord: Threat circle 40` — the server side of that is [Requests typed into the chat](#requests-typed-into-the-chat). Setup and controls: [manual, chapter 8.8](manual-en.md#88-the-radio-wheel-for-the-pilots-pc).

### What greys a slice out: `wheel.txt` and `State.txt`

Neither is a setting; both are rewritten all the time and safe to delete.

- **`wheel.txt`**, in `ChatBridgeFolder` on the server, written by the bot whenever it changes: a first line `darkstar-wheel 1`, then `tactical=1` or `0` (any radio answers tactical calls), `airfield=1` or `0` (any radio answers airfield calls and the airfield data is loaded — the same rule as the F10 menu), `targets=1` or `0` (`DcsTargetEnabled` and a radio answering tactical calls), and one `circle=<pilot name>` per running threat circle. A missing line counts as answered — except `targets`, which only a bot that knows ground targets writes.
- The server hook reads it once a second, but only while somebody has used a wheel, and sends each wheel user their own line — `» Overlord wheel: tactical on, airfield off, threat circle on, ground targets off`, or `wheel: offline` when `callsigns.txt` is stale — again only when it changed.
- **`%TEMP%\Darkstar-Wheel\State.txt`** on the pilot's PC is that line, written by the client hook from chat lines that come **from the server** only, deleted at every mission load, mission end and disconnect. The wheel reads it at every opening and ignores it after six hours.

## Backups

Every automatic edit to any of the four files (schema merges, GUI saves) is preceded by a timestamped backup copy written to a `Backup/` subfolder next to the file — nothing is ever overwritten without a recoverable copy.

A backup of all four files together, with `airfield-charts.json` and the profiles, is made by hand in the config editor on CH3 and lands in the same folder as `Darkstar-Backup-<date>_<time>.zip`; restoring one checks it completely before anything is written and backs up the current state first. See [gui.md](gui.md#backup-and-restore).
