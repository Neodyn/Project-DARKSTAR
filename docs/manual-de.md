# D.A.R.K.S.T.A.R. — Vollständiges Handbuch

*English version: **[manual-en.md](manual-en.md)***

**D**igital **A**ssistant for **R**adio **K**eyword-activated **S**peech **T**ranscription **A**nd **R**esponse — ein sprachgesteuerter Funk-Assistent für [DCS World](https://www.digitalcombatsimulator.com/), der sich als External-AWACS-Client mit einem [DCS-SimpleRadio-Standalone](https://github.com/ciribob/DCS-SimpleRadio-Standalone)-Server (SRS) verbindet.

Der Pilot drückt auf einer überwachten Frequenz die Sendetaste, sagt das Hotword und stellt eine Frage — der Bot transkribiert sie, ermittelt eine Antwort und funkt sie mit synthetischer Stimme zurück.

Dieses Handbuch deckt alles ab: was du brauchst, wie du es installierst, jede Einstellung, die Bedienung im Flug und was zu tun ist, wenn etwas nicht läuft.

---

## Inhalt

1. [Wie es funktioniert](#1-wie-es-funktioniert)
2. [Was du brauchst](#2-was-du-brauchst)
3. [Installation](#3-installation)
4. [Erster Start](#4-erster-start)
5. [Konfigurationsreferenz](#5-konfigurationsreferenz)
6. [Der Konfigurationseditor (GUI)](#6-der-konfigurationseditor-gui)
7. [Bedienung am Funk](#7-bedienung-am-funk)
8. [Live-Missionsdaten über DCS-gRPC](#8-live-missionsdaten-über-dcs-grpc) — mit F10-Menü, [Anfragen über den Chat](#87-anfragen-über-den-chat) und [dem Funkrad](#88-das-funkrad-für-den-pc-des-piloten)
9. [Betrieb als Windows-Dienst](#9-betrieb-als-windows-dienst)
10. [Dateien, Logs und Backups](#10-dateien-logs-und-backups)
11. [Fehlersuche](#11-fehlersuche)
12. [Hotword-Genauigkeit](#12-hotword-genauigkeit)
13. [Kosten, Grenzen und Datenschutz](#13-kosten-grenzen-und-datenschutz)

---

## 1. Wie es funktioniert

Eine Anfrage durchläuft den Bot so:

```
Pilot sendet auf 251.000
        │
        ▼
SRS-Server  ──UDP (Opus)──▶  Bot dekodiert das Audio
        │
        ▼
Vosk transkribiert, solange die Taste gedrückt ist, lokal, offline
        │   Hotword erkannt („Overlord“)?
        ▼
Aufnahme startet (inklusive ~2 s gepufferter Audio von VOR dem Hotword)
        │   Stille oder keine Pakete mehr
        ▼
Aufnahme endet
        │
        ▼
Transkribiert — von Google Gemini oder lokal von Whisper (SpeechEngine)
        │
        ├─▶ Taktische Anfrage („bogey dope“)?   → Antwort aus Live-Missionsdaten (DCS-gRPC)
        ├─▶ Bekannte Phrase aus phrases.json?   → feste Antwort
        └─▶ sonst                               → Gemini formuliert eine, sonst FallbackResponse
                                                 (Whisper transkribiert nur)
        │
        ▼
Antworttext → DCS-SR-ExternalAudio.exe → Windows-TTS → Aussendung auf derselben Frequenz
```

Zwei Punkte vorweg:

- **Die Hotword-Erkennung läuft vollständig auf deinem Rechner.** Vosk transkribiert lokal alles Gehörte und prüft den Text auf das konfigurierte Schlüsselwort. Für diesen Schritt verlässt kein Audio deinen PC, es braucht keinen Account und kostet nichts pro Anfrage.
- **In die Cloud geht nur die eigentliche Frage** — und auch das nur, wenn das Hotword ausgelöst hat (oder auf einem Radio, das ohne antwortet: dort jede Aussendung) und die Antwort nicht schon durch eine feste Phrase oder durch Missionsdaten abgedeckt ist.

Jedes konfigurierte Radio ist vollständig eigenständig: eigenes Hotword, eigenes Rufzeichen, eigener Aufnahmezustand. Zwei Piloten können gleichzeitig auf zwei Frequenzen sprechen, ohne sich gegenseitig zu stören — und auf derselben wird jeder für sich gehört.

**Nicht nur per Sprache.** Dieselben Calls gehen auch über das F10-Menü ([8.6](#86-das-f10-menü-wenn-der-funkweg-nicht-funktioniert)), getippt in den DCS-Chat ([8.7](#87-anfragen-über-den-chat)) oder gewählt am **Funkrad** — einem kleinen Programm auf dem PC des Piloten, das die Calls als Rad über DCS legt, geöffnet mit einer Taste oder einem HOTAS-Knopf ([8.8](#88-das-funkrad-für-den-pc-des-piloten)). Die Antwort kommt in jedem Fall über Funk.

---

## 2. Was du brauchst

### Zwingend

| Voraussetzung | Anmerkung |
|---|---|
| **Windows** | Der Bot nutzt `DCS-SR-ExternalAudio.exe` und Windows-TTS-Stimmen für seine Antworten. |
| **.NET 8** | Die **Desktop Runtime** deckt Bot und GUI ab. Nötig zum *Ausführen*. Der Installer bringt sie mit; aus dem Quellcode brauchst du das [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0). |
| **Laufender SRS-Server** | Der Bot verbindet sich als External-AWACS-Client. Er muss nicht auf derselben Maschine laufen — allerdings sendet `DCS-SR-ExternalAudio.exe` derzeit an `127.0.0.1` (siehe [Fehlersuche](#11-fehlersuche)). |
| **`DCS-SR-ExternalAudio.exe`** | Teil von DCS-SimpleRadio-Standalone, im Unterordner `ExternalAudio`. Wird für jede Antwort verwendet. |
| **Vosk-Sprachmodell** | Offline, kostenlos, ohne Account. [Übersicht](https://alphacephei.com/vosk/models) — welches, siehe Tabelle unten. |
| **Google-Gemini-API-Key** *(oder stattdessen ein Whisper-Modell)* | Kostenlos bei [Google AI Studio](https://aistudio.google.com/apikey); die kostenlose Stufe reicht für Tests und kleine Gruppen. Nötig für Transkription und frei formulierte Antworten — außer du stellst `SpeechEngine` auf `Whisper`, das lokal transkribiert und gar keinen Account braucht. Siehe [Kapitel 5.1](#51-configjson). |
| **Visual C++ Redistributable (x64)** | Wird von Vosks nativer `libvosk.dll` benötigt. Installer und Setup-Skript erledigen das. |

### Optional

| Optional | Wofür |
|---|---|
| **WebView2 Runtime** | Für den GUI-Konfigurationseditor (auf aktuellen Windows-Versionen vorinstalliert; der Installer ergänzt sie bei Bedarf). |
| **DCS-gRPC-Server** | Ermöglicht die taktischen Antworten („bogey dope“, „picture“, „threat check“) und den Missionsdaten-Explorer. Siehe [Kapitel 8](#8-live-missionsdaten-über-dcs-grpc). |
| **Discord-Webhook** | Benachrichtigungen bei Start/Stopp und Verbindungsverlust. |
| **Das Funkrad** *(auf dem PC jedes Piloten)* | Calls aus einem Rad über DCS wählen statt sprechen. Eigenes kleines Setup, ohne Administratorrechte; braucht die Chat-Brücke auf dem Server. Siehe [3](#für-die-piloten-das-funkrad) und [8.8](#88-das-funkrad-für-den-pc-des-piloten). |
| **Visual Studio 2022** | Nur zum Bauen aus dem Quellcode, mit den Workloads *.NET-Desktopentwicklung* und *ASP.NET und Webentwicklung*. |

### Welches Vosk-Modell?

Die Erkennungsqualität ist der mit Abstand wichtigste Faktor dafür, wie gut der Bot funktioniert. Das kleine Modell ist schnell, aber schwach — wenn Hotwords nicht oder falsch erkannt werden, liegt es fast immer daran.

| Größe | Modell | Platzbedarf | Empfehlung |
|---|---|---|---|
| Small | `vosk-model-small-en-us-0.15` | ~40 MB | Nur für einen ersten Funktionstest. Spürbar fehleranfällig. |
| **Standard** | `vosk-model-en-us-0.22` | ~1,8 GB | **Empfohlen.** Deutlich zuverlässigere Hotword-Erkennung, immer noch schnell genug. |
| Large | `vosk-model-en-us-0.42-gigaspeech` | ~2,3 GB | Beste Genauigkeit, höherer CPU- und RAM-Bedarf. |

Das Setup-Skript lädt jedes davon auf Wunsch herunter (`-VoskModelSize Standard`).

---

## 3. Installation

### Der normale Weg: der Installer von der Releases-Seite

1. Lade die aktuelle **`DARKSTAR-Setup-<Version>.exe`** von der **Releases**-Seite des Repositorys herunter.
2. Führe sie aus (sie fragt nach Administratorrechten — sie installiert System-Runtimes).
3. Installationsart wählen:

   | Installationsart | Was installiert wird | Wann |
   |---|---|---|
   | **Bot + Config GUI (recommended)** | Alles. | Der Bot läuft auf einem Rechner, an dem du sitzt. |
   | **Bot only (headless server)** | Bot und Sprachmodell, kein Editor. | **Ein DCS-Server.** Es wird nichts mit Fenster installiert, und die **WebView2-Runtime entfällt ebenfalls** — sie wird nur gebraucht, um die Oberfläche des Editors zu zeichnen. |
   | **Custom** | Komponenten selbst auswählen. | |

   Die Komponenten hinter diesen Arten:

   | Komponente | Was es ist |
   |---|---|
   | Bot service | Der Bot selbst. Wird immer installiert. |
   | Config GUI | Der grafische Konfigurationseditor. Empfohlen. |
   | Vosk model | Das Offline-Sprachmodell. Nur im vollen Installer, nicht in der `-slim`-Variante. |

   Auf einer Bot-only-Maschine werden die Einstellungen mit einem Texteditor in `config.json` gepflegt — oder im Editor auf dem eigenen PC, auf eine Kopie gerichtet. Die **.NET-8-*Desktop*-Runtime** wird in jedem Fall installiert, auch bei Bot only: sie ist das eine Paket, das sowohl die Anforderung des Bots als auch die des Editors abdeckt, und die kleinere zu nehmen hieße, die andere Hälfte später nachzuinstallieren.

4. Zielordner wählen. Der Installer sucht vorher nach einer vorhandenen Installation — im eigenen Deinstallationseintrag und, falls der fehlt, in dem Pfad, mit dem der Windows-Dienst registriert ist — und schlägt diesen Ordner vor, mit einem Hinweis auf der Seite, dass er etwas gefunden hat. Behältst du ihn, wird diese Installation an Ort und Stelle aktualisiert und `config.json`, `phrases.json` und `vocabulary.json` bleiben unangetastet; ein anderer Ordner ergibt eine **zweite Kopie**, die der Dienst nicht ausführen würde.
5. Optional *„Install and start as a Windows Service"* ankreuzen. Das geht auch später und bequemer über die GUI — siehe [Kapitel 9](#9-betrieb-als-windows-dienst).

Der Installer bringt alle Laufzeitabhängigkeiten mit und installiert nur, was tatsächlich fehlt: die **.NET 8 Desktop Runtime**, das **Visual C++ Redistributable** (für Vosk) und die **WebView2 Runtime** (für die GUI).

Außerdem legt er eine `config.json` mit den beiden Pfaden an, die er selbst ermitteln kann — beide müssen damit nicht mehr von Hand eingetragen werden:

- **`VoskModelPath`** — wohin er das Sprachmodell gerade installiert hat.
- **`ExternalAudioExePath`** — wo **deine** SRS-Installation liegt. Er fragt zuerst in der Registry nach, wo sich DCS-SimpleRadio-Standalone eingetragen hat, und sucht, falls dort nichts steht, die üblichen Installationsorte ab (beide `Program Files`-Ordner, Benutzerinstallationen sowie Laufwerkswurzel, `Program Files` und `Games` jedes Laufwerks) — zuerst nach `ExternalAudio\DCS-SR-ExternalAudio.exe`, dann nach den älteren Varianten direkt im Ordner und unter `Server\`.

Eine vorhandene `config.json` wird nie überschrieben, eine Reparatur oder ein Update lässt deine Einstellungen also unangetastet. Wird nichts gefunden (SRS noch nicht installiert oder an einem ungewöhnlichen Ort), bleibt das Feld auf seinem Standardwert und lässt sich später mit dem Knopf **Detect SRS installation** auf **CH1 Connection** füllen.

Es gibt zwei Varianten: Die volle enthält das Sprachmodell, die **`-slim`**-Variante nicht und ist wenige MB statt bis zu ~2 GB groß — für Rechner, auf denen bereits ein Modell liegt. Dann muss `VoskModelPath` hinterher von Hand gesetzt werden.

### Eine bestehende Installation aktualisieren

Die neue `Setup.exe` einfach über die alte laufen lassen — vorher deinstallieren ist nicht nötig. Sie erkennt die installierte Version und verhält sich entsprechend:

| Situation | Was passiert |
|---|---|
| **Neuere Version** | Normales Update. Installationsordner und die früher gewählten Komponenten/Aufgaben werden übernommen, also Weiter, Weiter, Fertig. |
| **Gleiche Version nochmal** | Reparatur-Installation. Dasselbe, nur ohne Versionswechsel. |
| **Ältere über eine neuere Version** | Sie sagt es und fragt nach. Ein Nein bricht ab, ohne irgendetwas zu ändern. |

Was ein Update erhält und selbst erledigt:

- **`config.json`, `phrases.json`, `vocabulary.json`, `corrections.json` und `airfield-charts.json` werden nie überschrieben.** Neue Einstellungen aus dem Update ergänzt der Bot beim nächsten Start selbst in deiner vorhandenen `config.json` — mit ihren Standardwerten und nach einer Sicherung in `Backup\`.
- **Der Windows-Dienst wird vor dem ersten Dateikopieren gestoppt und danach wieder gestartet.** Ohne das würde das Update an einer gesperrten `Darkstar.exe` scheitern, denn ein laufender Dienst hält seine eigene Programmdatei offen. Lässt sich der Dienst nicht wieder starten, sagt der Installer das, statt dich raten zu lassen.
- **Eine auf einen alten Pfad zeigende Dienstregistrierung wird repariert** — die vorhandene Registrierung wird entfernt und neu angelegt.
- **Der Konfigurationseditor wird über den Windows-Neustart-Manager behandelt**: Ist er offen, bietet das Setup an, ihn zu schließen, statt an einer gesperrten Datei zu scheitern.

Welcher der drei Fälle vorliegt, steht auf der Seite „Ready to Install", bevor irgendetwas geschrieben wird.

Die Versionsnummer kommt aus dem Build: `.\build-installer.ps1 -Version 1.2` schreibt `1.2` in den Dateinamen, in die Dateieigenschaften der Setup.exe und in den Deinstallationseintrag, den der *nächste* Installer wieder ausliest. Ein Build ohne eigene Versionsnummer ist vom vorherigen nicht zu unterscheiden — also bei jedem Mal hochzählen.


Nach der Installation geht es weiter mit [Kapitel 4](#4-erster-start).

### Für die Piloten: das Funkrad

Alles oben passiert auf dem Server. Ein Pilot, der das Funkrad möchte, installiert stattdessen eine kleine Datei auf seinem eigenen PC: **`DARKSTAR-Wheel-Setup-<Version>.exe`**, die der Serverbetreiber zusammen mit dem Server-Installer baut und weitergibt.

1. Als normaler Benutzer ausführen — es installiert ins eigene Benutzerprofil und fragt nur nach Administratorrechten, wenn die .NET 8 Desktop Runtime fehlt.
2. Auf der Seite *DCS hook* jedes DCS anhaken, mit dem der Pilot fliegt (`DCS`, `DCS.openbeta`, …). Der Hook kommt jeweils nach `Scripts\Hooks`.
3. DCS einmal neu starten. Beim ersten Start öffnet das Rad sein Statusfenster: Es zeigt die Rad-Taste (Rollen) mit einer Lampe, die leuchtet, solange sie gedrückt ist, lernt eine andere Taste oder einen HOTAS-Knopf an und listet, ob der Hook an seinem Platz ist.

Auf dem Server muss die Chat-Brücke eingeschaltet sein — die Anfragen des Rads kommen als Chat an. Einzelheiten, Bedienung und Einstellungen: [8.8](#88-das-funkrad-für-den-pc-des-piloten).

### Den Installer selbst bauen

Nur nötig, um eine neue `Setup.exe` zu erzeugen (für ein Release oder mit einem anderen Sprachmodell). In PowerShell, im Wurzelverzeichnis des Repositorys:

```powershell
.\build-installer.ps1                                        # fragt Schritt für Schritt (Assistent)
.\build-installer.ps1 -VoskModelSize Standard -Version 1.1   # empfohlenes Modell, ~1,8 GB, ohne Fragen
.\build-installer.ps1 -Slim                                  # schlanker Installer, ohne Modell
```

Ohne Parameter gestartet, stellt das Skript sechs Fragen — Version (die nach dem zuletzt gebauten Installer), Sprachmodell, Funkrad, Laufzeit-Downloads, Debug-Symbole, sauberer Neubau — und zeigt dann den Plan und die Kommandozeile, die dasselbe ohne Fragen baut. Ein beliebiger Parameter oder `-NoWizard` überspringt die Fragen.

Das Skript prüft die Voraussetzungen, veröffentlicht Bot, Editor und Funkrad **im Release-Modus**, holt die Abhängigkeits-Installer und das Modell und kompiliert zwei Installer nach `installer\output\`: `DARKSTAR-Setup-<Version>.exe` für den Server und `DARKSTAR-Wheel-Setup-<Version>.exe` für die Piloten (`-SkipWheel` baut nur den ersten). Einzelheiten und alle Optionen: [building-the-installer.md](building-the-installer.md).

### Aus dem Quellcode betreiben

Für die Arbeit am Code, nicht für den reinen Betrieb. Das Setup-Skript installiert .NET 8 SDK, die Visual-Studio-Workloads, die Runtimes und ein Sprachmodell und macht einen Testbuild:

```powershell
.\setup-dev-environment.ps1 -ProjectRoot "C:\pfad\zum\repo" -VoskModelSize Standard
dotnet run --project src/Darkstar.Bot
```

Seine Parameter und der Projektaufbau stehen in [contributing.md](contributing.md).

---

## 4. Erster Start

1. **Konfigurationseditor öffnen.** Er liegt im Startmenü als *D.A.R.K.S.T.A.R. Config Editor* oder als `Darkstar.ConfigEditor.exe` im Installationsordner. Die `config.json` des Bots findet er selbst. Solange noch etwas fehlt, das der Bot braucht, öffnet er mit der **Setup-Checkliste**, die durch die folgenden Schritte führt und zeigt, was erledigt ist.

   *(Du betreibst es aus dem Quellcode? Dann den Bot einmal starten — er legt eine `config.json` neben der EXE an und beendet sich, damit du sie prüfen kannst, bevor sich etwas verbindet.)*

2. **Das Nötigste eintragen:**

   | Einstellung | Kanal in der GUI | Bedeutung |
   |---|---|---|
   | `SrsHost`, `SrsPort` | CH1 Connection | Dein SRS-Server (Standard `127.0.0.1:5002`). |
   | `Coalition` | CH1 Connection | `2` = Blau, `1` = Rot, `0` = Zuschauer. |
   | `ExternalAudioExePath` | CH1 Connection | Pfad zu `DCS-SR-ExternalAudio.exe` im Ordner `ExternalAudio` der SRS-Installation. Wird normalerweise schon vom Installer eingetragen; sonst findet ihn **Detect SRS installation**. |
   | `Radios` | CH4 Radios | Die zu überwachenden Frequenzen, je mit Hotword und Rufzeichen. |
   | `SpeechEngine` | CH5 Speech | `Gemini` (Standard) oder `Whisper`. Mit `Whisper` trägst du eine Modelldatei statt eines API-Keys ein. |
   | `GeminiApiKey` | CH5 Speech | Dein API-Key. |
   | `VoskModelPath` | CH5 Speech | Vom Installer bereits gesetzt; von Hand nur nach einer `-slim`-Installation oder einem Quellcode-Build nötig. |

   Danach **Save changes** — von jeder Datei wird vorher automatisch eine Sicherung angelegt.

3. **Bot starten:** entweder auf **CH2 Service** als Windows-Dienst registrieren (läuft im Hintergrund und nach jedem Neustart), oder zum Testen einfach `Darkstar.exe` mit sichtbarem Konsolenfenster ausführen.

4. **Log prüfen.** Ein gesunder Start zeigt der Reihe nach: geladene Phrasen, aktive Hotword-Erkennung mit deiner Radioliste, „Connecting to SRS server …", „Connected. Waiting for hotword…".

5. **In DCS prüfen:** Der Bot erscheint in der SRS-Clientliste unter `ClientName` (Standard `DARKSTAR`). Auf einer überwachten Frequenz senden, Hotword plus Frage sprechen.

Den Antwortweg kannst du auch ohne Flug einzeln testen:

```
cd "C:\Program Files\DCS-SimpleRadio-Standalone\ExternalAudio"
DCS-SR-ExternalAudio.exe --text="Radio check, loud and clear." --freqs=251.000 --modulations=AM --coalition=2 --port=5002 --name="TEST"
```

Hörst du das in DCS, funktionieren TTS und SRS-Aussendung — alles Verbleibende liegt dann auf der Erkennungsseite.

---

## 5. Konfigurationsreferenz

Der Bot liest drei JSON-Dateien neben seiner EXE. Alle drei werden bei Bedarf mit sinnvollen Vorgaben angelegt, beim Laden geprüft (schlechte Werte erzeugen eine `WARNING`, blockieren aber nie den Start), nach Updates automatisch um neue Felder ergänzt und **vor jeder automatischen Änderung nach `Backup\` gesichert**.

> Eine Referenz gibt es auch in [configuration.md](configuration.md); dieses Kapitel enthält dieselben Inhalte in Lesereihenfolge.

### 5.1 `config.json`

#### Logging

| Feld | Vorgabe | Beschreibung |
|---|---|---|
| `LoggingEnabled` | `true` | Hauptschalter. `false` = es wird überhaupt nichts protokolliert. |
| `DebugLogging` | `false` | Zeichnet ausführliche Ausgaben (UDP-Pakete, rohes JSON, Pegelwerte) in Konsole **und** Datei auf. Standardmäßig aus, weil teuer — aber die letzten 200 ausführlichen Zeilen liegen im Speicher und werden bei einem Fehler automatisch ins Log geschrieben, ein Fehlschlag kommt also weiterhin mit seiner Vorgeschichte. |
| `LogRetentionDays` | `30` | Logdateien, die älter sind, werden gelöscht. `0` = für immer behalten. |
| `LogRetentionMaxMb` | `200` | Hält `logs\` unter dieser Größe, älteste zuerst. `0` = kein Limit. Die drei neuesten Logs werden nie gelöscht — darunter das, in das gerade geschrieben wird. |

#### SRS-Verbindung

| Feld | Vorgabe | Beschreibung |
|---|---|---|
| `SrsHost` | `"127.0.0.1"` | Adresse des SRS-Servers. |
| `SrsPort` | `5002` | Port des SRS-Servers. |
| `ClientName` | `"DARKSTAR"` | Name in der SRS-Clientliste. |
| `ExternalAwacsPassword` | `""` | Nur nötig, wenn der Server `EXTERNAL_AWACS_MODE` mit Passwort verlangt. |

#### Radios

| Feld | Vorgabe | Beschreibung |
|---|---|---|
| `Radios` | `[]` | Die gleichzeitig überwachten Radios. Je Eintrag: `FrequencyHz`, `Modulation` (`"AM"`/`"FM"`), optional `Keyword`, optional `Callsign`, optional `Voice`. |
| `Radios[].Voice` | `""` | TTS-Stimme für die Antworten dieses Radios. Leer = bei einem Tower `TowerVoiceName`, sonst die globale `VoiceName`. Damit klingen mehrere Radios nach mehreren Personen. |
| `Radios[].KeywordVariants` | `[]` | Weitere Schreibweisen für das Hotword dieses Radios. Ein Radio mit eigenem `Keyword` erbt die globalen Varianten **nicht**. |
| `Radios[].AnswerWithoutWakeWord` | `false` | Die Sprechtaste genügt auf diesem Radio — siehe [12.0](#120-die-sprechtaste-genügt). Mit Gemini geht jede Aussendung auf der Frequenz an Google. |
| `TowerPlanFrequencies` | `"VHF"` | Welche Frequenzen erzeugte Tower bekommen: `VHF` oder `UHF`, die eigene des Platzes in DCS aus den [Platzkarten](#platzkarten-buchstaben-und-frequenzen), oder `Invented` (erfunden). |
| `TowerPlanBaseMHz` | `133.000` | Niedrigste **erfundene** Frequenz — für einen Platz, zu dem keine bekannt oder dessen eigene schon belegt ist. |
| `TowerPlanStepMHz` | `0.500` | Abstand zwischen den erzeugten Tower-Frequenzen. |
| `TowerPlanModulation` | `"AM"` | Modulation der erzeugten Tower. |
| `TowerPlanCallsignSuffix` | `"Tower"` | Wird an den Flugplatznamen angehängt, z. B. „Batumi Tower". Leer = nur der Name. |
| `AnnounceFrequenciesEnabled` | `true` | Schreibt die Frequenzen beim Start in die Mission — die einzige Stelle, an der Piloten die erzeugten erfahren. |
| `AnnounceFrequenciesMarkers` | `true` | Ein F10-Marker pro Flugplatz. Die dauerhafte Hälfte. |
| `AnnounceFrequenciesMessage` | `true` | Eine einmalige Bildschirmmeldung beim Start. |
| `AnnounceFrequenciesMessageSeconds` | `20` | Wie lange diese Meldung stehen bleibt. |
| `TuneInGreetingEnabled` | `false` | Begrüßt einen Piloten, der eine der Frequenzen des Bots einstellt. Standardmäßig aus — SRS kennt kein Unicast, es hören also alle auf dieser Frequenz mit. |
| `TuneInGreetingText` | `"{pilot}, {callsign}. {tactical} Say {wakeword} to be heard."` | Was gesagt wird. `{pilot}`, `{callsign}`, `{tactical}` und `{wakeword}` (was man auf diesem Kanal sagt; „my callsign", wo das Rufzeichen das Hotword ist) werden eingesetzt; ein leerer Platzhalter hinterlässt keine Lücke. |
| `TuneInGreetingGapSeconds` | `90` | Mindestabstand zwischen zwei Begrüßungen auf einer Frequenz, damit ein gemeinsam einbuchender Flight eine hört. |
| `TowerCallsEnabled` | `false` | Der Tower meldet sich von selbst nach einem Start („airborne“, Übergabe ans taktische Radio) und einer Landung („welcome back“). Braucht DCS-gRPC; nur an menschliche Piloten, die SRS auf der Tower-Frequenz zeigt. Siehe [7 → Der Tower bemerkt](#der-tower-bemerkt-starts-und-landungen). |
| `TowerDepartureText` | `"{pilot}, {tower}, airborne. {handoff} Good day."` | Nach dem Start gesagt. `{handoff}` = „Contact Overlord on …“, wenn genau ein Radio taktische Anfragen beantwortet. Leer = kein Ruf. |
| `TowerArrivalText` | `"{pilot}, {tower}, welcome back. Vacate the runway when able, taxi to parking."` | Ein paar Sekunden nach der Landung gesagt, nicht nach einem Touch-and-go. Leer = kein Ruf. |
| `FrequencyHz` | `251000000` | Altes Einzelradio in Hz, nur verwendet solange `Radios` leer ist. |
| `Modulation` | `"AM"` | Modulation des alten Einzelradios. |

```json
"Radios": [
  { "FrequencyHz": 251000000, "Modulation": "AM", "Keyword": "Overlord", "Callsign": "Overlord" },
  { "FrequencyHz": 127500000, "Modulation": "AM", "Keyword": "Texaco",   "Callsign": "Texaco" }
]
```

Jedes Radio reagiert **ausschließlich** auf sein eigenes Hotword, außer sein `AnswerWithoutWakeWord` ist an. Leere `Keyword`/`Callsign` fallen auf die globalen Werte `VoskKeyword`/`BotCallsign` zurück — bei einem Tower auf `TowerKeyword` („ATC").

#### Identität des Bots

| Feld | Vorgabe | Beschreibung |
|---|---|---|
| `BotCallsign` | `"Overlord"` | Rufzeichen, mit dem sich der Bot meldet (global, pro Radio überschreibbar). |
| `PlayerNameCallsignSeparator` | `"\|"` | Schneidet das Rufzeichen aus dem SRS-Namen: `Enfield 1-1 \| maverick` → der Bot sagt „Enfield 1-1“. `/`, `\`, `:`, `;`, `~` gehen auch; `-` nie (das gehört zu `1-1`). Squadron-Tags wie `[ISAF]` werden entfernt und nie vorgelesen. |
| `Radios[].AnswerTacticalRequests` | `null` | Ob dieses Radio taktische Anfragen beantwortet. `null` = dem globalen Schalter folgen. |
| `Radios[].AnswerAirfieldRequests` | `null` | Dasselbe für Bahn-/ATIS-Anfragen. So entsteht eine Tower-Frequenz. |

Vor der Sprachausgabe werden Bindestriche durch Leerzeichen ersetzt, damit „1-1“ als „one one“ und nicht als „eleven“ gesprochen wird.

#### Koalitionssicherheit

| Feld | Vorgabe | Beschreibung |
|---|---|---|
| `Coalition` | `2` | Eigene Seite: `0` = Zuschauer, `1` = Rot, `2` = Blau. |
| `RestrictToOwnCoalition` | `false` | `true` = Anfragen der gegnerischen Koalition werden vollständig ignoriert (gar keine Antwort). Unbekannte/Zuschauer werden weiterhin beantwortet. |

#### Hotword und Aufnahme

| Feld | Vorgabe | Beschreibung |
|---|---|---|
| `VoskModelPath` | `""` | Ordner des entpackten Vosk-Modells. Ohne ihn greift ein reiner Lautstärke-Platzhalter, der keine Wörter erkennt. |
| `VoskKeyword` | `"computer"` | Globales Hotword für Radios ohne eigenes. |
| `VoskKeywordVariants` | `[]` | Weitere Schreibweisen, die ebenfalls als Hotword gelten — dafür, wie der Erkenner es wirklich hört, z. B. `["oberlord"]` für `"Overlord"`. Leerzeichen brauchen keinen Eintrag: `over lord` wird immer akzeptiert. Aus einer Messung füllen, nicht raten: siehe [12.5](#125-akzent-akzeptieren-wie-das-wort-wirklich-ankommt). |
| `TowerKeyword` | `"ATC"` | Hotword aller Tower (Flugplatz-Anfragen an, Taktik aus), die kein eigenes setzen. Ersetzt dort das globale. Leer = das globale. Siehe [7 → Hotword und Stimme der Tower](#hotword-und-stimme-der-tower). |
| `TowerKeywordVariants` | `[]` | Weitere Schreibweisen von `TowerKeyword`. |
| `HotwordAudioFilter` | `"LowPass"` | Audio-Aufbereitung vor Vosk. `"Average"` ist der alte Weg, nur zum Vergleich — siehe [Kapitel 12](#12-hotword-genauigkeit). |
| `HotwordAutoGain` | `false` | Leise Piloten für die Erkennung verstärken. Standardmäßig aus; kann Fehlauslösungen verursachen. |
| `HotwordSecondLook` | `true` | Eine Aussendung ohne Hotword noch einmal durchgehen und dabei auf nichts anderes hören — siehe [12.3b](#123b-ein-zweiter-blick-auf-verpasste-rufe). |
| `SaveRecordings` | `false` | Jede Aussendung nach `recordings\` speichern, um die Genauigkeit zu messen. |
| `RecordingRetentionDays` | `7` | Aufnahmen, die älter sind, werden gelöscht. `0` = für immer behalten. |
| `RecordingRetentionMaxMb` | `500` | Hält `recordings\` unter dieser Größe, älteste zuerst. `0` = kein Limit. |
| `SilenceFramesToStopRecording` | `50` | Stille 20-ms-Frames, die eine Aufnahme beenden (50 = 1 Sekunde). |
| `PreRollSeconds` | `2.0` | Sekunden Audio, die vor dem Hotword gepuffert und der Aufnahme vorangestellt werden, damit der Anfang nicht fehlt. |
| `HotwordEnergyThreshold` | `2000` | Nur für den Platzhalter-Detektor (kein Vosk-Modell). |
| `HotwordConsecutiveFramesNeeded` | `5` | Nur für den Platzhalter-Detektor. |

Das Schlüsselwort wird als **ganzes Wort** verglichen, Groß-/Kleinschreibung spielt keine Rolle.

#### Transkription und Antworten (Google Gemini)

| Feld | Vorgabe | Beschreibung |
|---|---|---|
| `GeminiApiKey` | `""` | API-Key. Ohne ihn gibt es keine Transkription. |
| `GeminiModel` | `"gemini-3.5-flash-lite"` | Modell für den kombinierten Transkriptions- und Antwortaufruf. Flash-Lite-Varianten haben das höchste Freikontingent. |
| `GeminiFallbackModel` | `""` | Optionales Zweitmodell, wenn das erste dauerhaft scheitert (z. B. Kontingent erschöpft). |
| `GeminiMaxRetries` | `2` | Wiederholungen pro Modell bei vorübergehenden Fehlern (429/500/502/503/504). |
| `GeminiRetryDelayMs` | `1000` | Wartezeit zwischen Wiederholungen. |

Transkription und Antwort sind ein einziger API-Aufruf — das halbiert den Kontingentverbrauch gegenüber getrennten Aufrufen.

#### Stattdessen lokal transkribieren (Whisper)

| Feld | Vorgabe | Beschreibung |
|---|---|---|
| `SpeechEngine` | `"Gemini"` | `Gemini` transkribiert und antwortet in einem Aufruf. `Whisper` transkribiert auf dieser Maschine. |
| `WhisperModelPath` | `""` | Die ggml-Modelldatei, z. B. `models\ggml-small.en.bin`. Ein Ordner mit genau einer `ggml-*.bin` wird auf diese Datei aufgelöst. |
| `WhisperLanguage` | `"en"` | ISO-Code oder `auto`. Englisch als Vorgabe, denn Funkphraseologie ist Englisch, egal was die Crew spricht. |

> **Ein unbrauchbares Modell hält den Bot an, statt auf Gemini zurückzufallen** — wer Whisper wählt, will Key, Datenverkehr oder Internet vermeiden. Die Startprüfung nennt die Datei und was zu tun ist.

**Whisper transkribiert nur.** Alles oberhalb der letzten Stufe der Antwortkette braucht lediglich das Transkript und bleibt unberührt: Radio Check, Missionsdaten-Calls, Flugplatz-Calls, die Weiterleitung, `phrases.json`. Die frei formulierte Antwort ist das Einzige, was ein Sprachmodell braucht — mit Whisper wird daraus `FallbackResponse`.

**Das Skript liegt auf GitHub, die Modelle nicht.** [`models\download-ggml-model.cmd`](https://github.com/ggml-org/whisper.cpp/blob/master/models/download-ggml-model.cmd) aus dem whisper.cpp-Repository holt sie von [Hugging Face](https://huggingface.co/ggerganov/whisper.cpp). `tiny.en` 75 MB, `base.en` 142 MB, `small.en` 466 MB, `medium.en` 1,5 GB — jeweils etwa das Doppelte an Arbeitsspeicher zur Laufzeit.

**Auf CH5 *Check the model* drücken**, statt dem Pfad zu vertrauen. Der Fehler, der wirklich passiert, ist nicht die fehlende, sondern die halbe Datei — die Prüfung liest daher Größe und die ersten vier Bytes: unter 20 MB kann kein Modell sein, und die Datei muss mit der ggml-Kennung beginnen. Ein abgebrochener Download und eine als `.bin` gespeicherte HTML-Fehlerseite bestehen beide ein bloßes „existiert die Datei" und werden beide erkannt.

> **Vorher die Maschine prüfen.** Die Whisper-Runtime braucht **Windows 11 oder Server 2022** und eine CPU mit AVX2 — ein DCS-Server auf Server 2019 oder Windows 10 kann sie nicht ausführen.

Das Hotword macht in beiden Fällen weiterhin Vosk.

#### Die beiden Varianten im Vergleich

|  | **Online** (Standard) | **Offline** |
|---|---|---|
| `SpeechEngine` | `Gemini` | `Whisper` |
| Braucht | einen API-Key | eine Modelldatei auf der Platte |
| Transkription | geht an Google | auf dieser Maschine |
| Frei formulierte Antworten | ja | nein — stattdessen `FallbackResponse` |
| Kosten | Freikontingent, danach pro Zeichen | Rechenzeit |
| Tageskontingent | ja | nein |
| Hotword | Vosk, lokal | Vosk, lokal |
| Missionsdaten, Flugplatz-Calls, `phrases.json` | identisch | identisch |

**Die Engine umzustellen ist nicht die ganze Arbeit**, wenn es um Offline geht. Zwei weitere
Einstellungen gehen unabhängig davon ins Netz und überleben jeden naheliegenden Schalter:

- **Discord-Benachrichtigungen** (`DiscordEnabled`) melden Start, Stopp und Verbindungswechsel an
  einen Webhook. Kein Pilotenaudio, keine Transkripte — aber Datenverkehr.
- **Cloud-Sprachausgabe** — `--azureCredentials` oder `--googleCredentials` in
  `ExternalAudioExtraArgs` schickt den *Text* jeder Antwort zum Sprechen an Azure oder Google. Das
  ist die Versteckte: ein Flag in einer freien Zeichenkette, keine Einstellung mit sprechendem
  Namen.

Du musst das nicht selbst zusammensuchen. Jeder Start schreibt eine `[Privacy]`-Zeile, die nennt,
was mit den aktuellen Einstellungen ins Internet geht, und eine Zeile je Posten. Wenn nichts
hinausgeht, steht das dort:

```
[Privacy] Nothing in this configuration reaches the internet: transcription, the wake word and
          the replies all run on this machine.
```

SRS und DCS-gRPC werden bewusst nicht mitgezählt — beides sind Dienste, die du selbst betreibst,
meist auf demselben Rechner.

#### Feste Phrasen

| Feld | Vorgabe | Beschreibung |
|---|---|---|
| `RestrictToKnownPhrases` | `true` | `true` = der Bot beantwortet **nur** Trigger aus `phrases.json`, alles andere bekommt `FallbackResponse`. `false` = Unbekanntes beantwortet Gemini frei. |
| `FallbackResponse` | `"Sorry, cannot answer that for you."` | Antwort, wenn nichts passt. |

#### Antwort-Audio

| Feld | Vorgabe | Beschreibung |
|---|---|---|
| `ExternalAudioExePath` | `C:\Program Files\DCS-SimpleRadio-Standalone\ExternalAudio\DCS-SR-ExternalAudio.exe` | Das SRS-Werkzeug für die Aussendung. Wird vom Installer aus der tatsächlichen SRS-Installation übernommen; **Detect SRS installation** auf CH1 sucht ihn jederzeit erneut. |
| `VoiceName` | `""` | TTS-Stimme für jedes Radio, das keine eigene setzt, z. B. `"Microsoft David Desktop"`. Leer = was ExternalAudio selbst wählt. **List available voices** auf CH4 oder CH5 drücken, oder `DCS-SR-ExternalAudio.exe --help` aufrufen. Ein Name, der mit `piper:` beginnt, spricht mit Piper. Siehe [7 → Verschiedene Stimmen](#verschiedene-stimmen-pro-radio). |
| `TowerVoiceName` | `""` | TTS-Stimme aller Tower, die keine eigene setzen. Leer = `VoiceName`. |
| `PiperLengthScale` | `0.9` | Pipers Tempo: 1 = das eigene der Stimme, kleiner = schneller. Begrenzt auf 0.5–1.5. |
| `ExternalAudioExtraArgs` | `""` | Zusätzliche Argumente für jede Aussendung, für Optionen, die der Bot nicht selbst setzt. Ob deine SRS-Version einen Parameter fürs Sprechtempo hat und wie er heißt, hängt von der Version ab — in `--help` nachsehen und hier eintragen (z. B. `--speed=-1`). |

#### Zwischenansage bei langsamer Antwort

| Feld | Vorgabe | Beschreibung |
|---|---|---|
| `AckEnabled` | `false` | Hauptschalter für die Zwischenansage. |
| `AckAfterSeconds` | `4.0` | Wie lange der Bot schweigen darf, gezählt **ab dem Hotword**. Ist die echte Antwort früher fertig, wird nichts gesendet. |
| `AckMessage` | `"{pilot}, this is {callsign}, message received, standby."` | `{pilot}` = Rufzeichen des Piloten, `{callsign}` = Rufzeichen dieses Radios. Ist der Pilot unbekannt, entfällt `"{pilot}, "` automatisch. |

#### Rate-Limit pro Pilot

| Feld | Standard | Beschreibung |
|---|---|---|
| `RateLimitMaxRequests` | `6` | Anfragen, die ein Pilot pro Fenster stellen darf. `0` schaltet das Limit ab. |
| `RateLimitWindowSeconds` | `120` | Länge des gleitenden Fensters. |
| `RateLimitReply` | `"{pilot}, standby, working other traffic."` | Wird **einmal** gesagt, wenn ein Pilot darüber liegt. `{pilot}` und `{seconds}` werden eingesetzt. Leer = nichts sagen, nicht empfohlen. |

Jede Aussendung kostet einen Gemini-Aufruf und belegt die Frequenz, solange die Antwort gesprochen wird. Ein Pilot, der das Weckwort in Dauerschleife sagt — aus Langeweile, aus Ärger über eine Fehlerkennung, oder mit klemmender Sendetaste, die ihm Cockpitgeräusch einspeist — kann damit das Kontingent für alle verbrauchen und gleichzeitig den Kanal blockieren. Keiner der beiden Ausfälle sieht nach dem Piloten aus, der ihn verursacht hat.

Es ist ein **gleitendes Fenster**, keine Pause nach jedem Aufruf: drei Fragen in kurzer Folge und danach zehn ruhige Minuten werden nie gebremst. Eine abgelehnte Aussendung wird **nicht mitgezählt**, ein Pilot kann seine eigene Wartezeit also nicht durch weitere Versuche verlängern — ein Limit, das zur Sperre wird, war nicht gemeint. Die Ablehnung wird einmal gesprochen, danach schweigt der Bot, weil Wiederholen genau die Frequenz belegen würde, die das Limit schützt. Beide Fälle stehen im Log, damit eine Beschwerde über „ignoriert werden" eine Spur hat.


Der Bot funkt nie dazwischen: Läuft die Zeit ab, während der Pilot noch sendet, geht die Ansage direkt nach dessen Übertragung raus. Ansage und Antwort können sich nie überlappen.

#### DCS-gRPC-Verbindung

| Feld | Vorgabe | Beschreibung |
|---|---|---|
| `DcsGrpcEnabled` | `false` | Hauptschalter für alles, was Live-Missionsdaten liest. |
| `DcsGrpcAddress` | `"http://127.0.0.1:50051"` | Adresse des DCS-gRPC-Servers, inklusive Schema. |
| `DcsGrpcApiKey` | `""` | DCS-gRPC 0.7.x hat keine eigene Authentifizierung — leer lassen, außer du betreibst es hinter einem Proxy, der einen Schlüssel verlangt. |
| `DcsInstallFolder` | `""` | Die DCS-Installation auf dem Rechner des Bots, für die Rollnetze unter `Mods\terrains`. Leer = automatisch gefunden (Chat-Bridge-Hook, Registry, Steam, übliche Ordner). Siehe [7 → Rollnetze](#rollnetze-woher-die-wege-kommen). |

#### Taktische Antworten

| Feld | Vorgabe | Beschreibung |
|---|---|---|
| `DcsIntelEnabled` | `false` | Hauptschalter. Braucht zusätzlich `DcsGrpcEnabled`. |
| `DcsIntelContactSource` | `"AwacsThenMissionData"` | `AwacsThenMissionData`, `AwacsOnly` (God's Eye aus) oder `MissionDataOnly`. Siehe [Kapitel 8.3](#83-taktische-antworten-aktivieren). |
| `DcsIntelAwacsUnitName` | `""` | Missionseditor-Name der Einheit, deren Sensoren bestimmen, was gemeldet werden darf. Leer = God's Eye, sofern der Modus es erlaubt. Fehlt die Einheit in der Mission, steht das **einmal** im Log; danach sucht der Bot sie still alle 60 s wieder und meldet einmal, wenn sie auftaucht. |
| `DcsIntelMaxRangeNm` | `120` | Weiter entfernte Kontakte werden nicht gemeldet. `0` = keine Grenze. |
| `DcsIntelMaxGroups` | `3` | Gruppen pro Picture-Meldung, bevor der Rest zusammengefasst wird. |
| `DcsIntelMagneticBearings` | `true` | Magnetische statt rechtweisende Peilungen (das, was der Pilot am Instrument abliest). |
| `DcsIntelIncludeHelicopters` | `true` | Feindliche Hubschrauber einbeziehen. |
| `DcsIntelLiveUnitStream` | `true` | Das Lagebild über den Einheiten-Stream von DCS-gRPC aktuell halten, statt die Mission bei jeder Anfrage und jedem Threat-Circle-Durchlauf abzufragen — schnellere Antworten, weniger Last für den Server. Solange der Stream startet oder ausgefallen ist, fragt der Bot wie bisher pro Anfrage. Nicht bei `AwacsOnly`. |
| `DcsIntelLiveUnitPollSeconds` | `2` | Wie oft DCS-gRPC bewegte Flugzeuge für den Stream abfragt, 1 bis 10 s; geparkte mindestens alle 10 s. |
| `DcsIntelSayContactType` | `true` | Flugzeug- bzw. Helikoptertyp ansagen. DCS-Variantensuffixe werden entfernt (`F-16C_50` → `F-16C`); eine Gruppe mit mehreren Typen wird als „mixed, lead <Typ>“ gemeldet. |
| `DcsIntelSlowSpeech` | `true` | Bremst die Zahlen aus: Komma zwischen den Ziffern einer Peilung, Entfernungen/Höhen/Anzahlen als Wörter ausgeschrieben. Aus = knappere, schnellere Formulierung. |
| `DcsIntelTimeoutSeconds` | `5` | Zeitlimit je Missionsdaten-Abfrage. |
| `DcsIntelBogeyDopeTriggers` | `["bogey dope", "bogie dope", "bogey dobe", "boogie dope", "nearest bandit", "closest contact"]` | Werden ohne Rücksicht auf Groß-/Kleinschreibung irgendwo im Transkript gesucht. Die absichtlichen Verhörer fangen typische Erkennungsfehler ab. |
| `DcsIntelPictureTriggers` | `["picture", "request picture", "say picture"]` | |
| `DcsIntelThreatTriggers` | `["threat check", "any threats", "threats", "thread check", "any threads", "threads"]` | |
| `DcsIntelBullseyeTriggers` | `["bullseye"]` | Erzwingt das Bullseye-Format statt BRAA. |
| `DcsIntelAlphaCheckTriggers` | `["alpha check", "position check", "say my position"]` | Gibt die *eigene* Position des Anrufers vom Bullseye aus zurück. |
| `DcsIntelNoPositionReply` | `"Negative, no radar contact on you."` | Alpha Check, Declare vom eigenen Flugzeug, Spike oder Divert, wenn der Anrufer keiner Einheit zugeordnet werden kann — meist ein Namensunterschied. |
| `DcsIntelDeclareTriggers` | `["declare"]` | *„Declare bullseye zero three zero for four five."* Hostile, friendly, furball oder clean — siehe [7 → Declare und Spike](#declare-und-spike). |
| `DcsIntelDeclareNoPointReply` | `"Say declare with bullseye bearing and range."` | Aus der Übertragung ließen sich keine Peilung und Entfernung lesen. |
| `DcsIntelSpikeTriggers` | `["spike", "spiked", "nails"]` | *„Spike two seven zero."* Was auf dieser Peilung liegt, inklusive **buddy spike**. |
| `DcsIntelSpikeNoBearingReply` | `"Say your spike bearing."` | Die Übertragung enthielt keine Peilung. |
| `DcsIntelSayAgainTriggers` | `["say again", "repeat last", "repeat that"]` | Wiederholt die letzte Antwort an diesen Piloten. Auf jedem Radio, ohne jede DCS-Verbindung. |
| `DcsIntelNothingToRepeatReply` | `"Negative, nothing to repeat."` | Für diesen Piloten liegt nichts vor. |
| `DcsIntelCheckInTriggers` | `["check in", "checking in", "on station"]` | Auf Station kommen. |
| `DcsIntelCheckOutTriggers` | `["check out", "checking out", "off station", "returning to base"]` | Station verlassen; beendet außerdem den Threat Circle dieses Piloten auf diesem Radio. |
| `DcsIntelCheckInReply` | `"{pilot}, radar contact, cleared into the area."` | `{pilot}` ist der Name des Anrufers. |
| `DcsIntelCheckOutReply` | `"{pilot}, radar service terminated, good day."` | |
| `DcsIntelCheckInGatesCalls` | `false` | Beschränkt die **unaufgeforderten** Ansagen des Bots — die Threat-Circle-Warnungen — auf eingecheckte Piloten. Standardmäßig aus, damit niemand eine Warnung verliert, nur weil er die Phrase nicht kennt. |
| `DcsIntelFriendlyPositionEnabled` | `false` | Einem Piloten sagen, wo ein anderer **menschlicher Spieler** seiner Seite ist. Standardmäßig aus — siehe [7 → Wo ist jemand](#wo-ist-jemand). |
| `DcsIntelFriendlyPositionTriggers` | `["where is", "where's", "position of", "say position of", "posit on", "locate"]` | Was auf die Phrase folgt, gilt als das gefragte Flugzeug. |
| `DcsIntelFriendlyNotFoundReply` | `"Negative, no contact on {pilot}."` | Genannter Pilot nicht gefunden. `{pilot}` ist der Name, wie er gesagt wurde. |
| `DcsIntelFriendlyNoNameReply` | `"Say again, which aircraft?"` | Die Anfrage nannte niemanden („where is he?"). |
| `DcsIntelFriendlyNoCoalitionReply` | `"Negative, unable to identify your coalition."` | Die Seite des Anrufers war nicht bestimmbar, die Anfrage wird abgelehnt. |
| `DcsIntelFriendlySayHeading` | `true` | Den Kurs des Freundes mitansagen — die halbe Information für einen Rejoin. |
| `Radios[].AnswerFriendlyPositionRequests` | `null` | Dreiwertig wie die anderen zwei Rollen: `null` folgt dem globalen Schalter. |
| `DcsTargetEnabled` | `false` | Piloten die Koordinaten eines **Bodenziels** geben, das die Mission markiert, oder einer SAM-Stellung. Standardmäßig aus — siehe [7 → Hochwertige Bodenziele](#hochwertige-bodenziele). |
| `DcsTargetTriggers` | `["high value target", "hvt", "ground target", "target near", "sam site near"]` | Um den Anrufer herum, außer der Ruf nennt einen Wegpunkt oder die Route. |
| `DcsTargetRouteTriggers` | `["on my route", "along my route", "on route", "on my flight plan"]` | Im selben Ruf gesagt: stattdessen entlang des ganzen Flugplans. |
| `DcsTargetNamePrefixes` | `["HVT-", "HVT_", "HVT "]` | So benannte Bodengruppen und statische Objekte sind Ziele; der Rest des Namens wird angesagt. |
| `DcsTargetIncludeSamSites` | `true` | Jede Gruppe mit dem Starter eines bekannten SAM-Systems zählt, mit oder ohne Präfix. |
| `DcsTargetExtraSamTypes` | `[]` | Weitere Starter als `"DCS-Typ=NATO-Name=Reichweite in NM"` — für Asset-Packs. |
| `DcsTargetNearMeRadiusNm` | `30` | Wie weit um den Anrufer gesucht wird. |
| `DcsTargetNearWaypointRadiusNm` | `10` | Wie weit um einen Wegpunkt gesucht wird. |
| `DcsTargetCoordinateFormats` | die gängigen Module (siehe 7) | `"DCS-Typ=DMS|DDM|MGRS"`: das Format, das das Navigationssystem des Musters annimmt. |
| `DcsTargetDefaultCoordinateFormat` | `"DDM"` | Für Muster, die nicht in der Liste stehen. |
| `DcsTargetSendText` | `true` | Die Koordinaten als Bildschirmtext, nur für den fragenden Flight. |
| `DcsTargetMarkOnMap` | `true` | Eine schreibgeschützte F10-Kartenmarkierung auf dem Ziel, nur für den fragenden Flight. |
| `DcsTargetNoneReply` | `"Negative, no high value ground targets known there."` | Nichts im Umkreis. |
| `DcsTargetNoRouteReply` | `"Unable, your flight plan is not available."` | Kein Flugplan für die Gruppe des Anrufers — oder `evalEnabled = false` am DCS-gRPC-Server. |
| `DcsIntelNoContactsReply` | `"Picture clean."` | Wenn nichts auf die Filter passt. |
| `UnintelligibleReply` | `"Say again, your last was unreadable."` | Wird gesagt, wenn nichts Verständliches transkribiert wurde — statt eine Anfrage zu erraten. |
| `SpeechMissionHints` | `true` | Der Spracherkennung sagen, welche Namen sie wahrscheinlich hört: die Rufzeichen des Bots, die Piloten auf SRS, die Flugplätze der Mission. Nur Namen, nie eine Anfrage. Gemini und Whisper. Siehe Kapitel 7, „Wenn der Bot nicht sicher ist“. |
| `ConfirmUnclearRequests` | `true` | Nur Gemini: nachfragen („did you request bogey dope?“), statt eine nicht klar gehörte Anfrage zu beantworten – oder eine, die gemeint, aber nicht gesagt wurde. Ausgeführt nach „affirm“ innerhalb von 30 s. |
| `ConfirmUnclearReply` | `"Say again, did you request {call}?"` | Die Rückfrage. `{call}` = die Anfrage in Worten. |
| `ConfirmAffirmTriggers` | `["affirm", "affirmative", "correct", "that's correct", "yes"]` | Wörter, die mit Ja antworten – nach dem Hotword: *„Overlord, affirm“*. |
| `ConfirmNegativeTriggers` | `["negative", "disregard", "no"]` | Wörter, die mit Nein antworten. |
| `ConfirmDisregardReply` | `"Copy, disregard."` | Die Antwort auf ein Nein. |
| `ReadBackRequests` | `true` | Antworten aus Missionsdaten beginnen mit der Anfrage: *„Bogey dope. Bogey, BRAA …“*. |
| `CorrectTranscripts` | `true` | Das Transkript korrigieren, bevor irgendetwas es liest: Funkwörter in der Schreibweise der Spracherkennung („bogie“, „A T I S“) und Wörter, die ein, zwei Buchstaben neben einem Rufzeichen auf SRS liegen („Mobeus“ → „Mobius“). Anfragewörter werden nie verändert. `corrections.json` (5.4) gilt so oder so. |
| `WrongChannelReply` | `"Contact {callsign} on {frequency}."` | Weiterleitung, wenn eine Anfrage auf einem Radio landet, das sie nicht bedient. Leer = keine Weiterleitung. |
| `DcsIntelUnavailableReply` | `"Negative, no tactical data available at this time."` | Wenn die Missionsdaten gar nicht lesbar sind. |
| `DcsAirfieldEnabled` | `false` | „runway in use"/ATIS beantworten. Für den Bahn-Teil `evalEnabled = true` am DCS-gRPC-Server nötig — siehe [8.4](#84-bahn-in-benutzung-und-atis). |
| `DcsAirfieldRunwayTriggers` | siehe [8.4](#84-bahn-in-benutzung-und-atis) | Phrasen nur für die Bahn. |
| `DcsAirfieldAtisTriggers` | siehe [8.4](#84-bahn-in-benutzung-und-atis) | Phrasen für den vollen Bericht. Wird zuerst geprüft. |
| `DcsAirfieldPressureUnit` | `"Both"` | `Both` / `Hectopascals` / `InchesHg`. |
| `DcsAirfieldAtFieldNm` | `5` | Innerhalb dieser Entfernung entscheidet die Position des Piloten den Platz — kein Name nötig. |
| `DcsAirfieldMaxDistanceNm` | `60` | Darüber fragt der Bot nach, welcher Platz gemeint ist. |
| `DcsAirfieldVectorTriggers` | `["vector to nearest", "nearest airfield", "closest airfield", "divert", "vector home"]` | Irgendwo landen: Peilung, Entfernung und Platzhöhe. Wird **vor** den ATIS- und Bahn-Auslösern geprüft. |
| `DcsAirfieldVectorCount` | `2` | Wie viele Plätze ein Divert-Call anbietet. |
| `DcsAirfieldNoVectorReply` | `"Negative, no airfield in range."` | Der nächste Platz liegt jenseits von `DcsAirfieldMaxDistanceNm`. |
| `DcsAirfieldUnknownReply` | `"Say the airfield you want conditions for."` | Aus Position und Name ließ sich kein Platz ermitteln. |
| `DcsAirfieldUnavailableReply` | `"Negative, no airfield data available at this time."` | Die Flugplatzdaten waren gar nicht lesbar — meist `evalEnabled = false` auf dem DCS-gRPC-Server, siehe [8.4](#84-bahn-in-benutzung-und-atis). |
| `DcsTaxiEnabled` | `true` | Rollanfragen beantworten, zusammen mit `DcsAirfieldEnabled` — siehe [Rollanweisungen](#rollanweisungen). |
| `DcsTaxiSayHoldingPoint` | `true` | *„Holding point Alpha“*, wo die Platzkarten klären, welcher es ist — siehe [Platzkarten](#platzkarten-buchstaben-und-frequenzen). |
| `DcsTaxiRequestTriggers` | `["request taxi", "ready to taxi", "taxi to runway", "taxi clearance"]` | Zum Rollhalteort der Bahn in Benutzung. |
| `DcsTaxiParkingTriggers` | `["taxi to parking", "taxi to the ramp", "taxi to ramp", "request parking"]` | Zum nächsten freien Abstellplatz. Vor den Taxi-Phrasen geprüft. |
| `DcsTaxiSayAgainTriggers` | `["say again taxi", "repeat taxi"]` | Die letzte Rollanweisung noch einmal. Vor allen anderen Flugplatz-Calls und vor dem allgemeinen *say again* geprüft. |
| `DcsTaxiNotOnFieldReply` | `"Negative, taxi instructions are for aircraft on the ground at an airfield."` | Aus der Luft gefragt, oder fern jedes Platzes. |
| `DcsTaxiNoAircraftReply` | `"Unable to find your aircraft, say your callsign."` | Das Flugzeug war nicht zu finden, es gibt also keinen Startpunkt. |
| `DcsTaxiNothingToRepeatReply` | `"Negative, no taxi instructions on file for you."` | *Say again taxi* ohne Anweisung in den letzten zwanzig Minuten. |

#### Threat Circle (stehende Überwachung)

| Feld | Vorgabe | Beschreibung |
|---|---|---|
| `DcsIntelThreatCircleEnabled` | `true` | Hauptschalter (braucht `DcsIntelEnabled`). |
| `DcsIntelThreatCircleDefaultRadiusNm` | `40` | Radius, wenn der Pilot keinen nennt. |
| `DcsIntelThreatCircleMaxRadiusNm` | `150` | Obergrenze für einen angeforderten Radius. |
| `DcsIntelThreatCirclePollSeconds` | `15` | Sekunden zwischen zwei Durchläufen. Ein Durchlauf liest die feindlichen Flugzeuge einmal für alle Kreise, dazu je Kreis das eigene Flugzeug. |
| `DcsIntelThreatCircleDurationMinutes` | `30` | Automatisches Ende. |
| `DcsIntelThreatCircleMaxActive` | `8` | Gleichzeitig laufende Kreise. |
| `DcsIntelThreatCircleMaxAlertsPerSweep` | `2` | Warnungen pro Kreis und Durchlauf; der Rest folgt später. |
| `DcsIntelThreatCircleMergedCalls` | `true` | *„Merged"*, wenn ein feindlicher Jet in die Merged-Reichweite kommt. Einmal pro Kontakt, höchstens alle 30 s, nie bei Hubschraubern. |
| `DcsIntelThreatCircleMergedRangeNm` | `3` | Die Merged-Reichweite, 0,5 bis 10 NM. |
| `DcsIntelThreatCircleCloseRangeNm` | `10` | Mit einem feindlichen Jet so nah wird der Kreis im Nahbereichstakt abgefragt. |
| `DcsIntelThreatCircleClosePollSeconds` | `3` | Dieser Takt, 2 bis 60 s — bei den normalen 15 s fällt ein Merge zwischen zwei Durchläufe. |
| `DcsIntelThreatCircleFadedCalls` | `true` | *„Faded"*, wenn ein Kontakt, vor dem gewarnt wurde, vom Schirm verschwindet. |
| `DcsIntelThreatCircleFadedSeconds` | `30` | Wie lange er weg sein muss, 10 bis 600 s. |
| `DcsIntelThreatCircleSplashCalls` | `true` | *„Splash one …"*, wenn so ein Kontakt zerstört wird, *„Good kill, splash one …"*, wenn der Pilot selbst ein feindliches Flugzeug abgeschossen hat. |
| `DcsIntelThreatCircleTriggers` | `["threat circle", "threat ring", "set threat circle", "thread circle", "thread ring", "set thread circle"]` | Startphrasen. |
| `DcsIntelThreatCircleCancelTriggers` | `["cancel threat circle", "stop threat circle", "threat circle off", "cancel threat ring", "cancel thread circle", "stop thread circle", "thread circle off", "cancel thread ring"]` | Abbruchphrasen. |
| `DcsIntelThreatCircleNoPilotReply` | `"Unable to set the threat circle, cannot locate your aircraft."` | |
| `DcsIntelThreatCircleBusyReply` | `"Unable, too many threat circles active at the moment."` | |
| `DcsIntelThreatCircleCancelledReply` | `"Threat circle cancelled."` | |
| `DcsIntelThreatCircleNoneActiveReply` | `"No threat circle active for you."` | |


#### Discord-Benachrichtigungen

| Feld | Vorgabe | Beschreibung |
|---|---|---|
| `DiscordEnabled` | `false` | Hauptschalter, standardmäßig aus. |
| `DiscordWebhookUrl` | `""` | Webhook für die fünf Statusmeldungen: Start (mit den überwachten Frequenzen), Herunterfahren, fehlgeschlagener Start mit Begründung, unerwarteter Abbruch mit Fehler sowie Verbindungsverlust und -wiederkehr. In Discord unter *Kanaleinstellungen → Integrationen → Webhooks* anlegen. |

### 5.2 `phrases.json`

Feste Trigger-/Antwortpaare. Taucht ein Trigger irgendwo im transkribierten Text auf (unabhängig von Groß-/Kleinschreibung), wird seine Antwort wörtlich verwendet statt einer generierten. Der erste Treffer gewinnt.

```json
[
  { "Trigger": "radio check", "Response": "Radio check, loud and clear, five by five." },
  { "Trigger": "status",      "Response": "All systems nominal." },
  { "Trigger": "request rtb", "Response": "Copy, cleared to RTB." }
]
```

Der Transkriptionsaufruf findet trotzdem statt — der erkannte Text ist ja die Grundlage für den Trigger-Vergleich; ersetzt wird nur die *Antwort*.

**Ein Eintrag `radio check` wird nicht mehr standardmäßig angelegt**, weil der Bot das inzwischen selbst beantwortet — und dabei sagen kann, ob er dich auf dem Radar hat, was eine feste Phrase nicht wissen kann. Ein vorhandener Eintrag in deiner `phrases.json` hat weiterhin Vorrang, ein Update ändert also niemals einen Wortlaut, den du selbst gewählt hast. Lösche den Eintrag, wenn du das eingebaute Verhalten möchtest.

#### Wo ist jemand

*„Overlord, Punch 1-1, where is Springfield 2-1?"* → *„Springfield 2 1, bearing 040, 25 miles, 18 thousand, heading 090."*

**Standardmäßig aus** (`DcsIntelFriendlyPositionEnabled`, CH8) — und das ist eine Entscheidung über deinen Server, keine Einstellung zum Durchklicken. Ein Bot, der auf Zuruf jede Spielerposition verrät, verändert, wie ein PvP-Server gespielt wird. Die Funktion lässt sich auf CH4 außerdem auf bestimmte Frequenzen beschränken, genau wie die Tower- und AWACS-Rollen — ein Staffelkanal, der nur das beantwortet, ist ein sinnvoller Aufbau.

Drei Grenzen sind eingebaut und nicht konfigurierbar:

| | |
|---|---|
| **Nur menschliche Spieler** | KI-Wingmen werden nicht gemeldet. Sie stehen nicht in der Liste, die DCS für spielerbesetzte Einheiten liefert, und alle KI-Einheiten der Koalition hereinzuholen würde die Kandidatenliste so vergrößern, dass Verwechslungen wahrscheinlich werden — was bei *dieser* Anfrage bedeutet, jemandem voller Überzeugung die falsche Position zu geben. |
| **Nur die eigene Koalition** | Abgefragt wird die Seite des Anrufers. Nach der Gegenseite zu fragen ist nicht möglich. |
| **Ein Anrufer ohne bekannte Koalition bekommt nichts** | Überall sonst im Bot fällt eine unbekannte Senderkoalition auf die eigene Seite des Bots zurück — harmlos, solange die Antwort den Feind betrifft. Hier könnte damit jemand aus dem Zuschauerslot fragen, wo deine Spieler sind. Diese eine Anfrage lehnt deshalb ab. |

Gemessen wird vom Flugzeug des Anrufers, wenn es gefunden wird, sonst vom Bullseye — derselbe Rückfall wie beim Bogey Dope:

| Situation | Antwort |
|---|---|
| Anrufer geortet | *„Springfield 2 1, bearing 040, 25 miles, 18 thousand, heading 090."* |
| Anrufer nicht geortet | *„Springfield 2 1, bullseye 270, 40 miles, 18 thousand, heading 090."* |
| Genannter Pilot nicht gefunden | *„Negative, no contact on Springfield 2 1."* |
| Niemand genannt | *„Say again, which aircraft?"* |

Der **Kurs** des Freundes ist dabei, weil seine Position nur die Hälfte eines Rejoins ist; abschaltbar. **Aspect wird nie gegeben** — hot, cold, flanking und beaming beschreiben, ob ein Kontakt auf dich zufliegt. Das ist eine Frage über einen Feind und über einen Wingman sinnlos.

#### Warum der Name hinter der Phrase stehen muss

So eine Anfrage nennt zwei Piloten, den Anrufer und das Ziel — und der Bot weigert sich absichtlich zu wählen, wenn in einer Aussendung mehr als ein Pilot genannt wird. Genau diese Absicherung verhindert, dass ein Wingman als sein Rottenführer gemeldet wird. Das Ziel wird deshalb aus dem Text **nach** der Triggerphrase genommen, und dort gibt es genau eine Antwort.

Praktisch heißt das: die Formulierung zählt. *„where is Springfield 2-1"* funktioniert, *„Springfield 2-1, where is he"* nicht. Pronomen werden als „niemand genannt" erkannt, die zweite Variante fragt also *„say again, which aircraft?"* statt „kein Kontakt auf he" zu melden.

Wird ein Pilot nicht gefunden, wird der Name zurückgelesen — das sagt dir, dass es ein Namensproblem war und nicht ein fehlendes Flugzeug. Derselbe Unterschied zwischen SRS- und DCS-Namen, der auch aus BRAA-Angaben Bullseye-Angaben macht.

### Radio Check

| Feld | Standard | Beschreibung |
|---|---|---|
| `RadioCheckEnabled` | `true` | Beantwortet „radio check“ auf **jedem** Funkkanal, unabhängig davon, wofür dieser konfiguriert ist. |
| `RadioCheckTriggers` | `["radio check", "comm check", "how do you read", "how do you hear me"]` | Als ganze Wörter verglichen. |
| `RadioCheckReply` | `"Loud and clear."` | Ohne DCS-gRPC — über Radar wird nichts behauptet. |
| `RadioCheckReplyWithContact` | `"Loud and clear, contact."` | Mit DCS-gRPC, wenn der SRS-Name einer Einheit in der Mission zugeordnet werden konnte. |
| `RadioCheckReplyNoContact` | `"Loud and clear, but no radar contact on you."` | Mit DCS-gRPC, wenn nicht. |

### 5.3 `vocabulary.json`

Eine schlichte Liste von Begriffen, die Gemini als Hinweis mitbekommt. Sie ändert nicht, worüber der Bot sprechen kann, sondern verbessert die Erkennung von Wörtern, die kein gewöhnliches Englisch sind:

```json
["Viggen", "Overlord", "Texaco", "Enfield", "Batumi"]
```

> **Niemals eine Auslösephrase hier eintragen.** Der Transkription wird gesagt, alles, was auch nur *klingt wie* ein Begriff aus dieser Liste, genau so zu schreiben — das ist der Zweck der Hinweise, und es passiert mit unverständlichem Audio genauso. Eine Kommandophrase in dieser Liste verwandelt damit jedes Gemurmel in dieses Kommando, und weil taktische Anfragen vor Phrasen und Gemini beantwortet werden, antwortet der Bot überzeugt auf eine Anfrage, die niemand gestellt hat.
>
> `"Bogey Dope"` war einer der Standardeinträge — genau so wurde das gefunden: Der Bot antwortete mit einem Bogey Dope, sobald er eine Aussendung nicht verstand. Der Eintrag ist entfernt, und der Bot warnt jetzt beim Start — und der Konfigurationseditor markiert die betroffenen Chips rot — wenn ein Vokabeleintrag zugleich eine Auslösephrase ist. Hier gehören Eigennamen hin: Rufzeichen, Flugzeugtypen, Kartennamen.

Piloten und Karte musst du hier nicht mehr eintragen: Mit `SpeechMissionHints` hängt der Bot bei jeder Aussendung die Rufzeichen aller Teilnehmer auf SRS, seine eigenen Rufzeichen und – mit eingeschalteten Flugplatz-Antworten – die Flugplätze der Mission an diese Liste an. Namen aus der Mission, die eine Anfragephrase enthalten (ein Pilot namens „Spike 2-1“), bleiben aus dem oben genannten Grund draußen. Bei Whisper landen dieselben Namen in seinem Einstiegstext (Initial Prompt).


### 5.4 `corrections.json`

Deine eigenen Korrekturen: Wörter, die die Spracherkennung schreibt, und was gemeint war. Angewendet auf jedes Transkript, bevor irgendetwas es liest — ganze Wörter, Groß- und Kleinschreibung egal — nach den eingebauten Schreibweisen und vor der Rufzeichen-Korrektur:

```json
[
  { "Heard": "boogie dub", "Meant": "bogey dope" },
  { "Heard": "dark star", "Meant": "Darkstar" }
]
```

Bei einer neuen Installation leer; am einfachsten füllst du sie im Konfigurationseditor auf CH7. Dort steht die Liste der **Fehlschläge** des Bots — Aussendungen, die er gehört und nicht beantworten konnte, das Häufigste zuerst, aus `speech-review.json` — direkt über dem Formular: *Correct it* übernimmt eine davon, du kürzt sie auf die falschen Wörter und trägst ein, was gemeint war.

> **Das ist die einzige Stelle, an der Wörter zu einer Anfrage werden dürfen** — „boogie dub“ → „bogey dope“ lässt den Bot darauf mit einem Bogey Dope antworten. Das ist Absicht: Es ist eine Entscheidung über den Funkverkehr deines Servers, die ein Mensch getroffen hat. Der Editor markiert solche Zeilen, und der Bot listet sie beim Start unter `[Correct]`. Halte „Heard“ so genau wie möglich; ein „Heard“ mit weniger als drei Buchstaben wird nie angewendet.

### 5.5 `airfield-charts.json`

Haltepunkte und Towerfrequenzen, die du eingelesen oder selbst geändert hast; das Mitgelieferte steht nicht darin. Geschrieben vom Konfigurationseditor (CH8 → Airfield & taxi → Airfield charts), und nicht vorhanden, bis du dort etwas änderst. Ein Platz darin ersetzt den mitgelieferten gleichen Namens. Der Bot übernimmt Änderungen innerhalb etwa einer halben Minute, ohne Neustart.

---

## 6. Der Konfigurationseditor (GUI)

`Darkstar.ConfigEditor.exe` bearbeitet alle vier Dateien grafisch — und benutzt dafür exakt denselben Code wie der Bot, sodass nichts auseinanderlaufen kann. Den Konfigurationsordner findet er automatisch, indem er seinen eigenen Ordner, die darüberliegenden Ordner und deren `bin\`-Unterordner durchsucht.

Zum Ansehen muss der Bot nicht gestoppt werden; geänderte Einstellungen greifen aber erst nach einem Neustart des Bots.

**Eine Einstellung finden:** Das Suchfeld oben in der Seitenleiste (**Strg+K** von überall) findet Karten, Schalter und Felder über die Wörter auf dem Bildschirm, über ihren Namen in `config.json` (`ChatBridgeFolder`) und über gängige deutsche Begriffe (*Stimme*, *Funkrad*, *Sicherung*). Solange etwas getippt ist, ersetzen die Treffer die Seitenleiste; ↑ ↓ wählen, **Enter** öffnet die Seite, scrollt zum Feld und lässt es kurz aufleuchten, **Esc** schließt.

**Setup-Checkliste:** der Eintrag über den Kanälen. Zehn Schritte in der Reihenfolge der Arbeit — SRS-Server, ExternalAudio, Sprachmodell, Transkription und Funkgeräte als die fünf nötigen; DCS-gRPC, Chat-Bridge, Windows-Dienst, ein Backup und Discord als optionale. Jeder wird gegen die Einstellungen im Editor und die Dateien auf der Platte geprüft, sagt, was er gefunden hat, und verlinkt die Seite, die ihn löst; darunter stehen alle Warnungen, die der Bot beim Start protokollieren würde. Der Editor öffnet mit der Checkliste, solange ein nötiger Schritt offen ist, danach wieder mit CH1. Die Zahl am Eintrag zählt die offenen nötigen Schritte.

Die Kanäle sind danach gruppiert, was man gerade einrichtet, nicht nach ihrer Nummer — **SERVER** (CH1, CH2), **RADIO & SPEECH** (CH4–CH7), **MISSION DATA — CH8** (fünf Einträge) und **MONITORING** (CH9, CH10). Die Nummer eines Panels ändert sich nie, alles was dieses Handbuch über CH4 oder CH10 sagt, zeigt also weiterhin an dieselbe Stelle. Ein Eintrag mit der Markierung *off* ist in der Konfiguration ausgeschaltet — das heißt nicht, dass etwas nicht erreichbar wäre.

| Kanal | Inhalt |
|---|---|
| **CH1 Connection** | Konfigurationsordner, SRS-Host/-Port, Clientname, EAM-Passwort, der Pfad zu `DCS-SR-ExternalAudio.exe` samt Knopf **Detect SRS installation**, Koalition, Koalitionsbeschränkung. |
| **CH4 Radios** | Die Radios als Liste, eine Zeile je Radio — Frequenz, Rufzeichen, eigenes Hotword und Stimme und was es beantwortet (Tactical / Airfield / Positions, hell, wenn beantwortet) —, die sich zum Formular aufklappt: Frequenz, Modulation, Rufzeichen, Hotword, akzeptierte Hotword-Schreibweisen, Stimme mit **Pick a voice**, die drei Rollenschalter. **Add radio** steht oben; generierte Tower werden getrennt gelistet. Darunter, als Abschnitte zum Aufklappen, die im Kopf zeigen, ob sie an sind: die Stimmen auf diesem Rechner, Anrufe auf der falschen Frequenz, Hotword und Stimme der Tower, ein Tower pro Flugplatz, Frequenzen im Spiel ansagen, die Begrüßung beim Aufschalten, Tower-Rufe bei Start und Landung, die alten Einzelradio-Felder. |
| **CH5 Speech** | Gemini-Key/-Modell/-Wiederholungen, die globale TTS-Stimme samt **List available voices** und 🔊-*Listen*-Knopf, der Testsatz für alle Listen-Knöpfe, die Karte **Piper voices** (laden, anhören, zuweisen), Pre-Roll, Vosk-Modellordner, globales Hotword und seine akzeptierten Schreibweisen, Stille-Frames, die Zwischenansage, das Rate-Limit pro Pilot, die Karte zur Hotword-Genauigkeit samt Aufnahmen-Aufräumgrenzen und die Werte des Platzhalter-Detektors. |
| **CH6 Phrases** | Die Trigger-/Antworttabelle plus `RestrictToKnownPhrases`, die Fallback-Antwort und die Radio-Check-Karte. |
| **CH7 Vocabulary** | Die Hinweiswortliste als Chips, wobei alles, was auch eine Triggerphrase ist, rot markiert wird; darunter deine Korrekturen (`corrections.json`) und die Liste dessen, was der Bot gehört und nicht verstanden hat — daraus wird mit einem Klick eine Korrektur. |
| **CH9 Discord** | Hauptschalter und Webhook-URL. |
| **CH10 Logging** | Log-Schalter, ermittelter Log-Ordner, Aufräumgrenzen für Logs und eine Live-Ansicht der neuesten Logzeilen. |
| **CH8 DCS-gRPC** | Fünf Einträge in der Seitenleiste: **Server & test** (Verbindung und Testknopf), **Tactical replies** (Bogey Dope bis Alpha Check mit eigenem Testknopf, Positionen von Freunden, der Threat Circle), **Airfield & taxi** (Bahn in Benutzung, ATIS, Divert, Rollanweisungen, Platzkarten, mit Testknopf und Rollanweisungen zum Ausprobieren von jeder Parkposition), **F10, chat & wheel** (das F10-Menü, Anfragen über den Chat, das Funkrad) und **Mission explorer**. |
| **CH2 Service** | Windows-Dienst installieren, starten, stoppen und sauber entfernen. |
| **CH3 Profiles & Backup** | Der Konfigurationsordner, benannte `config.json`-Profile und **Backup & Restore**: das ganze Setup als eine ZIP-Datei, und wieder zurück. Siehe Kapitel 10. |

Fußzeile: **Discard (reload from disk)** und **Save changes**. Vor jedem Speichern wird eine Sicherungskopie mit Zeitstempel angelegt.

Oben rechts: **☾ DARK** und **☀ LIGHT** schalten die Farben des Editors um. Die Wahl wird für den nächsten Start gemerkt (in `%LOCALAPPDATA%\Darkstar\editor.json`, wie der Konfigurationsordner) und ändert nichts, was der Bot liest.

Buttons gibt es in drei Arten: gefüllt für die Hauptaktion einer Karte, umrahmt für alles andere und unterstrichener Text für Abbrechen und Schließen. Rot heißt, dass etwas entfernt oder ersetzt wird. Graue Schildchen mit farbigem Punkt (*installed*, *in use*) sind nur Information und nicht anklickbar.

Einzelheiten zu CH8 und CH2 stehen in den nächsten beiden Kapiteln, eine vollständige Beschreibung in [gui.md](gui.md).

---

## 7. Bedienung am Funk

### Der Grundablauf

1. In SRS eine überwachte Frequenz wählen.
2. Sendetaste drücken, das **Hotword** dieses Radios sagen, dann die Anfrage — alles in einer Übertragung:
   *„Overlord, radio check.“*
3. Sendetaste loslassen. Das Ende erkennt der Bot an der Stille (oder daran, dass keine Pakete mehr kommen).
4. Er antwortet auf derselben Frequenz: *„Enfield 1-1, this is Overlord… Radio check, loud and clear, five by five.“*

Das Hotword darf irgendwo im Satz stehen — die Aufnahme enthält rund zwei Sekunden von davor, es geht also nichts verloren, wenn du mitten im Satz auslöst.

### Was die Antwort bestimmt

Der Bot entscheidet in dieser Reihenfolge:

1. **Taktische Anfrage** (bogey dope / picture / threat check) → Antwort aus der laufenden Mission über DCS-gRPC. Hat Vorrang, weil das die einzige Quelle ist, die tatsächlich *stimmt*.
2. **Bekannte Phrase** aus `phrases.json` → die feste Antwort.
3. **Sonst** → je nach `RestrictToKnownPhrases`: entweder die Fallback-Antwort oder eine frei formulierte Gemini-Antwort.

Davor gilt mit Gemini: Eine nicht klar gehörte Anfrage wird nicht beantwortet, sondern nachgefragt – siehe „Wenn der Bot nicht sicher ist“ weiter unten.

### Alle Standard-Calls auf einen Blick

Alles, was der Bot ohne eine einzige Zeile Konfiguration beantwortet. Zuerst das **Hotword** sagen —
der Call selbst darf irgendwo in derselben Aussendung stehen. Die Abschnitte darunter erklären die
Calls im Detail; das hier ist die Nachschlageliste.

**Für deine Piloten** gibt es dasselbe als dreiseitiges Handout:
[Kneeboard & Handout](kneeboard/README.de.md) — fertige PNGs für
`Saved Games\DCS\Kneeboard\` und ein PDF zum Ausdrucken oder Posten, auf Deutsch und Englisch.
Geschrieben für jemanden, der fliegt, nicht für jemanden, der konfiguriert: was man sagt, was
zurückkommt, und was zu tun ist, wenn nichts kommt. Die Calls selbst bleiben auch dort Englisch —
darauf hört der Bot.

Erkannt wird über **enthaltenen Text**, *„Overlord, Punch 1-1, requesting a picture"* trifft also
`picture`. Alle Listen sind änderbar: die Missionsdaten-Calls auf **CH8 → Tactical replies** und **CH8 → Airfield & taxi**, der Radio Check
auf **CH6 Phrases**, die festen Phrasen in `phrases.json`.

**Missionsdaten — braucht DCS-gRPC und `DcsIntelEnabled`**

| Call | Antwort | Standard-Auslösephrasen |
|---|---|---|
| Bogey dope | Die nächste feindliche Gruppe: BRAA vom eigenen Flugzeug aus, mit Aspekt und Typ. | `bogey dope`, `bogie dope`, `bogey dobe`, `boogie dope`, `nearest bandit`, `closest contact` |
| Picture | Das gesamte Luftbild, gruppiert, vom Bullseye aus. | `picture`, `request picture`, `say picture` |
| Threat check | Nur die nächstgelegene Bedrohung, kurz. | `threat check`, `any threats`, `threats`, `thread check`, `any threads`, `threads` |
| Declare *bullseye P for E* | Was an diesem Punkt liegt: hostile, friendly, **furball** oder clean. | `declare` |
| Spike *Peilung* | Was auf dieser Peilung liegt, inklusive **buddy spike**, wenn es einer von uns ist. | `spike`, `spiked`, `nails` |
| Alpha check | Die **eigene** Position vom Bullseye aus — Navigationsabgleich. | `alpha check`, `position check`, `say my position` |
| Where is *Rufzeichen* | Die Position eines **menschlichen** Spielers der eigenen Seite. Standardmäßig aus. | `where is`, `where's`, `position of`, `say position of`, `posit on`, `locate` |
| High value target *near me / near waypoint N / on my route* | Das gefährlichste markierte Bodenziel oder die gefährlichste SAM-Stellung dort, mit Koordinaten im Format deines Musters. Standardmäßig aus. | `high value target`, `hvt`, `ground target`, `target near`, `sam site near`; entlang der Route zusätzlich `on my route`, `along my route`, `on route`, `on my flight plan` |
| Threat circle *N* miles | Aktiviert eine stehende Wache um das eigene Flugzeug; sie warnt, sobald ein Feind hineinfliegt. | `threat circle`, `threat ring`, `set threat circle`, `thread circle`, `thread ring`, `set thread circle` |
| Cancel threat circle | Beendet sie. | `cancel threat circle`, `stop threat circle`, `threat circle off`, `cancel threat ring`, `cancel thread circle`, `stop thread circle`, `thread circle off`, `cancel thread ring` |
| Check in / check out | Auf Station kommen und sie verlassen. Auschecken beendet auch einen eigenen Threat Circle. | `check in`, `checking in`, `on station` / `check out`, `checking out`, `off station`, `returning to base` |
| Say again | Das Letzte, was man gehört hat — noch einmal. Auf jedem Radio, mit oder ohne DCS. | `say again`, `repeat last`, `repeat that` |
| …*bullseye* | Kein eigener Call: an einen der obigen angehängt, erzwingt es die Antwort vom Bullseye statt vom eigenen Flugzeug aus. | `bullseye` |

Einige Auslöser sind überhaupt kein Englisch — `bogey dobe`, `boogie dope`, `bogie dope` und jede
`thread`-Schreibweise von `threat`. Sie sind das, was das Sprachmodell regelmäßig *hört*, und sie
stehen mit Absicht in der Liste: `thread` ist das häufigere englische Wort, also bevorzugt es ein
Transkriber bei gleichem Vokal — und wer „threat circle forty miles" vollkommen korrekt gesagt hat,
soll es nicht zweimal sagen müssen. Siehe
[Kapitel 12.5](#125-akzent-akzeptieren-wie-das-wort-wirklich-ankommt).

**Flugplatz — braucht DCS-gRPC und `DcsAirfieldEnabled`**

| Call | Antwort | Standard-Auslösephrasen |
|---|---|---|
| Runway in use | Die Bahn, die der Wind begünstigt, samt Wind. Für den Bahn-Teil braucht es `evalEnabled` auf dem DCS-gRPC-Server. | `runway in use`, `active runway`, `runway request`, `which runway` |
| ATIS | Wind, Temperatur, Druck und Bahn in Benutzung als Informationsdurchsage. | `atis`, `weather`, `airfield information`, `field conditions` |
| Divert | Irgendwo landen: Peilung, Entfernung und Platzhöhe zu den nächstgelegenen Plätzen. | `vector to nearest`, `nearest airfield`, `closest airfield`, `divert`, `vector home` |
| Request taxi | Der Weg zum Rollhalteort der Bahn in Benutzung — Strecke, erste Kurve, jede Bahn, vor der zu halten oder auf der zurückzurollen ist — und das QNH. Am Boden auf einem Platz. | `request taxi`, `ready to taxi`, `taxi to runway`, `taxi clearance` |
| Taxi to parking | Der Weg zum nächsten freien Abstellplatz, nach der Landung. | `taxi to parking`, `taxi to the ramp`, `taxi to ramp`, `request parking` |
| Say again taxi | Deine letzte Rollanweisung noch einmal — nicht das, was zuletzt gesagt wurde. | `say again taxi`, `repeat taxi` |

Mit Platznamen (*„Overlord, Batumi ATIS"*) wird nach diesem gefragt, ohne Namen nach dem Platz, der
dem eigenen Flugzeug am nächsten liegt. Rollen geht immer von dort, wo du stehst — siehe [Rollanweisungen](#rollanweisungen).

**Immer verfügbar — ohne jede Missionsdaten**

| Call | Antwort | Standard-Auslösephrasen |
|---|---|---|
| Radio check | *„Loud and clear"*, auf **jedem** Radio — und mit aktivem DCS-gRPC zusätzlich, ob dein Name einem Flugzeug zugeordnet werden konnte. | `radio check`, `comm check`, `how do you read`, `how do you hear me` |

**Feste Phrasen — die `phrases.json`, die der Bot beim ersten Start anlegt**

Das sind Beispiele zum Ändern oder Löschen, kein Teil des Bots: Was in der Datei steht, sagt er.
Sie brauchen gar nichts — kein DCS, kein Gemini-Kontingent.

| Call | Antwort | Auslöser |
|---|---|---|
| Status | *„All systems nominal."* | `status` |
| Request weather | *„Weather is clear, visibility unrestricted."* | `request weather` |
| Request RTB | *„Copy, cleared to RTB."* | `request rtb`, `requesting rtb` |

`say again` und `check in` standen früher in dieser Liste und stehen nicht mehr darin. Der Bot kann
jetzt beides richtig — eine echte Wiederholung der letzten Antwort und einen Rostereintrag — und
*„Copy, say again your last transmission"* als Antwort auf „say again" ist die eine Antwort, die
nicht gemeint sein kann. Siehe [Check in, Check out, Say again](#check-in-check-out-say-again).

**Beim Update** stehen beide Einträge noch in der vorhandenen `phrases.json`, und ein Eintrag dort
gewinnt weiterhin: Die zwei Zeilen löschen, dann greifen die echten Calls. Dieselbe Regel wie beim
Radio Check — selbst geschriebene Formulierungen werden von einem Update nie überstimmt.

Eine Überschneidung sollte man kennen, weil sie wie ein Fehler aussieht: **`request weather` enthält
`weather`, und das ist ein ATIS-Auslöser** — Missionsdaten-Calls werden vor `phrases.json`
entschieden. Mit eingeschalteten Flugplatz-Antworten liefert dieser Call also das echte ATIS statt
des Konservensatzes. Meistens ist genau das gewollt; wenn nicht, eine der beiden Phrasen ändern.

Was auf nichts davon passt, geht an Gemini — oder an `FallbackResponse`, wenn
`RestrictToKnownPhrases` an ist.

### Taktische Anfragen

| Anfrage | Beispielantwort |
|---|---|
| *„Overlord, bogey dope“* | *„Bogey, bearing zero, niner, zero, thirty five miles, twenty two thousand, hot, group of two, type MiG-29.“* |
| *„Overlord, picture“* | *„Picture: two groups. Lead group, bullseye two, seven, zero, for forty miles, twenty five thousand, two contacts, Su-27. …“* |
| *„Overlord, threat check“* | *„Nearest contact zero, niner, zero at thirty five miles, twenty two thousand.“* |
| *„Overlord, bogey dope bullseye“* | Wie bogey dope, aber Positionen relativ zum Bullseye. |
| *„Overlord, Punch 1-1, alpha check bullseye“* | *„Alpha check, bullseye zero, one, zero, one hundred twenty two miles, twenty two thousand.“* |

Der **Alpha Check** ist der Sonderfall: Er meldet die *eigene* Position, nicht die des Gegners — damit ein Pilot prüfen kann, ob seine Navigation noch mit der aller anderen übereinstimmt. Er wird vor der Kontaktabfrage beantwortet und funktioniert daher auch dann, wenn die Sensorquelle unbrauchbar ist — genau der Moment, in dem man am meisten wissen will, ob der Bot einen überhaupt sieht. Lässt sich der Name keiner Einheit zuordnen, kommt `DcsIntelNoPositionReply` statt einer Position aus dem Nichts.

Peilungen werden ziffernweise gesprochen („zero niner zero“), weil die TTS `090` sonst als „ninety“ liest. Mit `DcsIntelSlowSpeech` (standardmäßig an) steht zwischen den Ziffern ein Komma und die übrigen Zahlen werden als Wörter ausgeschrieben — das hält die Stimme davon ab, sie herunterzurattern. Flugzeug- und Helikoptertypen werden angesagt, wenn `DcsIntelSayContactType` an ist. Der Aspect folgt der üblichen Brevity: **hot** (fliegt auf dich zu), **flanking**, **beaming**, **cold** (fliegt weg).

Für BRAA vom eigenen Flugzeug aus muss der Bot *dein* Flugzeug finden: Er gleicht deinen SRS-Namen mit den DCS-Spielernamen ab. Klappt das nicht — etwa weil dein SRS-Name ganz anders lautet als dein DCS-Name — wechselt er automatisch aufs Bullseye-Format, statt die Anfrage abzulehnen.

### Declare und Spike

Zwei Calls, die nach einem benannten Stück Himmel fragen statt nach dem, was gerade am nächsten ist.

| Anfrage | Beispielantwort |
|---|---|
| *„Overlord, declare bullseye zero three zero for four five“* | *„Hostile, two contacts, twenty five thousand, fast, MiG-29.“* |
| *„Overlord, declare zero niner zero for twenty“* | Dieselbe Frage, aber **vom eigenen Flugzeug aus** gemessen — ohne „bullseye“ im Call. |
| *„Overlord, spike two seven zero“* | *„Hostile, bearing two, seven, two, forty miles, twenty two thousand, Su-27.“* |
| *„Overlord, spike one eight zero“* | *„Buddy spike, bearing one, seven, eight, twelve miles.“* |

**Die Zahlen darf man sagen, wie man will.** „Zero three zero for four five“, „zero three zero at
forty five“, „030 45“ — alles wird gleich gelesen. Gesprochene Ziffern, die Brevity-Wörter
(`niner`, `tree`, `fife`), „for“ und „at“ als Verbindungswort und als Wort gesprochene
Entfernungen („forty five“, „fifteen“) funktionieren alle.

**Vier Urteile beim Declare**, aus allem im Umkreis von 5 NM um den Punkt:

| Urteil | Bedeutet |
|---|---|
| **Hostile** | Nur Feinde dort — mit Gruppengröße, Höhe, Geschwindigkeit und Typ. |
| **Friendly** | Nur Eigene. |
| **Furball** | Beide, durcheinander. Steht zuerst und kommt mit *„do not engage“*, weil es das einzige Urteil ist, das die nächsten Sekunden verändert. |
| **Clean** | Nichts von beiden Seiten. |

Für ein Furball braucht es die **eigene** Seite genauso wie die gegnerische, also eine zweite
Abfrage. Lässt sich die nicht lesen — eine reine AWACS-Kontaktquelle hat keine Erkennungstabelle
für Eigene —, ergänzt die Antwort *„unable to check friendlies“*, statt „hostile“ über einen Punkt
zu melden, auf dem Eigene stehen könnten.

**Ein Spike** nennt den nächstgelegenen Kontakt innerhalb von 15° um die genannte Peilung, gemessen
vom eigenen Flugzeug — ein Warnempfänger gibt eine grobe Richtung, keine genaue. Ist das Nächste
dort einer von uns, kommt **buddy spike**; genau dafür wird die eigene Seite überhaupt geprüft. Ist
auf dieser Peilung nichts bekannt, lautet die Antwort *„clean on bearing …, no contact known“* —
und das ist nicht dieselbe Aussage wie „da ist nichts“.

Keiner der beiden Calls wird von `DcsIntelMaxRangeNm` begrenzt: Du hast den Ort genannt, also sieht
der Bot dort nach, wie weit er auch von dir entfernt ist.

Keiner der beiden steht im F10-Menü. Ein Declare trägt einen Punkt, ein Spike eine Peilung, und ein
Menüeintrag trägt kein Argument — ein Untermenü mit zwölf Peilungen wären zwölf Tastendrücke für
eine Frage, die man in zwei Sekunden hätte sagen können.

### Divert

*„Overlord, vector to nearest.“* → *„Divert options: Kutaisi, bearing two, four, five, thirty eight
miles, field elevation 150 feet. Senaki, bearing three, zero, zero, fifty two miles.“*

Peilung, Entfernung und Platzhöhe zu etwas, wo man landen kann. Standardmäßig zwei Plätze
(`DcsAirfieldVectorCount`), weil der nächste manchmal hinter einem liegt; nennt man einen Platz,
kommt genau dieser — egal wie weit weg. Wird vor der Wetterabfrage beantwortet und funktioniert
daher auch dann, wenn genau die Wetterdaten kaputt sind — also wenn jemand fragt.

**Kein TACAN-Kanal und keine Towerfrequenz.** DCS-gRPC gibt beides nicht heraus, und der Bot
erfindet sie nicht: Ein ausgedachter Kanal schickt einen Piloten, der schon in Schwierigkeiten ist,
auf ein totes Funkgerät. Peilung, Entfernung und Höhe sind echte Daten und alles, was es gibt. Die
Platzhöhe kommt nur für den nächsten Platz — bei der Wahl zwischen zwei Plätzen braucht man die
zwei Peilungen, und die zweite Höhe ist an der Stelle nur Lärm.

Divert **steht** im F10-Menü: Dafür muss man nichts sagen.

### Check in, Check out, Say again

Drei Calls, die um einen selbst gehen statt um den Gegner. Keiner davon berührt DCS, und darum
werden sie beantwortet, bevor die Missionsdaten überhaupt befragt werden — wer um eine Wiederholung
bittet, tut das meist, weil schon etwas anderes nicht funktioniert.

| Anfrage | Beispielantwort |
|---|---|
| *„Overlord, Punch 1-1 checking in“* | *„Punch 1-1, radar contact, cleared into the area.“* |
| *„Overlord, Punch 1-1 checking out“* | *„Punch 1-1, radar service terminated, good day.“* |
| *„Overlord, say again“* | Das Letzte, was man gehört hat, Wort für Wort. |

**Say again** wiederholt jede Antwort, nicht nur eine taktische — die Calls, die man am häufigsten
verpasst, sind die langen, und der längste ist das ATIS. Es funktioniert auf jedem Radio und ganz
ohne DCS-Verbindung. Zweimal fragen gibt zweimal dieselbe Antwort: Wer sie einmal verpasst hat,
verpasst gut möglich auch die Wiederholung. Die Wiederholung kommt ohne *„I say again“* davor, denn
eine Vorrede vor einem langen ATIS ist im Weg.

**Auschecken** beendet außerdem einen eigenen Threat Circle auf diesem Radio, statt eine Wache
weiterlaufen zu lassen, deren Pilot sich verabschiedet hat.

**Wofür das Einchecken gut ist.** In einem echten Funknetz ist es eine Höflichkeit. Hier kann es
außerdem entscheiden, wen der Bot **unaufgefordert** anspricht — und das ist genau eine Sache, die
Threat-Circle-Warnung. Mit `DcsIntelCheckInGatesCalls` auf `true` bekommen die nur eingecheckte
Piloten. Standardmäßig aus: Ein Pilot, der die Phrase nie lernt, würde sonst eine Warnung verlieren,
die er vorher bekommen hat — und zwar unbemerkt. Ein Threat Circle anzufordern gilt als Einchecken,
damit eine Anfrage nie angenommen und dann ignoriert wird.

Keiner der drei steht im F10-Menü: Sie werden pro Pilot unter dem SRS-Namen geführt, während ein
F10-Klick eine DCS-Gruppe identifiziert. Im Menü ist eine Wiederholung ohnehin weitgehend
überflüssig — wer eine Antwort aus dem Menü verpasst hat, klickt denselben Eintrag noch einmal.

### Radio Check

*„Overlord, radio check“* → *„Loud and clear.“*

Wird auf **jedem** Funkkanal beantwortet, egal wofür dieser auf CH4 konfiguriert ist — ein Tower, ein AWACS und ein Tanker beantworten alle einen Radio Check; einen abzulehnen, weil dieser Kanal „nur für Flugplatz-Anfragen“ ist, wäre absurd. Und es braucht überhaupt keine Missionsdaten: Genau darum geht es, wenn man herausfinden will, ob überhaupt etwas funktioniert.

Mit aktiviertem DCS-gRPC sagt die Antwort etwas mehr:

| Antwort | Was sie bedeutet |
|---|---|
| *„Loud and clear.“* | Der Funk funktioniert. Missionsdaten wurden nicht abgefragt. |
| *„Loud and clear, contact.“* | Der Funk funktioniert **und** dein SRS-Name wurde deinem Flugzeug zugeordnet — BRAA-Angaben werden von dort gemessen. |
| *„Loud and clear, but no radar contact on you.“* | Der Funk funktioniert, aber dein Name konnte nicht zugeordnet werden. Taktische Anfragen fallen aufs Bullseye zurück. Namen anpassen, dann verschwindet das. |

Die dritte Antwort ist die wichtige: Ein Namensunterschied ist sonst unsichtbar und macht stillschweigend aus jeder BRAA-Angabe eine Bullseye-Angabe. Ist DCS-gRPC nur langsam oder gerade weg, kommt das schlichte *„Loud and clear.“* — einem funktionierenden Funkgerät soll nie gesagt werden, der Bot sehe dich nicht, wenn das gar nichts mit dem Funk zu tun hat.

### Flugplatz-Anfragen

Auf der Frequenz eines Towers gilt das Hotword der Tower, normalerweise **ATC**: *„ATC, runway in use"*, *„ATC, request taxi"*. Die Beispiele unten gelten für ein Radio, das alles beantwortet.

| Anfrage | Beispielantwort |
|---|---|
| *„Overlord, Batumi, runway in use"* | *„Batumi, runway in use one three, wind one three zero at one niner knots."* |
| *„Overlord, Kobuleti ATIS"* | *„Kobuleti information, wind two one zero at eight knots, temperature one five, QNH one zero one three, altimeter two niner niner two, runway in use two five."* |
| *„Overlord, runway in use"* (ohne Platznamen) | Der Flugplatz, der deinem Flugzeug am nächsten liegt. |

Die Bahn ist das Ende mit dem meisten Gegenwind, aus dem echten Missionswetter. Für den Bahn-Teil braucht es `evalEnabled = true` am DCS-gRPC-Server — siehe [Kapitel 8.4](#84-bahn-in-benutzung-und-atis).

### Rollanweisungen

| Anfrage | Beispielantwort |
|---|---|
| *„Overlord, Punch 1-1, request taxi"* | *„Punch 1-1, taxi to holding point Alpha, runway two seven, 1350 meters, first turn left in 150 meters, hold short runway three one in 600 meters, QNH one zero one three, altimeter two niner niner two."* |
| *„Overlord, taxi to parking"* | *„Punch 1-1, taxi to parking, stand 12, 800 meters, first turn right in 200 meters."* |
| *„Overlord, say again taxi"* | Die letzte Rollanweisung noch einmal. |

Die Bahn ist die Bahn in Benutzung — die, die *runway in use* nennt, nach dem Wind gewählt — und der Rollhalteort der, der ihrem Anfang am nächsten liegt, damit die ganze Länge zur Verfügung steht. Den Buchstaben des Rollhalteorts liefern die [Platzkarten](#platzkarten-buchstaben-und-frequenzen), wo er sicher ist; sonst wird nur die Bahn genannt. Die Rollnetze von DCS haben keine Namen, also wird der Weg so gesagt, wie es geht: die Strecke, die erste Kurve und jede Bahn unterwegs mit dem Punkt, vor dem zu halten ist, in Metern ab deinem Standort. Geparkt wird auf dem nächsten freien Platz für Flächenflugzeuge, nach Rollstrecke.

Führt der einzige Weg **entlang** einer Bahn — ein Inselplatz ohne Parallelrollweg —, ist das ein **Backtrack**: *„backtrack runway two seven in 250 meters for 1000 meters"* heißt, nach 250 m die Bahn erreichen und dann 1000 m auf ihr entgegen der Richtung der 27 zu ihrer Schwelle rollen. In Betriebsrichtung heißt es *„taxi along runway two seven"*. Ein Stück entlang einer Bahn ist eine Anweisung, kein Halt an jedem Ende.

Gerollt wird von dort, wo dein Flugzeug steht, egal welchen Platz du nennst: am Boden, innerhalb von `DcsAirfieldAtFieldNm` um einen Platz und höchstens 50 m darüber — sonst `DcsTaxiNotOnFieldReply`. Der Bot muss dein Flugzeug finden, dein SRS-Name muss also passen wie für BRAA, oder du nimmst das F10-Menü, das keinen Namen braucht. Zur Rollanfrage kommt das QNH, weil es vor dem Start eingestellt wird.

Ohne Rollnetz für den Platz — keine DCS-Installation auf dem Rechner des Bots, eine Karte, die niemand geprüft hat — kommt die Anweisung trotzdem, nur ohne Weg: *„taxi to holding point runway two seven"*. *Say again taxi* wiederholt deine letzte Anweisung zwanzig Minuten lang; das allgemeine *say again* würde wiederholen, was zuletzt gesagt wurde. Im F10-Menü stehen die drei Calls am Boden in Platznähe, im Funkrad unter *Airfield*. Sie brauchen DCS-gRPC 0.7 oder neuer, das die Kartenposition des Flugzeugs meldet.

### Threat Circle: die stehende Überwachung

Statt immer wieder nachzufragen, kann ein Pilot eine Überwachung um sein eigenes Flugzeug scharfschalten:

| Am Funk | Was passiert |
|---|---|
| *„Overlord, threat circle forty miles“* | *„Threat circle active, forty miles.“* — dazu, wie viele Kontakte schon drin sind. |
| *„Overlord, threat circle“* | Dasselbe mit dem konfigurierten Standardradius. |
| *(ein Feind dringt ein)* | *„Enfield 1-1, this is Overlord… Threat, bearing zero, niner, five, twenty two miles, twenty two thousand, hot, type MiG-29.“* |
| *(ein feindlicher Jet unter drei Meilen)* | *„… Merged, MiG-29.“* |
| *(ein Kontakt 30 s vom Schirm verschwunden)* | *„… Faded, MiG-29, last seen bearing zero, niner, five, eight miles.“* |
| *(er wird abgeschossen)* | *„… Splash one MiG-29.“* — oder *„Good kill, splash one MiG-29.“*, wenn du es warst. |
| *„Overlord, cancel threat circle“* | *„Threat circle cancelled.“* |

Der Kreis **fliegt mit** — sein Mittelpunkt ist immer dort, wo der Pilot gerade ist, nicht dort, wo er bei der Anforderung war. Der Radius darf als Ziffern oder als Wort gesprochen werden („forty“, „twenty five“, „one hundred“).

Jeder Kontakt wird **einmal pro Kreis** gemeldet: Ein Bandit, der den Kreis verlässt und zurückkommt, löst keine zweite Warnung aus — so wird aus einem Kontakt am Rand keine Dauerbeschallung. Nur einer, der **gefadet** ist — vom Schirm verschwunden, nicht bloß aus dem Kreis —, wird bei seiner Rückkehr erneut gemeldet. Dringen mehrere gleichzeitig ein, kommen die nächstgelegenen zuerst und der Rest in den folgenden Durchläufen, statt die Frequenz auf einen Schlag zu belegen.

Nach der Warnung **bleibt der Kreis beim Gefecht**:

- **Merged** — ein feindlicher Jet unter 3 NM, derselbe Sichtbereich. Einmal pro Kontakt und höchstens alle 30 Sekunden, damit aus einem Dogfight keine Merged-Dauerschleife wird. Nie bei Hubschraubern. Ist ein Jet näher als 10 NM, wird der Kreis alle 3 statt alle 15 Sekunden geprüft, sonst fiele der Merge zwischen zwei Prüfungen.
- **Faded** — ein Kontakt, vor dem du gewarnt wurdest, ist seit 30 Sekunden vom Schirm verschwunden, mit dem Ort, an dem er zuletzt war. Radarkontakt verloren, **kein** Abschuss: DCS entfernt Flugzeuge auch aus anderen Gründen.
- **Splash** — ein Kontakt, vor dem du gewarnt wurdest, wird zerstört, egal von wem; *good kill*, wenn du selbst ein feindliches Flugzeug abgeschossen hast, auch eines, das nie in deinem Kreis war. Aus den Kill- und Crash-Ereignissen von DCS.

Jeder der drei lässt sich einzeln abschalten (CH8 → Tactical replies → Threat circle).

Ein Kreis endet per Sprachkommando, nach dem konfigurierten Zeitlimit oder wenn der Pilot die Mission verlässt (Slotwechsel, Logout, Abschuss). Warnungen warten kurz, wenn der Pilot gerade sendet — aber nur kurz, denn eine verspätete Bedrohungsmeldung ist schlimmer als eine leicht überlappende.


### Nach der Position eines Freundes fragen

*„Overlord, where is Springfield 2-1?"* → *„Springfield 2 1, bullseye two, seven, zero, for forty miles, twenty two thousand, heading zero, niner, zero."*

**Standardmäßig aus** (`DcsIntelFriendlyPositionEnabled`) — und dieser Standard ist eine Aussage über deinen Server, keine Einstellung zum Durchklicken; die Begründung steht in [Kapitel 5.1](#51-configjson). Was die Funktion tut, wenn sie an ist:

- Gefunden werden ausschließlich **menschliche Spieler**. Ein KI-Flight ist niemand, nach dem jemand fragt.
- Nur die **eigene Koalition**. Ein Anrufer, dessen Koalition SRS nicht bestimmen kann, wird abgelehnt statt geraten (`DcsIntelFriendlyUnknownCoalitionReply`).
- Der **Name muss hinter der Auslösephrase stehen**: *„where is Springfield 2-1"* funktioniert, *„Springfield 2-1, where are you"* nicht — der Bot nimmt, was nach der Phrase kommt, als Namen. Pronomen benennen niemanden, *„where is he?"* wird deshalb mit `DcsIntelFriendlyNoNameReply` beantwortet und nicht mit der Suche nach einem Piloten namens „he".
- Die Frage nach **sich selbst** wird als Alpha Check beantwortet, nicht mit „bearing zero zero zero, zero miles".
- Ein Pilot, der gerade nicht in der Mission ist, ergibt `DcsIntelFriendlyNotFoundReply`. Der Bot meldet nie eine Position, die er nicht messen konnte.

Wie jede andere taktische Antwort lässt sich auch diese auf bestimmte Frequenzen beschränken (CH4 → *friendly positions*) — so landet sie auf einem Staffelkanal und sonst nirgends.

### Hochwertige Bodenziele

*„Overlord, Enfield 1-1, high value target near waypoint three"* → *„Enfield 1-1, high value target near waypoint three: SA-11 site, four miles north-east of waypoint three. Coordinates three seven tango, golf golf, one six six one eight, zero niner seven seven four, elevation 1240 feet."*

**Standardmäßig aus** (`DcsTargetEnabled`, CH8 → Tactical replies). DCS-gRPC sieht jede Einheit der Mission, nicht das, was jemand aufgeklärt hat — deshalb gibt der Bot nur heraus, was der Missionsbauer bekannt machen will:

- **Bodengruppen und statische Objekte, deren Name mit einem Präfix beginnt**, standardmäßig `HVT-`. *HVT-Command_Post-2* wird als *„Command Post"* angesagt: Präfix, Trennzeichen und eine Zählnummer am Ende fallen weg.
- **SAM-Stellungen**, mit oder ohne Präfix, solange `DcsTargetIncludeSamSites` an ist. Eine Stellung ist eine Gruppe mit Starter; ein einzelnes Radar ist keine. Sie heißt nach ihrem System (*„SA-11 site"*) und liegt auf ihrem Starter.
- **Nie Flugzeuge und nie Schiffe.** Luftbedrohungen sind Sache von Threat Circle und Bogey Dope.

**Wo gesucht wird**, entscheidet der Ruf:

- *„high value target near me"* (oder gar kein Ort): im Umkreis von `DcsTargetNearMeRadiusNm` um dein Flugzeug, angesagt als Peilung und Entfernung von dir.
- *„… near waypoint three"* / *„… steerpoint 12"*: im Umkreis von `DcsTargetNearWaypointRadiusNm` um diesen Wegpunkt, angesagt als Entfernung und Richtung von ihm.
- *„… on my route"*: bei irgendeinem Wegpunkt deines Flugplans nach dem Start; die Antwort nennt den Wegpunkt.

**Ein Ziel, das gefährlichste**: zuerst die größte SAM-Reichweite, dann das nächste. Ein markiertes Ziel, das keine SAM-Stellung ist, rangiert hinter jeder SAM-Stellung im Gebiet — eine SA-10 neben deinem Ziel ist das, was du zuerst wissen musst.

**Die Koordinaten kommen im Format deines Musters**, nach DCS-Typ (`DcsTargetCoordinateFormats`): MGRS für A-10, Apache, Kiowa und Gazelle; Grad und Dezimalminuten (DDM) für Viper, Hornet, Strike Eagle, Tomcat, Mirage und JF-17; Grad, Minuten, Sekunden (DMS) für Harrier, Black Shark und Hind. Jeder andere Typ bekommt `DcsTargetDefaultCoordinateFormat`. Ziffer für Ziffer gesprochen und — mit `DcsTargetSendText` und `DcsTargetMarkOnMap` — auch als Bildschirmtext und Kartenmarkierung, beides nur für deinen Flight. Von dort schreibst du sie ab; der Funk ist die Gegenprobe.

**Wegpunkte kommen aus der Missionsdatei**, mit drei Folgen, die man kennen sollte, bevor man sich darauf verlässt:

- Sie sind nummeriert wie im Missionseditor und auf der F10-Karte, der Start ist 0. Die F-16 zählt Steerpoints ab 1, ihr STPT 4 ist also Wegpunkt 3.
- Eine im Cockpit geänderte Route sieht der Bot nicht; er kennt den Plan, nicht was du eingetippt hast.
- Zum Lesen braucht es `evalEnabled = true` am DCS-gRPC-Server ([8.4](#84-bahn-in-benutzung-und-atis)). Ohne das bekommen *near waypoint* und *on my route* `DcsTargetNoRouteReply`; *near me* funktioniert so oder so.

**Für den Missionsbauer:** eine Bodengruppe oder ein statisches Objekt `HVT-Irgendwas` nennen, mehr braucht es nicht. SAM-Stellungen werden am Startertyp erkannt, von SA-2 bis SA-19, Hawk, Patriot, NASAMS, Roland, Rapier, Chaparral, Avenger, Linebacker und HQ-7. Starter aus Asset-Packs kommen über `DcsTargetExtraSamTypes` dazu, z. B. `"CHAP_TorM2=SA-15C=8"`.

**Im F10-Menü** als *Target near me* und *Target on my route*. *Near waypoint N* bleibt gesprochen — eine Zahl ist kein Menüeintrag. Im Funkrad stehen beide unter *Position ▸*, neben dem Alpha Check, und sind grau, solange der Server sie aus hat. Wie jede taktische Antwort folgt sie der taktischen Rolle des Radios auf CH4.

### Wenn der Bot beschäftigt ist

Zwei Dinge können eine Antwort anders klingen lassen als erwartet, beide mit Absicht.

**„Message received, standby."** Dauern Transkription und Antwort länger als `AckAfterSeconds` (gemessen ab dem Hotword), sagt der Bot das, statt dich im Unklaren zu lassen, ob er dich gehört hat. Die eigentliche Antwort kommt, sobald sie fertig ist; ist sie rechtzeitig da, hörst du die Zwischenmeldung nie. Sie wird mit dem Rufzeichen des jeweiligen Radios gesendet und funkt nie jemandem dazwischen, der gerade sendet.

**„Standby, working other traffic."** Das ist das Limit pro Pilot (`RateLimitMaxRequests` je `RateLimitWindowSeconds`, standardmäßig 6 in 2 Minuten). Es existiert, weil jede Aussendung einen Gemini-Aufruf kostet und die Frequenz belegt, solange die Antwort gesprochen wird: ein einzelner Pilot — gelangweilt, genervt vom Missverstandenwerden oder mit klemmender Sendetaste und Cockpitlärm — könnte sonst das Kontingent für alle aufbrauchen und gleichzeitig den Kanal blockieren.

Drei Details sind dabei wichtig:

- Es ist ein **gleitendes Fenster**, keine Abklingzeit: drei Fragen kurz hintereinander und danach zehn Minuten Fliegen lassen dich nie warten.
- **Abgelehnte Aussendungen werden nicht gezählt.** Erneutes Versuchen schiebt das Fenster nicht nach vorn — ein Limit, das zur Sperre wird, war nicht das, was eingestellt wurde.
- Die Ablehnung wird **einmal gesagt und danach geschwiegen**. Sie zu wiederholen würde genau die Frequenz belegen, die sie schützt. Beides steht im Log: ein Pilot, der sagt, er sei ignoriert worden, lässt sich damit prüfen statt glauben oder bezweifeln.

Und zuletzt: war in der Aussendung nichts Verständliches, kommt die Bitte um Wiederholung statt einer geratenen Antwort.

### Wenn der Bot nicht sicher ist

Eine verhörte Anfrage, die selbstbewusst beantwortet wird, ist schlimmer als keine Antwort: Der Pilot handelt nach einem Lagebild, das niemand angefordert hat. Deshalb tut der Bot mehrere Dinge, alle standardmäßig an unter CH5 Speech → „Understanding requests“.

**Er hört Namen besser** (`SpeechMissionHints`). Mit jeder Aussendung erfährt die Spracherkennung, welche Namen sie gerade wahrscheinlich hört: die eigenen Rufzeichen des Bots, die Piloten auf SRS und – mit eingeschalteten Flugplatz-Antworten – die Flugplätze der Mission. Das wirkt mit Gemini und mit Whisper. Übergeben werden nur Namen, nie eine Anfragephrase – die würde jedes Nuscheln in genau diese Anfrage verwandeln (siehe 5.3).

**Er fragt nach, statt zu raten** (nur Gemini, `ConfirmUnclearRequests`). Gemini sagt jetzt auch, ob jedes Wort klar zu hören war und welche Anfrage vermutlich gemeint war. War eine Anfrage nicht klar zu hören, oder steckt in den Worten keine, obwohl offensichtlich eine gemeint war, wird nichts ausgeführt. Der Bot fragt:

*„Enfield 1-1, this is Overlord… Say again, did you request bogey dope?“*

Antwortest du innerhalb von 30 Sekunden mit dem Hotword und einem Ja – *„Overlord, affirm“* –, wird die Anfrage ausgeführt. Auf *„Overlord, negative“* kommt *„Copy, disregard.“* Alles andere, etwa eine neue Anfrage, verwirft die Rückfrage und wird normal behandelt; *„Overlord, say again“* wiederholt die Rückfrage und lässt sie offen. Die Wörter stehen in `ConfirmAffirmTriggers` und `ConfirmNegativeTriggers`. Nachgefragt wird nur bei Anfragen, die aus Missionsdaten beantwortet werden – nie bei einem Radio Check oder einer festen Phrase.

**Er sagt, was er verstanden hat** (`ReadBackRequests`). Antworten aus Missionsdaten beginnen mit der Anfrage: *„Bogey dope. Bogey, BRAA two seven zero, thirty…“*. Hörst du die falsche Anfrage genannt, weißt du sofort, dass du verhört wurdest. Antworten, die schon damit beginnen (*„Alpha check, …“*), bleiben, wie sie sind.

**Er korrigiert, was er gehört hat** (`CorrectTranscripts`). Bevor irgendetwas das Transkript liest, werden Funkwörter in der eigenen Schreibweise der Spracherkennung gerade gerückt (*„bogie dope“*, *„A T I S“*, *„bulls eye“*), und ein Wort, das ein, zwei Buchstaben neben dem Rufzeichen eines Teilnehmers auf SRS liegt, wird zu diesem Rufzeichen — *„where is Mobeus 1-1“* findet Mobius 1-1, und *„Mobius eleven“* oder *„Mobius twenty one“* werden als 1-1 und 2-1 verstanden. Anfragewörter werden nie in etwas anderes verwandelt; das korrigiert also nur Schreibweisen und Namen. Deine eigenen Korrekturen (5.4) gehen weiter.

**Er lernt aus Fehlern.** Jede Aussendung, die er gehört und nicht beantworten konnte, landet in `speech-review.json`, das Häufigste zuerst. Der Konfigurationseditor zeigt diese Liste auf CH7, und ein Klick macht aus einem wiederkehrenden Fehlschlag eine Korrektur. Wenn der Bot dich dauernd falsch versteht, sag deinem Server-Admin, was du gesagt hast.

Jede Rückfrage, Antwort und Entscheidung steht im Log unter `[Confirm]`, jede Korrektur unter `[Correct]`; was Gemini unsicher war, steht in der `[STT]`-Zeile unter dem Transkript.

### Mehrere Radios

Jedes Radio antwortet nur auf sein eigenes Hotword und mit seinem eigenen Rufzeichen. Eine Tankerfrequenz kann als „Texaco“ laufen, während die AWACS-Frequenz gleichzeitig als „Overlord“ arbeitet — jede mit eigenem Gesprächsverlauf.

### Verschiedene Stimmen pro Radio

Jedes Radio kann auch **seine eigene Stimme** haben (`Radios[].Voice`, oder das Feld auf CH4). Bleibt es leer, nimmt das Radio die globale `VoiceName` von CH5; ist auch die leer, wählt ExternalAudio selbst. Alle Tower zusammen bekommen ihre in [einem Feld](#hotword-und-stimme-der-tower). Bei drei konfigurierten Radios ist das der Unterschied zwischen einem Bot auf drei Frequenzen und drei Personen im Funkkreis:

```json
"Radios": [
  { "FrequencyHz": 251000000, "Modulation": "AM", "Callsign": "Overlord", "Voice": "Microsoft Hazel Desktop" },
  { "FrequencyHz": 127500000, "Modulation": "AM", "Callsign": "Texaco",   "Voice": "Microsoft David Desktop" },
  { "FrequencyHz": 133000000, "Modulation": "AM", "Callsign": "Tower",    "Voice": "Microsoft Zira Desktop" }
]
```

**Was du wirklich hast**, zeigt der Knopf **List available voices** auf CH4 (oder CH5): Er ruft `DCS-SR-ExternalAudio.exe --help` auf und zeigt das Ergebnis. Diese Liste ist die einzige, die zählt — und sie ist meist kürzer als erwartet:

> ExternalAudio spricht über die ältere SAPI5-Schnittstelle von Windows. Die modernen „natürlichen“ Stimmen von Windows 11 — Aria, Guy, Ryan und die anderen — sind OneCore-Stimmen, und SAPI5 sieht sie in der Regel nicht. Wenn eine Stimme in den Windows-Einstellungen auftaucht, aber nicht in dieser Liste, ist das der Grund und kein Konfigurationsfehler. Ein englisches Standard-Windows hat meist *David* und *Zira* (en-US); *Hazel*, *George* und *Susan* (en-GB) kommen mit dem britischen Sprachpaket.

Ein nicht vorhandener Name schlägt **stumm** fehl — die Aussendung passiert einfach nicht. Zwei Dinge machen das sichtbar: Das Startup-Log nennt die Stimme jedes Radios, und bei einer Beschwerde des Tools erscheint eine `[ExternalAudio:ERR]`-Zeile. Wenn ein Radio nach einem Stimmenwechsel verstummt, dort zuerst nachsehen.

**Zuweisen, ohne zu tippen:** bei dem betreffenden Radio **Pick a voice** drücken und einen Namen anklicken — oder das VOICE-Feld selbst anklicken, das dieselbe Liste aufklappt. Beides schreibt die exakte Schreibweise, und darauf kommt es an: Ein Stimmenname wird wörtlich verglichen, ein Tippfehler schlägt auf die oben beschriebene stumme Art fehl. Auf CH5 tun die Chips unter dem globalen Stimmenfeld dasselbe für den Standard.

**Anhören, bevor man wählt:** Der Lautsprecher-Knopf 🔊 neben jeder Stimme — in *Voices on this machine* und *Pick a voice* auf CH4, neben dem VOICE-Feld jedes Radios (*Listen*), unter der globalen Stimme auf CH5 und neben der PILOT VOICE auf CH8 — spricht einen Beispielsatz über **die Lautsprecher dieses PCs**. Er nutzt dieselben Windows-Stimmen, mit denen ExternalAudio spricht: Was dort spielt, funktioniert auch auf Funk; eine fehlende Stimme meldet sich als fehlend, statt in einer anderen zu sprechen. Nochmal gedrückt, hört er auf.

Meldet der Editor, dass Windows eine Stimme auflistet, sie aber nicht starten kann („Windows lists … but cannot start it“), ist der Eintrag von einer entfernten oder beschädigten Stimme übrig: neu installieren oder eine andere wählen, denn am Funk geht sie auch nicht. Darkstars Piper-Stimmen beginnen immer mit `piper:`; Namen wie `piper-en_GB-cori-high` hat ein anderes Programm in Windows eingetragen.

Gesagt wird ein Picture-Call mit dem Rufzeichen des Radios, bei der Pilotenstimme eine Bogey-Dope-Anfrage. **TEST SENTENCE FOR THE LISTEN BUTTONS** auf CH5 ersetzt das durch einen eigenen Satz (`{callsign}` wird eingesetzt); er liegt in der `editor.json` des Editors, nicht in der `config.json`. Ein leeres Stimmenfeld spielt, was ExternalAudio selbst wählt (weiblich, en-GB, sofern `--gender`/`--culture` in den Zusatzargumenten nichts anderes sagen). Cloud-Stimmen (Azure, Google) lassen sich hier nicht abspielen — nur über SRS —, und der Funkklang gehört nicht zur Vorschau.

Piper-Stimmen (`piper:…`, siehe unten) spielen ebenfalls — von Piper genau so erzeugt wie vom Bot, daher dauert der erste Ton einen Moment.

#### Mehr SAPI5-Stimmen bekommen

Dafür gibt es keinen Download-Link. Windows installiert seit Jahren OneCore-Stimmen, ExternalAudio liest die SAPI5-Liste, und die beiden überschneiden sich kaum — die ehrliche Antwort sind daher drei Wege, der günstigste zuerst. Nach jedem davon **List available voices** drücken und dieser Liste glauben, nicht den Windows-Einstellungen.

**1. Ein Windows-Sprachpaket.** Einstellungen → Zeit und Sprache → Sprache und Region → Sprache hinzufügen, dann deren Sprachfunktionen. Kostenlos und umkehrbar, also zuerst probieren. Es ist ein Münzwurf: Die älteren „… Desktop"-Stimmen tauchen in SAPI5 auf, die modernen natürlichen nicht.

**2. Eine Stimme in den SAPI5-Registry-Zweig kopieren.** Die Stimmen, die Windows vor SAPI5 versteckt, liegen unter `HKLM\SOFTWARE\Microsoft\Speech_OneCore\Voices\Tokens`. Die gewünschte exportieren, in der `.reg`-Datei `Speech_OneCore` durch `Speech` ersetzen, zurück importieren. Vorher die Registry sichern.

> Ist dein ExternalAudio 32-bit, liest es stattdessen `HKLM\SOFTWARE\WOW6432Node\Microsoft\SPEECH\Voices\Tokens`, und die Einträge müssen zusätzlich dorthin. Statt herauszufinden, welche Variante du hast: einen der beiden Zweige machen und **List available voices** drücken — fehlt die Stimme, war es der andere.

**3. [NaturalVoiceSAPIAdapter](https://github.com/gexgd0419/NaturalVoiceSAPIAdapter).** Eine SAPI5-Engine von dritter Seite, die die Windows-11-Narrator- und die Azure-Stimmen an jedes SAPI5-Programm weiterreicht, diesen Bot eingeschlossen. Der einzige Weg zu wirklich guten Stimmen, ohne SAPI zu verlassen — und der einzige, der dir unter den Füßen wegbrechen kann. Der Autor nennt es selbst „more like a hack than a proper solution": Es benutzt aus Systemdateien extrahierte Schlüssel, ein Windows-Update kann es lahmlegen, und mit den neuesten Narrator-Stimmen funktioniert es bereits nicht mehr. Die 32- und die 64-bit-Version beide installieren, denn welche zählt, hängt an ExternalAudio.

Wenn nichts davon reizt: Der nächste Abschnitt ist die bessere Antwort — die Cloud-Stimmen brauchen keine Registry-Arbeit und klingen besser als alles auf dieser Liste.

#### Deutlich bessere Stimmen: Azure oder Google

Lokal installierte Stimmen klingen nach Sprachcomputer. ExternalAudio kann auch über Azure AI Speech oder Google Cloud Text-to-Speech sprechen, deren neuronale Stimmen nach einem Menschen klingen. Beide brauchen ein Konto und kosten pro Zeichen — und beide funktionieren heute schon über `ExternalAudioExtraArgs` (CH5):

```json
"ExternalAudioExtraArgs": "--azureCredentials=\"DEIN_KEY;westeurope\"",
"VoiceName": "en-US-AndrewNeural"
```

Bei Google entsprechend `--googleCredentials="C:\pfad\credentials.json"` mit einem Namen wie `en-US-Wavenet-D`. Die Zugangsdaten gelten für alle Radios, der Stimmenname bleibt pro Radio — ein Cloud-Konto bringt dir also drei wirklich unterschiedlich klingende Controller.

Diese Namen erscheinen **nie** unter **List available voices** — dieser Knopf fragt *diesen Rechner*, und der kennt sie nicht. Von Hand eintippen.

#### Natürliche Stimmen auf diesem PC: Piper

Piper ist eine neuronale Sprachausgabe, die auf dem PC des Bots läuft: Stimmen, die nach einem Menschen klingen, kein Konto, beim Sprechen geht nichts ins Netz. Optional — SAPI bleibt Standard, und Piper wird erst gestartet, wenn ein Stimmenfeld eine Piper-Stimme nennt.

1. CH5 Speech → Karte **Piper voices** → **Download Piper** (etwa 21 MB, GitHub-Release 2023.11.14-2 von Piper).
2. In der Liste darunter eine Stimme mit **Download** laden (je etwa 63 MB), dann mit 🔊 anhören.
3. **Use as TTS voice** macht sie zur globalen Stimme; **Pick a voice** auf CH4 bietet sie für ein einzelnes Radio an, und die PILOT VOICE auf CH8 nimmt auch eine. Ihr Name beginnt mit `piper:`, z. B. `piper:en_US-joe-medium`.
4. Speichern und den Bot neu starten. Das Startup-Log sagt `[Piper] piper:en_US-joe-medium ready` — oder was fehlt.

**Wie es auf Funk kommt:** Piper schreibt die Antwort als WAV, Darkstar macht daraus eine Ogg-Datei, und `DCS-SR-ExternalAudio.exe --file` sendet sie — SRS sieht also dasselbe offizielle Werkzeug wie immer. Das kostet etwa eine halbe Sekunde pro Antwort. Fehlt Piper oder die Stimme, geht die Antwort trotzdem raus — in der Standardstimme von ExternalAudio, mit einer `[Piper]`-Zeile, die den Grund nennt.

**Lizenzen** hat jede Stimme ihre eigene; sie steht daneben, aus der Modellkarte auf Hugging Face. Mehrere — ryan, hfc_male, hfc_female, lessac — sind nur für nicht-kommerzielle Nutzung. Piper selbst steht unter MIT.

**Warum diese Versionen:** Das letzte Piper mit Windows-Programm ist 2023.11.14-2. Die Stimmen auf Hugging Face wurden seitdem für Piper 1.5 neu trainiert, das es nur als Python-Paket gibt; der Editor lädt sie daher im Stand `v1.0.0` — dem Satz, der für dieses Piper gemacht ist. Eine von Hand ergänzte Stimme muss ebenfalls aus diesem Stand kommen: `.onnx` und `.onnx.json` nebeneinander in `piper\voices`.

**Tempo:** **PIPER PACE** (`PiperLengthScale`, Standard 0.9) — 1 ist das eigene Tempo der Stimme, kleiner ist schneller. **Wo es liegt:** immer in `piper\` im Ordner des Bots, neben `logs\` und `recordings\` — das Programm, `voices\` und `temp\` für die Dateien des Augenblicks. Keine Einstellung: So liegt auf dem Server alles vom Bot an einem Ort, und der Dienst erreicht es. Der Installer legt den Ordner an und entfernt ihn bei der Deinstallation.

#### Eine Art Stimme statt eines Namens verlangen

Auch über `ExternalAudioExtraArgs`: `--gender=male`, `--culture=en-GB`. ExternalAudio nimmt dann irgendeine passende Stimme. Vorzuziehen, wenn der Bot auf Rechner kommt, deren Stimmenliste du nicht kennst — ein dort nicht existierender Name schlägt fehl, eine Geschlechtsangabe nicht.


### Ein Tower pro Flugplatz

Eine Kaukasus-Mission hat ein Dutzend Flugplätze oder mehr. Statt für jeden einen Radio-Eintrag zu tippen, auf CH4 den Knopf **Generate from the running mission** drücken: er liest die Flugplatzliste aus der gerade geladenen Mission und legt für **jeden** Platz darauf ein Radio an — Rufzeichen `<Flugplatz> Tower`, Flugplatz-Anfragen an, Taktik aus. Deine eigenen Radios bleiben, ihre Frequenzen werden übersprungen statt doppelt belegt. Zwei Plätze, deren Rufzeichen gekürzt gleich wären, behalten den ganzen Namen: „Krasnodar-Center Tower" und „Krasnodar-Pashkovsky Tower".

```
131.000 MHz (AM): wake word "ATC", callsign "Batumi Tower",   answers: airfield
133.000 MHz (AM): wake word "ATC", callsign "Kobuleti Tower", answers: airfield
134.000 MHz (AM): wake word "ATC", callsign "Kutaisi Tower",  answers: airfield
```

Zwei Dinge daran sind bewusst so, und beide betreffen Fehlerfälle, nicht Geschmack.

**Die Frequenzen sind die echten der Plätze.** Der Tower von Batumi liegt in DCS und auf jedem Kneeboard auf 131.000 VHF und 260.000 UHF, und genau dorthin legt ihn der Generator (`TowerPlanFrequencies`; die Zahlen stammen aus den [Platzkarten](#platzkarten-buchstaben-und-frequenzen), denn DCS-gRPC liefert sie nicht).

Auf großen Karten teilen sich mehrere Plätze eine Zahl. Ist die VHF-Frequenz eines Platzes belegt, bekommt er seine eigene UHF-Frequenz, und umgekehrt; erst wenn beide belegt sind oder keine bekannt ist — ein FARP, eine Karte ohne Platzkarten —, gibt es eine **erfundene**, ab `TowerPlanBaseMHz` in Schritten von `TowerPlanStepMHz` (über 151.975 MHz geht es bei 225.000 weiter, wo sich Flugzeugfunkgeräte einstellen lassen). Die Hinweise unter dem Knopf nennen beide. Die können deine Piloten nirgends nachlesen, und dafür ist der nächste Abschnitt da. `Invented` nummeriert alle durch, wie in älteren Versionen.

**Alle Tower teilen sich ein Hotword**, `ATC`, solange du es nicht änderst ([unten](#hotword-und-stimme-der-tower)). Es liegt nahe, jeden Tower auf seinen Flugplatznamen hören zu lassen. Tu es nicht: „Kobuleti" und „Senaki-Kolkhi" durch ein kleines englisches Sprachmodell, gesprochen von einem Nicht-Muttersprachler, ist genau der Fehlerfall, für den [Kapitel 12.5](#125-akzent-akzeptieren-wie-das-wort-wirklich-ankommt) existiert — und als *Hotword* heißt ein Fehlschlag, dass der Bot überhaupt nicht reagiert, ohne jede Spur im Log. Die **Frequenz** identifiziert den Platz. Der Pilot sagt ein Wort, das er aussprechen kann, und der Bot antwortet als „Batumi Tower".

**Erneutes Erzeugen ersetzt die Tower vom letzten Mal**, die Liste wächst nicht. Der Editor fragt zuerst die Mission und zeigt dann einen Hinweis: wie viele Tower gelöscht werden, wie viele entstehen und welche der alten es in der neuen Mission nicht gibt. Erst **Replace the towers** überschreibt sie, **Cancel** lässt alles, wie es war. Von Hand geänderte Frequenzen an erzeugten Towern gehen verloren; die Stimme und „the transmit key is enough" bleiben beim Tower mit demselben Rufzeichen.

Meldet die Mission keine Flugplätze, wird nichts gelöscht. **Remove N generated tower(s)** nimmt sie heraus, ohne neue anzulegen — oder einzelne, die du nicht brauchst, in der Liste löschen.

Als erzeugt gilt ein Radio, wenn alle vier Merkmale zutreffen:

- Rufzeichen endet auf den eingestellten Suffix,
- es beantwortet Flugplatz-Anfragen,
- es beantwortet sonst nichts,
- es hat kein eigenes Hotword.

Ein handgebautes Radio, auf das alle vier passen, ist davon nicht zu unterscheiden und verschwindet mit. Daher zwei Sicherungen: der Knopf nennt, was er entfernen wird, und es wird nichts geschrieben, bis du **Save changes** drückst. Ohne Suffix bleibt kein verlässliches Merkmal übrig, dann lehnt der Knopf ab und sagt es, statt zu raten.

Ist ein Tower pro Platz besser als einer für alle? Performance spielt kaum eine Rolle: das Sprachmodell wird einmal geladen und geteilt, und ein Detektor arbeitet nur, wenn auf *seiner* Frequenz Audio ankommt — stille Tower kosten ein paar MB Speicher und keine messbare CPU. Das eine echte Argument ist, dass Antworten pro Radio serialisiert sind: mit einem einzigen Tower warten zwei Piloten an verschiedenen Plätzen aufeinander, mit je einem nicht. Der Platz selbst wird in beiden Fällen aus der Position des Piloten ermittelt, beide Varianten sind also korrekt.

### Hotword und Stimme der Tower

Wer den Tower ruft, sagt etwas anderes als beim AWACS und hört auch jemand anderen antworten. Beides wird einmal für alle Tower eingestellt, unter **CH4 Radios → Towers: wake word and voice**:

- **`TowerKeyword`** — standardmäßig `ATC`: *„ATC, Punch 1-1, request taxi."* Auf den Towern **ersetzt** es das globale Hotword; „Overlord" bewirkt dort nichts mehr. Leer = die Tower nehmen das globale, wie früher.
- **`TowerVoiceName`** — die Stimme aller Tower. Leer = die globale Stimme.

Ein Tower ist hier jedes Radio mit Flugplatz-Anfragen auf **On** und taktischen Anfragen auf **Off**, erzeugt oder von Hand angelegt. Ein Hotword oder eine Stimme am Radio selbst geht vor. Die F10-Marker, die Startmeldung und die Begrüßung nennen von selbst das richtige Wort.

`ATC` ist kurz und wird buchstabiert, das ist für das kleine Sprachmodell schwerer als ein Wort. Was es üblicherweise daraus macht (`a t c`, `eighty see`), wird ohne Eintrag akzeptiert, und das Log sagt beim Start, wenn das Modell ein Hotword nicht kennt. Wird es bei deinen Piloten zu oft überhört: messen wie in [12.5](#125-akzent-akzeptieren-wie-das-wort-wirklich-ankommt), oder ein gewöhnliches Wort wie `Tower` nehmen.

### Den Piloten die Frequenzen mitteilen

Eine erfundene Frequenz steht in keinem Briefing und auf keinem Kneeboard, und nirgends steht, welche Plätze überhaupt einen Tower haben. Der Bot schreibt sie deshalb beim Start in die laufende Mission (`AnnounceFrequenciesEnabled`, standardmäßig an — **CH4 Radios → Announce the frequencies in game**, unter dem Tower-Generator):

- **Ein F10-Kartenmarker pro Flugplatz**, an dessen Position, mit dem zuständigen Tower, den nicht platzgebundenen Frequenzen — AWACS, Tanker — und dem Hotword. Das ist die dauerhafte Hälfte: bleibt die ganze Mission über stehen und ist jederzeit nachlesbar.
- **Eine einmalige Bildschirmmeldung** beim Start, für den, der schon fliegt. Sie nennt die nicht platzgebundenen Radios vollständig und fasst die Tower zusammen, weil ein Dutzend davon aus dem Bild scrollen würde.

Marker gehen nur an die eigene Koalition, sind schreibgeschützt und benutzen einen **festen ID-Bereich**: ein neu gestarteter Bot ersetzt seine Marker statt einen zweiten Satz anzulegen — ein Server, der den Bot an einem Abend dreimal neu startet, bekommt also nicht drei übereinanderliegende Marker pro Platz. Der gesamte Bereich wird vorher geleert, eine kleinere Mission hinterlässt damit keine Waisen.

Schlägt das fehl — keine Mission geladen, DCS-gRPC nicht erreichbar — steht es als `[Announce]` im Log und sonst passiert nichts. Der Bot läuft auch ohne; die Piloten müssen die Frequenzen dann nur anders erfahren.

### Einen Piloten begrüßen, der sich aufschaltet

Ein Pilot, der eine dieser Frequenzen einstellt und nichts hört, kann einen funktionierenden Bot nicht von einem kaputten unterscheiden. Der Bot kann ihn deshalb begrüßen — mit dem Kanal, den er erreicht hat, und mit der Information, wo das taktische Radio liegt. Genau das kann ihm der Marker an seinem Startplatz nicht mehr sagen, sobald er in der Luft ist:

> *„Punch 1-1, Batumi Tower. Overlord is on two five one decimal zero. Say ATC to be heard."*

Dafür wird DCS nichts gefragt. Jeder SRS-Client meldet, welche Frequenzen er eingestellt hat — im Sync und bei jedem Radio-Update. Der Bot hat diese Daten längst bekommen und weggeworfen. (Die eingestellte Frequenz eines Spielers existiert sonst nirgends: sie ist clientseitig, und weder die DCS-Scripting-Umgebung noch DCS-gRPC gibt sie heraus.)

Die Funktion ist **standardmäßig aus** (`TuneInGreetingEnabled`), und das ist der wichtige Teil dieses Abschnitts. SRS kennt kein Unicast: die Begrüßung hören *alle* auf der Frequenz, nicht der Pilot, der sie ausgelöst hat. Ein Bot, der aus Hilfsbereitschaft über einen BRAA-Call sendet, ist schlechter als einer, der schweigt — jede Regel hier ist deshalb eine Bremse:

- Jeder Client wird **einmal pro Frequenz für die ganze Sitzung** begrüßt — danach nie wieder, auch Stunden später nicht. Ein Pilot, der zwischen zwei Presets hin- und herschaltet, löst eine Begrüßung aus, nicht eine pro Umschaltung.
- `TuneInGreetingGapSeconds` (Standard 90) hält eine Frequenz still, auf der es gerade eine Begrüßung gab — ein **gemeinsam einbuchender Flight von vier hört eine**.
- Ein Pilot, der schon begrüßt wurde, wird *vor* dem Blick auf diesen Abstand abgewiesen. Ein erneutes Aufschalten kann den Abstand für den Nächsten also nicht nach hinten schieben.
- Die Begrüßung geht über denselben Weg wie jede Antwort, **wartet** also hinter dem, was das Radio gerade sagt.
- Ein Funkgerät, das der Pilot nicht eingeschaltet hat, ist keine eingestellte Frequenz: Slots, die SRS als deaktiviert meldet, und die 1-Hz-Platzhalterfrequenz, die dazugehört, werden ignoriert. Nur ein *geänderter* Frequenzsatz gilt als Ankunft, denn SRS schickt Radio-Updates auch für Lautstärke und Verschlüsselung.
- Die gegnerische Koalition wird nicht begrüßt, genauso wie sie nicht bedient wird (`RestrictToOwnCoalition`), und der eigene Client des Bots wird vorher aus der Liste genommen — sonst würde er sich selbst begrüßen.

`{tactical}` nennt die Radios, die taktische Anfragen beantworten, und nie den Kanal, auf dem der Pilot schon zuhört. Auf einem Server ohne DCS-gRPC gibt es keine, und der Satz kommt ohne sie aus. Alles steht als `[Greeting]` im Log, mit laufender Zählung.

Schalten Sie die Funktion ein, solange die erzeugten Tower-Frequenzen für Ihre Piloten neu sind. Schalten Sie sie aus, sobald sie sie kennen — ab dann ist sie nur eine Stimme mehr auf einer belegten Frequenz.

### Der Tower bemerkt Starts und Landungen

Ein Tower, der nur auf Anfrage antwortet, verpasst die zwei Momente, die ein echter nie verpasst. Deshalb meldet er sich auf Wunsch von selbst:

> *„Mobius 1-1, Batumi Tower, airborne. Contact Overlord on two five one decimal zero. Good day."*
>
> *„Mobius 1-1, Batumi Tower, welcome back. Vacate the runway when able, taxi to parking."*

DCS löst für jedes Luftfahrzeug ein Start- und ein Landeereignis aus, mit dem Flugplatz, an dem es geschah; DCS-gRPC streamt sie, derselbe Stream, den das F10-Menü liest. Nötig sind also **DCS-gRPC** und ein Radio, das Platzanfragen beantwortet — auf den PCs der Piloten nichts.

**Welcher Tower spricht:** der, der nach dem Flugplatz benannt ist — *Batumi Tower* für Batumi, so wie der Tower-Generator oben sie benennt (ein von Hand angelegtes Radio mit diesem Rufzeichen zählt auch). Gibt es keins, spricht ein einzelnes Platz-Radio für alle Flugplätze, aber nicht an einem FARP oder auf einem Schiff. Bei mehreren, und keins nach dem Platz benannt, spricht keins.

Die Funktion ist **standardmäßig aus** (`TowerCallsEnabled`, CH4 → *Tower calls on takeoff and landing*), aus demselben Grund wie die Begrüßung: SRS kennt kein Unicast. Die Regeln, die sie leise halten:

- **Nur menschliche Piloten** — ein startender KI-Flight geht den Funk nichts an.
- **Nur wenn SRS den Piloten auf der Frequenz des Towers zeigt.** Ein Ruf an jemanden, der schon auf der AWACS-Frequenz ist, hören alle außer ihm. Ein Pilot, dessen SRS-Name nicht zu seinem DCS-Namen passt, gilt als nicht aufgeschaltet (eine Hälfte von `CALLSIGN | Handle` genügt).
- **Kein Willkommen nach einem Touch-and-go:** Es wartet ein paar Sekunden nach der Landung und entfällt, wenn der Pilot wieder in der Luft ist; der Start direkt nach einer Landung wird auch nicht angesagt.
- **Einmal pro Pilot und Art innerhalb einer Minute** — eine gesprungene Landung löst mehrere Landeereignisse aus.
- Nicht für die andere Koalition, wenn der Bot bei seiner eigenen bleibt; wartet hinter dem, was das Radio gerade sagt, wie jede Antwort.

`{handoff}` nennt das taktische Radio nur, wenn es genau eines gibt; sonst kommt der Satz ohne aus. Beide Texte sind änderbar, ein leerer schaltet diesen Ruf ab. Alles wird als `[Tower]` geloggt.

### Rollnetze: woher die Wege kommen

Die Wege der [Rollanweisungen](#rollanweisungen) kommen aus den Rollnetzen von DCS selbst. Prüfen Sie, was der Bot aus Ihrer Karte macht:

```
Darkstar.exe --taxi-check
```

Auf dem Server ausführen, während eine Mission läuft (DCS-gRPC mit `evalEnabled = true` in `dcs-grpc.lua`, wie für die Bahn in Benutzung — siehe [8.4](#84-bahn-in-benutzung-und-atis)). Es schreibt `taxi-check\taxi-check-<Karte>.html` neben `Darkstar.exe`: für jeden Flugplatz, ob ein Netz gefunden wurde, Beispielrouten von drei Ständen zum Haltepunkt jeder Bahnrichtung und zurück zu einem freien Stand — in den Worten, die der Tower verwendet — und eine Zeichnung des Platzes: jede Route hellblau, eine davon kräftig, rote Punkte, wo vor einer Bahn zu halten ist, der Teil der Bahn über ihre gemalten Enden hinaus gestrichelt, und Linien, die der Leser verwerfen musste, violett gestrichelt (im Text aufgelistet, mit dem, was an ihnen nicht stimmte).

`Darkstar.exe --taxi-check Batumi` prüft einen Flugplatz. Die erste Zeile, in der Konsole und im Bericht, nennt, welche `Darkstar.exe` lief (Ihr Benutzerordner als `%USERPROFILE%` geschrieben, damit ein weitergegebener Bericht Ihren Windows-Benutzernamen nicht enthält), wann sie gebaut wurde und das Format der Rollnetz-Prüfung — sieht ein Bericht nach einem Update unverändert aus, lief eine ältere Kopie (die installierte, während die neue woanders gebaut wurde).

**Woher die Netze kommen:** Jede Karte bringt pro Flugplatz eine Datei mit, `Mods\terrains\<Karte>\AirfieldsTaxiways\*.rn4`, mit der DCS KI-Flugzeuge rollen lässt. Der Bot liest sie aus der DCS-Installation **auf seinem eigenen Rechner** und kopiert sie nirgendwohin. Das Format ist nicht dokumentiert; der Leser folgt der Arbeit von DCS-ATC, dessen Autor es entschlüsselt hat. Rollwegnamen stehen nicht darin, die Anweisungen nennen also Entfernungen und Abbiegungen, nicht *via Alpha, Bravo*.

### Platzkarten: Buchstaben und Frequenzen

DCS-gRPC liefert weder die Buchstaben auf den Haltepunkt-Schildern noch die Frequenzen der Tower. Darkstar bringt beides mit, je Karte:

| Karten | Haltepunkte | Towerfrequenzen |
|---|---|---|
| Persischer Golf | Al Ain, Al Minhad, Havadarya; der Rest aus deinem DCS | ja |
| Kaukasus | Batumi, Vaziani; der Rest aus deinem DCS | ja |
| Syrien, Kola, Nevada, Normandie, The Channel, Sinai, Südatlantik, Afghanistan, Marianen | aus deinem DCS | ja |
| Germany Cold War | ja, 86 Plätze | ja |

**Die Haltepunkte deiner Karten einlesen** geht mit einem Klick, einmalig: CH8 → **Airfield & taxi** → **Airfield charts** → **Look for installed maps** → **Read all of them** (oder **Read in** für eine). Darkstar nimmt sie von den Rollweg-Schildern, die auf der Karte stehen; der Bot sagt also, was der Pilot sieht. Dafür muss DCS auf dem PC liegen, auf dem der Editor läuft, eine Mission braucht es nicht. Nach einem DCS-Patch, der eine Karte ändert, einfach noch einmal. Wo ein Platz keine Schilder hat (etwa Kutaisi), gibt es nichts zu lesen; eine Karte, deren Schilder anders gebaut sind, meldet das und behält, was sie hatte.

**Der Buchstabe wird nur genannt, wenn er sicher ist.** Das Schild muss nahe am Ende der Route stehen, gemessen entlang der Rollwege, und kein anderer Buchstabe darf fast so nah sein. Rechne damit bei manchen Haltepunkten, nicht bei allen: Auf vier Plätzen am Persischen Golf, geprüft an den Rollnetzen von DCS, waren es 9 von 22, und 6 der übrigen tragen auch in DCS keinen Buchstaben auf dem Schild. Überall sonst bleibt die Anweisung, wie sie war: *„taxi to holding point runway two seven"*. Warum, steht in der Diagnose im Log und im Taxi-Check. Die Rollwege unterwegs werden nicht benannt.

**Ändern und ergänzen:** CH8 → **Airfield & taxi** → **Airfield charts**. Karte wählen, bei einem Platz **Edit**: die Frequenzen und je Haltepunkt Buchstabe, Bahn und Position. **Add one where my aircraft stands** holt die Position aus der laufenden Mission — zum Schild rollen, drücken, Buchstaben eintippen. Deine Änderungen stehen in `airfield-charts.json` (siehe [5.5](#55-airfield-chartsjson)) und haben Vorrang vor dem Mitgelieferten.

**Ausprobieren:** CH8 → **Airfield & taxi** → **Try taxi instructions** → **Load the airfields**. Platz und Bahn wählen, auf der Zeichnung eine Parkposition anklicken, und die Anweisung steht da, mit **Listen** auch zum Anhören; die Zeichnung zeigt die Route und die Buchstaben der Schilder. *Has landed, taxi to parking* ist der Rückweg. Daneben steht, welches Schild den Rollhalteort benannt hat oder warum keines. Nötig sind eine laufende Mission auf dieser Karte mit `evalEnabled` (Kapitel 8.1) — irgendeine, es muss niemand darin sein — und DCS auf diesem PC. Der Wortlaut ist der, den ein Pilot bekommt, nur ohne das QNH am Ende. Gesendet wird nichts.

Plätze, die du bearbeitet hast, bleiben beim Einlesen unberührt. Die Frequenzen sind die von DCS, wie sie [pydcs](https://github.com/pydcs/dcs) führt.

**Eine Mission pro Karte:** Die Prüfung braucht eine laufende Mission auf der Karte, die sie liest, aber nichts darin. `dcs\Missions\TaxiCheck` neben `Darkstar.exe` enthält für jede Karte eine leere Mission — Caucasus, Nevada, Normandy, Persian Gulf, The Channel, Syria, Mariana Islands, South Atlantic, Sinai, Kola, Afghanistan, Iraq — ohne Einheiten, mit einem Beobachter-Slot pro Seite (ein Dedicated Server graut Missionen aus, denen niemand beitreten könnte) und einem Trigger, der beim Start DCS-gRPC lädt, wie es die Beispielmission von DCS-gRPC selbst tut.

Nacheinander auf dem Server laden (WebGUI, oder in den `Missions`-Ordner des Servers kopieren), jedes Mal `Darkstar.exe --taxi-check` ausführen, und jede Karte bekommt ihre eigene `taxi-check-<Karte>.html`. Eine nicht installierte Karte lehnt DCS ab; einfach überspringen.

Dieser Trigger ruft `GRPC.load()` in `pcall` auf: Startet `autostart = true` (Kapitel 8.1) DCS-gRPC schon, scheitert der zweite Start harmlos und `dcs.log` bekommt eine Zeile, `Darkstar taxi check: GRPC.load: …`. Die Mission darf nicht pausiert sein — ein Server, der ohne Clients pausiert, antwortet erst, wenn sie weiterläuft. Graut das WebGUI eine Mission trotzdem aus, sagen die Zeilen um `unsupported mission` in `dcs.log`, warum.

**DCS finden:** `DcsInstallFolder` (CH8), oder automatisch — der Ordner, den der Chat-Bridge-Hook meldet (dafür den Hook auf CH8 aktualisieren; er schreibt `dcs-folder.txt` in den Bridge-Ordner), die Registry, Steam und die üblichen Ordner. Ein Bot, der als Windows-Dienst läuft, sieht Ihre Registry nicht, dafür ist der Hook da. Der Bericht listet jede Stelle, an der gesucht wurde.

### Einer Frequenz eine Aufgabe geben

Standardmäßig beantwortet jedes Radio alles. Die Aufteilung ist der Weg zu einem Tower: auf **CH4 Radios** hat jedes Radio einen Dreifachschalter für **taktische Anfragen** (Bogey Dope, Picture, Threat Check, Threat Circle) und für **Flugplatz-Anfragen** (Bahn in Benutzung, ATIS).

| | Bedeutung |
|---|---|
| **Default** | Folgt dem globalen Schalter — so wie es sich vor dieser Einstellung überall verhielt. |
| **On** | Dieses Radio beantwortet sie. |
| **Off** | Dieses Radio nie, egal was global eingestellt ist. |

Ein Plan mit zwei Frequenzen sieht dann so aus:

| Frequenz | Hotword | Rufzeichen | Taktisch | Flugplatz |
|---|---|---|---|---|
| 251.000 | Overlord | Overlord | On | **Off** |
| 252.000 | Tower | Batumi Tower | **Off** | On |

Fragst du den Tower nach einem Bogey Dope, wirst du dorthin geschickt, wo du hättest anrufen sollen:

> *„Tower, bogey dope."*
> *„Punch 1-1, this is Batumi Tower… Contact Overlord on two five one decimal zero."*

Das passiert nur, wenn **genau ein** anderes Radio die Anfrage bedient. Sind zwei Tower konfiguriert, gibt es keine eindeutige Antwort — dann erfindet der Bot keine, und die Aussendung fällt wie jede andere auf `phrases.json` durch. `WrongChannelReply` leeren schaltet die Weiterleitung ganz ab.

Die globalen Schalter bleiben der Hauptschalter: ein Radio kann einschränken, nie erweitern. Ist `DcsAirfieldEnabled` aus, beantwortet kein Radio ATIS, egal wie sein eigener Schalter steht — der Konfigurationseditor gräut die Knöpfe aus und sagt es dazu. Phrasen und freie Antworten funktionieren immer auf jedem Radio.

Das Startlog nennt die Aufgabe jedes Radios — der schnellste Weg zu prüfen, ob der Plan stimmt:

```
Wake word detection active (Vosk, offline), 2 radio(s):
  251.000 MHz (AM): wake word "Overlord", callsign "Overlord", answers: tactical
  252.000 MHz (AM): wake word "Tower", callsign "Batumi Tower", answers: airfield
```

### Was normal ist

- **Der Bot hört sich nicht selbst.** Seine eigene Stimme wird auf jedem Radio ignoriert — sonst würde er endlos auf seine eigene Antwort antworten. Piloten hört er auch, während er spricht: Ein Ruf in eine laufende Antwort wird danach beantwortet. Zurück kommt seine Stimme nur, wenn ein Pilot die Taste drückt, während neben seinem Mikrofon ein Lautsprecher die Antwort abspielt; ein Headset verhindert das.
- **Eine Antwort dauert einen Moment.** Transkription plus Formulierung braucht typischerweise 2–5 Sekunden. Genau dafür gibt es die Zwischenansage (`AckEnabled`).
- **Er hört nur zu, solange jemand in SRS die Sprechtaste drückt.** Und nur auf einer überwachten Frequenz; auf ein Mikrofon hat er keinen Zugriff, und zwischen den Aussendungen läuft nichts. Das Intercom hört er nicht.
- **Er reagiert nur auf das Hotword.** Jede Aussendung wird lokal danach durchsucht; eine ohne Hotword wird ignoriert — außer das Radio soll [ohne antworten](#120-die-sprechtaste-genügt).

---

## 8. Live-Missionsdaten über DCS-gRPC

DCS-gRPC ist eine separate, kostenlose Serverkomponente, die eine laufende Mission über das Netzwerk zugänglich macht. Der Bot nutzt sie für die taktischen Antworten und für den Missionsdaten-Explorer in der GUI.

### 8.1 DCS-gRPC installieren (auf DCS-Seite)

Nach der [offiziellen Dokumentation](https://github.com/DCS-gRPC/rust-server):

1. Release-Archiv herunterladen und in deinen DCS-**Saved-Games**-Ordner entpacken (typischerweise `C:\Users\<name>\Saved Games\DCS` bzw. `…\DCS.openbeta_server`). Danach liegen dort `Scripts\DCS-gRPC\`, `Mods\Tech\DCS-gRPC\` und `Scripts\Hooks\DCS-gRPC.lua`.

2. In der `MissionScripting.lua` im DCS-Installationsordner (`…\DCS World\Scripts\MissionScripting.lua`) direkt nach `dofile('Scripts/ScriptingSystem.lua')` diese Zeile ergänzen:

   ```lua
   dofile(lfs.writedir()..[[Scripts\DCS-gRPC\grpc-mission.lua]])
   ```

3. `Saved Games\DCS\Config\dcs-grpc.lua` anlegen, damit der Server mit jeder Mission startet:

   ```lua
   autostart = true
   host = "127.0.0.1"   -- "0.0.0.0", wenn der Bot auf einer anderen Maschine läuft
   port = 50051
   ```

4. DCS starten und eine Mission laden. Zur Kontrolle in `Logs\dcs.log` nach Einträgen mit `GRPC` suchen oder prüfen, ob eine Datei `Logs\grpc.log` existiert.

> **Hinweis:** DCS-gRPC 0.7.x hat keine eigene Authentifizierung. Lauscht der Host auf `0.0.0.0`, kann jeder, der den Port erreicht, Missionsdaten lesen — schränke das per Firewall ein.

### 8.2 Bot verbinden

1. GUI → **CH8 DCS-gRPC → Server & test** → **Enable DCS-gRPC** einschalten, Adresse und Port prüfen.
2. **Test connection.** Ein erfolgreicher Test belegt zugleich, dass tatsächlich eine Mission läuft, denn er fragt die Missionszeit ab.

### 8.3 Taktische Antworten aktivieren

Ebenfalls auf CH8, jetzt unter **Tactical replies**:

- **Answer tactical requests from mission data** einschalten.
- **Contact source** und **AWACS unit name:** zusammen bestimmen sie, woher die Kontakte kommen dürfen — siehe unten.
- Reichweite, Gruppenzahl und Triggerphrasen nach Geschmack anpassen.
- **„Try it without flying“** zeigt den exakten Satz, den der Bot sagen würde, samt Datenquelle — gesendet wird dabei nichts.

Mit diesem Schalter kommen auch die Anfragen dazu, die **Personen** betreffen statt des Feindes. Beide werden vor der Kontaktabfrage beantwortet und funktionieren deshalb weiter, wenn die Sensorquelle unbrauchbar ist:

- **Alpha Check** — die eigene Position des Anrufers vom Bullseye aus. Mit den taktischen Antworten standardmäßig an; die Triggerphrasen stehen in derselben Karte.
- **Positionen von Freunden** — wo ein anderer menschlicher Spieler derselben Seite ist. Eigene Karte, und bewusst **aus**, auch wenn die taktischen Antworten an sind: siehe [7 → Wo ist jemand](#wo-ist-jemand) für die Begründung und für das, was abgelehnt wird.

Ein **Radio Check** braucht davon nichts und funktioniert ganz ohne DCS-gRPC, gewinnt mit Verbindung aber die Angabe, ob der Bot den Anrufer auf dem Schirm hat — der schnellste Weg, einen Namensunterschied zwischen SRS und DCS zu finden.

#### Woher die Kontakte kommen

Das entscheiden zwei Einstellungen: **Contact source** (`DcsIntelContactSource`) und der **AWACS-Einheitenname**.

| Modus | AWACS-Sensoren | God's Eye | „Sensoren sehen nichts“ heißt |
|---|---|---|---|
| **AWACS-Sensoren, Missionsdaten als Rückfall** (Vorgabe) | wenn eine Einheit eingetragen ist | als Rückfall | Rückfall auf Missionsdaten |
| **Nur AWACS-Sensoren** | zwingend | **nie** | saubere Lage wird gemeldet |
| **Nur Missionsdaten** | ignoriert | immer | — |

Im **Standardmodus** fragt der Bot zuerst die Sensoren der Einheit und nimmt die einfachen Missionsdaten, sobald diese nichts liefern — bei einem Fehler, bei fehlender Einheit *und* bei leerer Erfassungstabelle. Letzteres ist der springende Punkt: DCS füllt die Erfassungstabelle nur für **KI-gesteuerte** Einheiten, eine spielergeflogene AWACS liefert also immer eine leere Liste, und über die Schnittstelle ist „sieht gerade nichts“ nicht von „kann grundsätzlich nichts sehen“ unterscheidbar. Nähme der Bot das für bare Münze, meldete er „picture clean“, während zehn Bandits anfliegen. Der Preis dieser Absicherung: Solange deine AWACS nichts erfasst, bekommst du stillschweigend God's Eye.

**Nur AWACS-Sensoren** schaltet genau das ab: Gemeldet wird, was die Einheit erfasst, und eine leere Tabelle wird ehrlich als „picture clean“ beantwortet. Das ist die realistische Einstellung — aber nur mit einer **KI**-AWACS, denn eine spielergeflogene wirkt immer blind. Schlägt der Sensoraufruf fehl oder ist keine Einheit eingetragen, sagt der Bot „no tactical data“, statt einen leeren Himmel vorzutäuschen, und ein Threat Circle überspringt diesen Durchlauf, statt Entwarnung zu suggerieren.

**Nur Missionsdaten** ignoriert den Einheitennamen vollständig und meldet immer jedes feindliche Flugzeug.

Welche Quelle tatsächlich verwendet wurde, steht in jeder `[Intel]`-Logzeile (`source=AWACS 'Overlord-1' sensors` oder `source=mission data (god's eye)`), und *„Try it without flying“* zeigt dasselbe — die schnellste Kontrolle, dass du nicht unbemerkt im Rückfall läufst.

### 8.4 Bahn in Benutzung und ATIS

Auf CH8 → **Airfield & taxi**, unter **Answer "runway in use" and ATIS calls**. Sobald es an ist, kann ein Pilot fragen:

> *„Overlord, Batumi, runway in use."*
> *„Batumi, runway in use one three, wind one three zero at one niner knots."*

> *„Overlord, Kobuleti ATIS."*
> *„Kobuleti information, wind two one zero at eight knots, temperature one five, QNH one zero one three, altimeter two niner niner two, runway in use two five."*

#### Du musst den Flugplatz nicht aussprechen

Platznamen sind die schwächste Stelle an der ganzen Sache: „Mineralnye Vody", „Kobuleti", „Batumi" sind genau die Wörter, bei denen Spracherkennung daneben liegt — und eine Fehltranskription, die zufällig auf einen *anderen* Platz passt, ergibt eine überzeugt falsche Antwort.

Deshalb benutzt der Bot zuerst, **wo du bist**, und den Namen nur als Feinentscheidung. Auf dem Vorfeld von Batumi:

> *„Overlord, active runway for Punch 1-1."*
> *„Punch 1-1, this is Overlord… Batumi, runway in use one three, wind one three zero at one niner knots."*

Kein Platzname gesprochen. Zwei Dinge machen das möglich:

- **Innerhalb von `DcsAirfieldAtFieldNm` (Standard 5 NM) um den Platzmittelpunkt entscheidet deine Position** — geparkt, rollend oder in der Platzrunde. Ein verstümmeltes Wort, das nach einem anderen Platznamen aussah, wird ignoriert. Einen *anderen* Platz absichtlich zu nennen funktioniert weiterhin: er wird gemeldet, und das Log notiert, dass du woanders warst.
- **Das eigene Rufzeichen zu nennen identifiziert dich** — ein zweiter Weg, wenn SRS-Name und DCS-Name nicht zusammenpassen. „for Punch 1-1" und „for Punch one one" funktionieren beide; gesprochene Ziffern werden vor dem Vergleich zurück in Zahlen verwandelt, und zwei in einer Aussendung genannte Piloten werden abgelehnt statt geraten. Das hilft auch den taktischen Antworten: dieselbe Zuordnung entscheidet, ob ein Bogey Dope BRAA von deinem Flugzeug aus geben kann oder auf Bullseye zurückfallen muss.

In der Luft und weiter als `DcsAirfieldMaxDistanceNm` (60 NM) von allem entfernt, ohne genannten Platz, fragt der Bot nach — statt einen Platz hunderte Meilen weit weg zu melden, als wärst du dort.

Die Antwort nennt immer den verwendeten Platz, und die Logzeile sagt, wie er gewählt wurde (`the pilot is at it, 0.3 NM from the centre` / `named in the request` / `nearest to the pilot, 12 NM`) — eine falsche Wahl ist damit hörbar und nachvollziehbar statt stillschweigend.

#### Eine Einstellung am DCS-gRPC-Server

Wind, Temperatur und Druck haben eigene DCS-gRPC-Aufrufe. **Bahnausrichtungen nicht.** Die gibt es nur als `Airbase.getRunways()` in DCS selbst, und DCS-gRPC reicht das ausschließlich über sein `Eval` heraus — das **standardmäßig abgeschaltet** ist.

Also auf dem Rechner, auf dem DCS-gRPC läuft, in `Saved Games\DCS\Config\dcs-grpc.lua` — bei einem Dedicated Server im Saved-Games-Ordner des Servers, z. B. `Saved Games\DCS.server\Config\` — die Zeile eintragen:

```lua
evalEnabled = true
```

Die Datei ist optional und fehlt oft noch: dann als reine Textdatei mit nur dieser Zeile anlegen (beim Editor darauf achten, dass nicht `dcs-grpc.lua.txt` daraus wird). Gibt es sie schon, ein vorhandenes `evalEnabled = false` ändern statt eine zweite Zeile anzufügen. Zeilen wie `autostart = true` bleiben stehen.

DCS-gRPC liest die Datei beim Start, also danach die Mission (oder DCS) neu starten. Ohne das meldet der Bot weiterhin das Wetter und sagt *„runway unknown"* — und schreibt eine Logzeile, die genau diese Einstellung nennt, statt stillschweigend zu versagen.

Weil `Eval` beliebiges Lua ausführt, lohnt es zu wissen, was der Bot damit tatsächlich tut:

- Das Lua ist eine **Konstante im Quellcode** — `DcsAirfieldService.RunwayQueryLua` für die Bahn in Benutzung, `TaxiData.QueryLua` für Rollanfragen und die Rollnetz-Prüfung (Bahnen und Abstellplätze aller Flugplätze). Nichts, was ein Pilot sagt, und nichts aus einem Konfigurationsfeld wird je hineingeschrieben — der Schnipsel fragt *alle* Flugplätze auf einmal ab, genau damit kein Platzname eingesetzt werden muss.
- Er **liest nur**. Keine Einheit wird erzeugt, kein Flag gesetzt, keine Nachricht gesendet.
- Die Bahn-Abfrage läuft **einmal pro Mission**: Bahnen bewegen sich nicht, das Ergebnis wird bis zum Wechsel der DCS-Sitzung zwischengespeichert. Die Platz-Abfrage der Rollanfragen läuft höchstens alle 30 Sekunden und nur, solange Piloten nach Taxi fragen — Abstellplätze füllen und leeren sich während einer Mission.

Ein Test prüft diese Eigenschaften bei jedem Build.

#### Wie die Bahn gewählt wird

Jede Bahn lässt sich von beiden Enden benutzen. Für jedes Ende berechnet der Bot die Windkomponente längs der Bahn und nimmt die mit dem meisten Gegenwind — das ist die Bedeutung von „runway in use". Echte Gleichstände (Windstille oder reiner Seitenwind) werden zuerst über den geringeren Seitenwind, dann über die größere Länge entschieden, damit die Antwort nicht von der Reihenfolge abhängt, in der DCS die Bahnen zufällig auflistet.

Die Bezeichnung ist der magnetische Kurs auf zehn gerundet, wobei 0 zu 36 wird. Liefert DCS einen eigenen Namen für die Bahn und stimmt der bis auf eins überein, wird dieser genommen — er steht so auf der Karte und im Kneeboard, samt `L`/`R`-Zusatz. DCS benennt nur ein Ende; das andere ist diese Zahl plus 18 mit getauschtem `L`/`R` (Krymsk `4` → `04` und `22`), nicht der erneut gerundete Kurs, der mit der Missweisung auf Nummern fallen kann, die keine Karte kennt. Immer zweistellig.

Peilungen folgen `DcsIntelMagneticBearings` wie überall sonst: der von DCS gemeldete Wind ist rechtweisend und wird für die Ansage nach magnetisch umgerechnet, sofern du das nicht abgeschaltet hast.

#### Einstellungen

| | |
|---|---|
| **Runway / ATIS triggers** | Die Auslösephrasen für beides. ATIS wird zuerst geprüft, ein Anruf mit beidem bekommt also die vollständigere Antwort. |
| **Altimeter setting** | `Both` liest QNH in Hektopascal und danach die Zoll-Einstellung — praktisch bei gemischten Flugzeugtypen. Oder eines von beiden. |
| **Try it without flying** | Führt eine echte Anfrage aus und zeigt den Satz samt verwendetem Flugplatz, Wind und Begründung der Bahnwahl. Es wird nichts gesendet. |

#### Was nicht möglich ist

**Rollwegnamen.** DCS gibt einer Mission keine Rollwege heraus — weder über gRPC noch über die eigene Scripting-API. Der Bot liest sie stattdessen aus den Dateien des Terrains ([Rollnetze](#rollnetze-woher-die-wege-kommen)), und dort stehen keine Namen: Rollanweisungen nennen Strecken und Kurven, nie *via Alpha*. Nur der Rollhalteort kann seinen Buchstaben haben, aus den [Platzkarten](#platzkarten-buchstaben-und-frequenzen).

### 8.5 Der Missionsdaten-Explorer

Unter den taktischen Einstellungen zeigt der Explorer, welche Daten eine laufende Mission liefert — als rohes JSON, mit 38 Abfragen zu Mission, Zeit, Welt, Koalition, Spielern, Einheiten, Wetter und Live-Ereignisströmen. Er liest ausschließlich: Es werden nur `Get`/`Stream`-Aufrufe gemacht, an der Mission ändert sich nichts. Er ist damit auch auf einem Server mit Spielern gefahrlos nutzbar.

- **Run snapshot** führt alle Abfragen ohne Eingabe auf einmal aus.
- Gefundene Namen (Einheiten, Gruppen, Flugplätze) werden in den Namensfeldern als Vorschläge angeboten, sodass du von *Groups* über *Units of a group* bis zu *Detected targets* durchklicken kannst.
- Ergebnisse lassen sich kopieren oder unter `grpc-dumps\` im Konfigurationsordner speichern.

Das ist das Werkzeug, wenn du wissen willst, was sich sonst noch aus den Missionsdaten bauen ließe.

### 8.6 Das F10-Menü, wenn der Funkweg nicht funktioniert

Die Spracherkennung ist der eine Teil dieses Bots, der aus Gründen versagt, die ein Pilot in der Luft nicht beheben kann: ein Akzent, auf den das Modell nicht trainiert ist, ein lautes Cockpit, ein Hotword, das einfach nicht ankam. Bisher lautete die Antwort auf „er hört mich nicht": noch einmal, lauter. Das hier ist der Weg daran vorbei.

**F10MenuEnabled** einschalten (CH8 → F10, chat & wheel, *The F10 menu*), und die Calls des Bots erscheinen im **Funkmenü** des Piloten: mit der Funkmenü-Taste öffnen (Standard `\`, falls deine Piloten sie nicht umgelegt haben), dann **F10 → Darkstar**. Das ist das Funkmenü, nicht die F10-Karte — ein Script kann Einträge nur unter dem F10-Zweig („Other") des Funkmenüs anlegen, nie unter F1–F9: die gehören den Bordfunkgeräten. Einen auswählen, dieselbe Antwort bekommen. **Auf keinem Piloten-PC wird etwas installiert** — das Menü entsteht über dieselbe DCS-gRPC-Verbindung, die die taktischen Antworten ohnehin benutzen: funktionieren die, funktioniert auch das.

| Einstellung | Standard | Was sie entscheidet |
|---|---|---|
| `F10MenuEnabled` | `false` | Ob es das Menü überhaupt gibt. |
| `F10MenuRootName` | `Darkstar` | Wonach die Piloten unter F10 suchen. |
| `F10ReplyMode` | `Both` | Funk, Bildschirmtext oder beides. |
| `F10TextSeconds` | `20` | Wie lange die Antwort am Bildschirm steht. |
| `F10EchoEnabled` | `true` | Den Spruch vorher in einer Pilotenstimme zurücklesen, damit die Frequenz beide Seiten hört. |
| `F10EchoVoice` | `""` | Welche Stimme das tut. Leer wählt selbst eine andere als die des Funkkanals. |
| `F10MenuMaxGroups` | `24` | Wie viele Flights ein Menü haben dürfen. |
| `F10MenuRefreshSeconds` | `20` | Wie oft die Menüs nachgezogen werden. |

**Den Antwortweg auf `Both` lassen.** „Der Funk geht nicht" meint zwei verschiedene Fehler, und nur bei einem davon kann der Funk die Antwort noch tragen:

- **Die Spracherkennung ist das Problem.** Die Anfrage kommt per Menü herein, die Antwort wie immer über SRS zurück.
- **SRS selbst ist stumm.** Die Anfrage kommt herein, aber eine nur über SRS gesendete Antwort hört niemand — und genau in dieser Lage greift jemand zum Menü.

**Was im Menü steht**, richtet sich nach dem Funkplan und nach der Lage, der gewünschte Eintrag ist also meist `F1`:

- Ein Flugplatz-Radio bietet *Runway in use*, *ATIS* und *Divert*, am Boden in Platznähe auch *Request taxi*, *Taxi to parking* und *Say again taxi*; ein taktisches *Bogey dope*, *Threat check*, *Picture* und *Alpha check*, mit eingeschalteten Bodenzielen auch *Target near me* und *Target on my route*. Bei allen zusammen setzt DCS die letzten Einträge auf eine zweite Seite (*Next page*).
- Am Boden in Flugplatznähe stehen die Flugplatz-Calls oben — eine BRAA-Ansage vom Vorfeld ist Lärm.
- In der Luft stehen die taktischen Calls oben.
- *Radio check* ist immer da und immer ganz unten. Das ist der Call für den Verdacht, dass gar nichts geht, nicht einer, an dem man vorbeiscrollen will.

**Manche Calls bleiben nur gesprochen**, aus zwei Gründen:

- **Sie tragen etwas, das ein Menüeintrag nicht trägt.** *Where is …* braucht den Namen eines anderen Piloten, ein *Declare* einen Punkt, ein *Spike* eine Peilung, ein *Target near waypoint* seine Nummer. Ein Untermenü mit zwölf Peilungen wären zwölf Tastendrücke für einen Satz von zwei Sekunden.
- **Sie werden pro Pilot unter dem SRS-Namen geführt**, während ein Menüklick eine DCS-Gruppe ausweist: der *Threat Circle* und *check in* / *check out* / *say again*. Beides gleichzeitig zu schlüsseln ist ein Eingriff in genau den Dienst, dessen Fehlverhalten Piloten am schnellsten auffällt. Für eine Wiederholung ist es ohnehin kaum nötig — wer eine Antwort aus dem Menü verpasst hat, klickt denselben Eintrag noch einmal.

**Die Frequenz hört beide Seiten.** Ein Klick ist lautlos, ohne Zutun bekämen die anderen Piloten also eine Antwort auf eine Frage, die niemand gehört hat — auf einer geteilten Frequenz liest sich das wie ein Ruf an jemand anderen. Deshalb geht der Spruch zuerst hinaus, in einer zweiten Stimme:

> **Punch 1-1:** *„Overlord, Punch 1-1, bogey dope."*
> **Overlord:** *„Punch 1-1, this is Overlord. Bogey, bearing zero, niner, zero, thirty five miles…"*

Die Pilotenstimme wird gewählt, wenn `F10EchoVoice` leer ist: eine mit anderem Geschlecht als die des Funkkanals, falls diese Maschine eine hat, sonst einfach eine andere. **Ist nur eine Stimme installiert, schaltet sich das Zurücklesen ab** und sagt im Log warum — beide Seiten in derselben Stimme klingt, als antworte der Lotse sich selbst, und das ist schlechter als gar kein Zurücklesen. Wo weitere Stimmen herkommen, steht in [Kapitel 7 → Stimmen](#verschiedene-stimmen-pro-radio). Ganz abschalten lässt es sich mit `F10EchoEnabled`.

> **Das Menü ist nicht bloß der Notbehelf.** Eine F10-Anfrage weist das Flugzeug **eindeutig** aus, weil DCS meldet, welche Gruppe geklickt hat — kein Abgleich eines SRS-Namens gegen einen DCS-Namen, also fehlt genau der Schritt, der aus einer BRAA-Ansage still eine Bullseye-Ansage macht. Diese Antworten liefern BRAA vom eigenen Flugzeug aus, auch wo ein gesprochener Call das nicht täte.

Menüs werden neu gebaut statt ergänzt: ein Wurzeleintrag, entfernt und neu geschrieben, sobald sich sein Inhalt ändert — ein Pilot, der zweimal den Slot wechselt, hat also nicht drei davon. Nur die tatsächlich veränderten Menüs werden neu geschrieben; das Intervall ist damit die Verzögerung, bis ein gerade gestarteter Pilot die taktischen Calls oben sieht, keine Arbeit pro Takt.

### 8.7 Anfragen über den Chat

Das F10-Menü braucht fünf Tastendrücke, der Chat eine Zeile: Ein Pilot tippt **`@Overlord picture`** in den DCS-Chat und bekommt genau die Antwort, die der F10-Eintrag *Picture* liefert — über Funk, vorher in der Pilotenstimme zurückgelesen, und auf dem Bildschirm, wenn auch das F10-Menü an ist. Auf demselben Weg schickt später das Radialmenü seine Befehle, nur dass es die Zeile für dich tippt.

Nötig ist eine kleine Datei **auf dem Server**, auf den Rechnern der Piloten nichts. **Der Editor installiert sie:** auf dem Server öffnen, CH8 → F10, chat & wheel, *Requests typed into the chat*, und **Search this PC for DCS folders** drücken. Er listet jeden DCS-Saved-Games-Ordner, den er findet — in jedem Windows-Profil, das er lesen darf, den eines Dedicated Servers zuerst, markiert, wenn dort DCS-gRPC installiert ist — und ob der Hook darin liegt. **install here** beim Ordner des Servers kopiert den Hook nach `Scripts\Hooks`, setzt `ChatBridgeFolder` passend und schaltet die Brücke ein; danach **Save changes** und DCS-Server und Bot neu starten. Einen Ordner, den die Suche nicht findet, holt **Pick a folder by hand…** dazu.

Dasselbe von Hand:

1. `dcs\Scripts\Hooks\Darkstar-ChatBridge.lua` — liegt neben `Darkstar.exe` und im Repository — nach `Scripts\Hooks` im Saved-Games-Ordner **des Servers** kopieren und den Server neu starten. Ein Dedicated Server ohne `-w` nimmt meist `Saved Games\DCS.dcs_serverrelease` — maßgeblich ist der Name in der Titelleiste des Server-Fensters.
2. **`ChatBridgeFolder`** (CH8 → F10, chat & wheel, *Requests typed into the chat*) auf den Ordner setzen, in den der Hook schreibt: `Darkstar\ChatBridge` neben diesem `Scripts`-Ordner, zum Beispiel `…\Saved Games\DCS.dcs_serverrelease\Darkstar\ChatBridge`. Den Saved-Games-Ordner des Servers oder den `Scripts\Hooks`-Ordner, in den du den Hook gerade kopiert hast, zu wählen, geht auch — der Bot macht daraus diesen Ordner und schreibt das ins Log.
3. **`ChatBridgeEnabled`** einschalten und den Bot neu starten.

| Einstellung | Standard | Was sie entscheidet |
|---|---|---|
| `ChatBridgeEnabled` | `false` | Ob Anfragen aus dem Chat überhaupt beantwortet werden. |
| `ChatBridgeFolder` | `""` | Der Ordner, den Server-Hook und Bot sich teilen. Wird nicht geraten — siehe unten. |
| `ChatBridgeMaxAgeSeconds` | `15` | Eine Anfrage, die älter ist, wenn der Bot sie sieht, wird verworfen statt beantwortet. |

**Was ein Pilot tippt:** ein Zeichen — `@`, `>>` oder `»` —, dann eines der Rufzeichen des Bots (das globale oder das eigene eines Funkgeräts), dann den Namen eines F10-Eintrags: *picture*, *bogey dope*, *threat check*, *alpha check*, *runway in use*, *ATIS*, *divert*, *radio check*. Groß- und Kleinschreibung und Satzzeichen spielen keine Rolle, `@overlord bogey dope` und `>> Overlord: Bogey dope` sind dieselbe Anfrage. Alles andere nach dem Rufzeichen wird über Funk mit der `FallbackResponse` beantwortet, damit der Pilot wenigstens weiß, dass es angekommen ist.

**Threat Circle per Chat:** `@Overlord threat circle 40` fordert einen Threat Circle mit 40 NM an, `@Overlord cancel threat circle` beendet ihn. Das wirkt wie die gesprochene Anfrage: Der Bot antwortet auf dem ersten Funkgerät, das taktische Calls beantwortet, und die Pilotenstimme liest die Anfrage dort vorher vor.

**Alle anderen sehen nichts, der Absender sieht seine eigene Zeile.** Der Hook versteckt die Nachricht vor allen anderen Spielern. DCS zeigt den eigenen Chat aber auf dem eigenen Bildschirm an, bevor der Server gefragt wird, und das kann kein Hook zurücknehmen. Deshalb ist die Anfrage lesbar gedacht — ihr Absender liest sie. Eine Zeile, die *nicht* mit Zeichen und Rufzeichen beginnt, bleibt immer unangetastet.

**Läuft der Bot nicht, wird nichts versteckt.** Der Bot schreibt `callsigns.txt` in diesem Ordner alle zehn Sekunden neu; ist die Datei älter als eine Minute, lässt der Hook jede Nachricht durch. Eine Anfrage, die niemand beantwortet, ist besser sichtbar als verschluckt. Über dieselbe Datei weiß der Hook, welche Rufzeichen zählen — ein umbenanntes Funkgerät braucht also keine Änderung am Hook. Daneben hält der Bot `wheel.txt` aktuell — ob ein Funkgerät taktische und Platz-Calls beantwortet und wer einen Threat Circle laufen hat —, daraus sagt der Hook den Funkrädern, was sie ausgrauen ([8.8](#88-das-funkrad-für-den-pc-des-piloten)).

**Der Ordner wird nicht geraten**, weil der Bot nicht erkennen kann, welcher von mehreren Saved-Games-Ordnern zum laufenden Server gehört, und ein falscher Tipp still scheitert: Der Hook schreibt in den einen Ordner, der Bot liest den anderen. Beim Start warnt der Bot, wenn der Hook nicht zwei Ebenen über `ChatBridgeFolder` liegt, wo er sein müsste. Der Editor zeigt dieselbe Warnung, läuft aber womöglich auf einem anderen PC als der Server.

Es gelten dieselben Regeln wie über Funk: `RestrictToOwnCoalition`, das Ratenlimit und die Rollen der Funkgeräte — geantwortet wird auf dem Funkgerät mit dem getippten Rufzeichen, wenn es den Call bedient, sonst auf dem ersten, das ihn bedient. Jeder Call außer dem Radio Check braucht DCS-gRPC, genau wie im F10-Menü. Jede Anfrage ist eine `[Chat]`-Zeile im Log.

### 8.8 Das Funkrad, für den PC des Piloten

Das Funkrad ist ein kleines Programm auf dem PC des **Piloten**. Es zeigt die Calls des Bots als Rad über DCS; eine Auswahl geht genau so raus wie eine Anfrage, die in den Chat getippt wird ([8.7](#87-anfragen-über-den-chat)). Auf dem Server muss also zuerst die Chat-Brücke laufen. Der Server braucht nur `Darkstar-ChatBridge.lua` aus 8.7; sie sagt jedem Rad auch, was der Bot gerade beantwortet, damit das Rad ausgrauen kann, was unbeantwortet bliebe.

**Einrichten auf dem PC eines Piloten:**

1. **`DARKSTAR-Wheel-Setup-<Version>.exe`** ausführen — der Serverbetreiber baut es zusammen mit dem Server-Installer und gibt es weiter (siehe unten). Keine Administratorrechte nötig. Auf der Seite *DCS hook* jedes DCS anhaken, mit dem der Pilot fliegt; das Setup listet, was es unter `Saved Games` findet (`DCS`, `DCS.openbeta`, …), und legt `Darkstar-Wheel.lua` in dessen `Scripts\Hooks`. DCS einmal neu starten.
2. *Start the radio wheel with Windows* angehakt lassen, damit das Rad da ist, wann immer DCS läuft. Nur eine fehlende .NET 8 Desktop Runtime lässt Windows um Erlaubnis fragen, um sie zu installieren.
3. Das Rad starten (das Setup startet es am Ende). Beim ersten Mal öffnet sich sein **Statusfenster** von selbst — siehe unten. **Rollen** (Scroll Lock) öffnet das Rad, solange keine andere Taste angelernt ist; ein HOTAS-Knopf ist freiwillig. Später öffnet sich das Fenster per Doppelklick auf das Symbol im Infobereich, über *Status and keys…* in seinem Menü oder durch erneutes Starten des Rads aus dem Startmenü.
4. Heißt der Bot auf dem Server nicht *Overlord*: Rechtsklick → *Open the settings file* und `Callsign` ändern.

DCS muss **im Fenster oder randlos** laufen (Standard). Ein exklusives Vollbild-DCS verdeckt jedes andere Fenster, das Rad eingeschlossen.

**Das Statusfenster** sagt, was das Rad öffnet und ob eine Auswahl den Server erreichen kann:

- **Opens the wheel:** Taste und Joystick-Knopf, jeweils mit einer Lampe, die leuchtet, solange sie gedrückt sind — drücken und hinsehen. *Learn key* und *Learn button* warten 15 Sekunden auf den Druck (`Esc` bricht ab); *No key* und *No button* löschen eines davon. Das Kästchen darunter entscheidet, ob der Coolie-Hat dieses Joysticks Segmente wählt.
- **Checks**, grün, orange oder rot, jeweils mit dem, was zu tun ist: der Tastatur-Hook, der Joystick angesteckt, der Hook in jedem DCS unter `Saved Games` (fehlt, oder älter als der, mit dem das Rad kam), ob DCS läuft, was der Server zuletzt als beantwortet gemeldet hat, und Auswahlen, die nie gesendet wurden — *Discard unsent picks* löscht sie, damit keine alte Auswahl beim nächsten Missionsstart hinausgeht.
- **Try the wheel** öffnet das Rad über diesem Bildschirm ohne DCS, mit allen Tasten, Hat und Knopf — und sendet nichts; die Nabe sagt, was hinausgegangen wäre. `Esc` schließt es.
- **Reset…** bietet *Keys, button and size* (Rollen, kein Knopf, Hat an, normale Größe, kein letzter Call; das Rufzeichen bleibt) oder *Everything* (auch Rufzeichen, Marker und Radien). Die Datei davor bleibt als `wheel.json.bak`. Das Startmenü hat das Erste als *Reset the Darkstar Radio Wheel's keys* — für eine angelernte Taste, die sich nicht mehr drücken lässt.

| Eingabe | Was sie tut |
|---|---|
| Rad-Taste oder Rad-Knopf | Öffnet das Rad. Nochmal gedrückt: sendet das markierte Segment oder schließt das Rad, wenn keines markiert ist. |
| `1`–`7` (Zahlenreihe oder Ziffernblock) | Wählt dieses Segment sofort: sendet es oder öffnet sein Unterrad. |
| Coolie-Hat oder ← / → | Markiert ein Segment — der Hat nach Richtung, Segment 1 oben. `Enter` oder der Rad-Knopf wählt es. Im Unterrad muss der Hat erst in die Mitte zurück, damit der Druck, der es geöffnet hat, nicht gleich mitwählt. |
| `Enter` ohne Markierung oder `0` | Sendet den letzten Call noch einmal — welchen, zeigt die Mitte neben einer *ENTER*-Taste. Bleibt über Neustarts erhalten. |
| `+` / `-` (Haupttastatur oder Ziffernblock) | Macht das offene Rad eine Stufe größer oder kleiner; die Größe bleibt für das nächste Mal. |
| `Backspace` oder der Rad-Knopf ohne Markierung im Unterrad | Zurück zur obersten Ebene. |
| `Esc` | Schließt das Rad. |

Sieben Segmente, immer an derselben Stelle, damit der Daumen sie ohne Hinsehen findet, jedes mit eigener Hat-Richtung: *Bogey dope*, *Threat check*, *Picture*, *Position ▸*, *Threat circle ▸*, *Airfield ▸*, *Radio check*. Die drei mit ▸ öffnen ein Unterrad: *Position* bietet *Alpha check*, *Target near me* und *Target on my route* (die [Bodenziele](#hochwertige-bodenziele)); *Threat circle* bietet die Radien aus `ThreatCircleRadii` (20, 30, 40, 60, 80 NM) und *Off*; *Airfield* bietet *Runway in use*, *ATIS*, *Divert*, *Request taxi*, *Taxi to parking* und *Say again taxi*.

Taktische Segmente sind bernsteinfarben, Platz-Segmente blau, der Radio Check grau; die Mitte zeigt die markierte Zeile, wie sie getippt wird, und was die Pilotenstimme sagt. Lange Beschriftungen werden kleiner, bis sie ins Segment passen; die Schrift ist Bahnschrift, wo Windows sie hat. Tasten erreichen das Rad nur bei DCS im Vordergrund und offenem Rad — sonst tippen sie normal.

**Ausgegraute Segmente.** Ein Segment, das der Bot nicht beantworten würde, bleibt an seinem Platz — der Hat findet es weiter blind —, wird aber blass gezeichnet, mit dem Grund darunter: *not answered on this server*, wenn kein Funkgerät taktische bzw. Platz-Calls beantwortet, oder bei den beiden Ziel-Segmenten, wenn der Server die Bodenziele aus hat; *no threat circle running* bei *Off*. Wählen zeigt nur diesen Grund; gesendet wird nichts. *Radio check* wird nie ausgegraut. Läuft der Bot gar nicht, sagt die Mitte *Darkstar is not running on this server*, und nichts wird ausgegraut — eine Auswahl geht also wie bisher raus.

Woher das kommt: Nach der ersten Auswahl eines Piloten aus dem Rad schickt der Server-Hook diesem Piloten — nur ihm — eine Zeile wie `» Overlord wheel: tactical on, airfield off, threat circle off, ground targets off`, und wieder, sobald sie sich ändert. Sein Client-Hook reicht sie an das Rad weiter. Vor der ersten Auswahl oder mit einem älteren Server-Hook graut das Rad nichts aus. Eine getippte Zeile dieser Form wird versteckt und ignoriert; niemand kann so das Rad eines anderen Piloten ausgrauen.

**Was der Pilot sieht:** die Anfrage im eigenen Chat, als `» Overlord: Picture` — sonst sieht sie niemand, wie in 8.7 — und die Zeile `» Overlord wheel: …` des Servers, wenn sich der Zustand ändert. Wurde eine Auswahl nicht gesendet, meldet das Symbol im Infobereich das innerhalb von drei Sekunden: DCS muss in einer Mehrspielermission sein, **als Client mit einem Server verbunden**, und der Hook muss installiert sein. Wer die Mission selbst hostet, ist der Server und kann das Rad so nicht nutzen.

| Einstellung in `wheel.json` | Standard | Was sie entscheidet |
|---|---|---|
| `Callsign` | `Overlord` | Welches Rufzeichen des Bots das Rad anspricht. Eines genügt: Der Bot antwortet auf dem Funkgerät, das den Call bedient. |
| `Marker` | `»` | Womit die Zeile beginnt. `>>` und `@` gehen auch. |
| `KeyCode`, `KeyName` | Rollen | Die Rad-Taste. Wird von *Learn key* gesetzt; *No key* löscht sie (`0`). |
| `JoystickId`, `JoystickButton` | keiner | Der Rad-Knopf. Wird von *Learn button* gesetzt; *No button* löscht ihn. |
| `UseHat` | `true` | Ob der erste Hat dieses Joysticks ein Segment wählt. Ein Hat, den auch DCS benutzt, bewegt dort ebenfalls etwas. |
| `Size` | `0.5` | Größe des Rads als Anteil der Höhe des DCS-Fensters, 0.25–0.95. `+` und `-` ändern sie in Schritten von 0.05. |
| `LastLabel`, `LastChatText`, `LastSpoken`, `LastGroup` | leer | Der zuletzt gesendete Call, für `Enter` und `0`. Schreibt das Rad selbst; leer heißt, es gibt noch nichts zu wiederholen. |
| `ThreatCircleRadii` | `[20, 30, 40, 60, 80]` | Die Radien im Unterrad des Threat Circle, in NM. Höchstens sechs, je 1–150; alles andere fällt weg, eine leere Liste ergibt die Vorgaben. |

Die Datei liegt auf dem PC des Piloten unter `%LOCALAPPDATA%\Darkstar\wheel.json`. Der Joystick wird über die Gamecontroller-Schnittstelle von Windows gelesen; sie sieht die ersten 32 Knöpfe und den ersten Hat eines Geräts. Ein Knopf, der beim Start des Rads schon gedrückt ist (ein eingeschalteter Schalter), öffnet es nicht; erst der nächste Druck.

**Ein Bild des Rads**, ohne DCS: `Darkstar.Wheel.exe --wheel-png wheel.png` zeichnet drei Ansichten (oberste Ebene, ein ausgegrautes Segment, das Unterrad des Threat Circle) mit der eigenen `wheel.json` in ein PNG und beendet sich — praktisch für ein Staffel-Briefing oder eine Fehlermeldung. Ein laufendes Rad wird nicht gestört.

**Für die Staffel bauen:** `build-installer.ps1` baut `installer\output\DARKSTAR-Wheel-Setup-<Version>.exe` neben dem Server-Installer — die eine Datei für die Piloten. Aktualisieren heißt, das neuere Setup ausführen; es beendet ein laufendes Rad vorher und behält `wheel.json`. Die Deinstallation entfernt die Hooks, die es geschrieben hat, aber nicht `wheel.json`. Ohne Setup: den Ordner des Rads und `dcs\Scripts\Hooks\Darkstar-Wheel.lua` von Hand kopieren. Siehe [Installer bauen](building-the-installer.md#the-radio-wheels-setup).

---

## 9. Betrieb als Windows-Dienst

Als Dienst läuft der Bot im Hintergrund und nach jedem Neustart, ohne dass sich jemand anmelden muss.

Am bequemsten geht das über GUI → **CH2 SERVICE**:

- Das Panel zeigt den aktuellen Zustand, den Starttyp und **welche EXE tatsächlich registriert ist** — mit Warnung, falls das vom konfigurierten Pfad abweicht. So fällt eine veraltete Installation sofort auf.
- **Install**: Der EXE-Pfad ist mit `Darkstar.exe` neben dem Konfigurationsordner vorbelegt. Optional mit verzögertem Autostart (damit Netzwerk und SRS-Server vorher oben sind) und optional sofortigem Start.
- **Stop and remove**: fragt nach, stoppt den Dienst, wartet bis er wirklich gestoppt ist und löscht ihn erst dann. Diese Reihenfolge ist entscheidend — das Löschen eines laufenden Dienstes merkt ihn nur zum Löschen vor und hinterlässt bis zum nächsten Neustart eine Leiche.
- **Start / Stop** für den installierten Dienst.

Jede ändernde Aktion fragt per UAC nach Administratorrechten; der Editor selbst muss nicht erhöht laufen. Das Auslesen des Zustands braucht keine Rechte.

Zwei Dinge, die man wissen sollte:

- **Der Dienst führt genau die registrierte EXE aus** und liest die `config.json` aus *deren* Ordner. Wenn du zum Testen eine zweite Kopie des Bots hast, achte darauf, die Konfiguration zu bearbeiten, die der Dienst auch wirklich verwendet — genau dafür zeigt das Panel den registrierten Pfad an.
- **Ein Dienst hat kein Konsolenfenster.** Was er tut, steht in den Logdateien unter `logs\` — oder in der Live-Ansicht auf CH10 Logging, dieselben Daten ohne den Editor zu verlassen.
- **Das Log wird laufend geschrieben** und etwa einmal pro Sekunde auf die Platte gezwungen. Zeigt der Explorer die aktuelle Logdatei mit 0 Bytes an, aktualisiert Windows nur den Verzeichniseintrag einer offenen Datei nicht — der Inhalt ist da. Lies sie über CH10, mit einem Tail-Werkzeug (`Get-Content -Wait`) oder in einem Editor, statt der Größenspalte zu glauben.

Alternativ kann der Installer den Dienst während der Installation registrieren, oder du machst es von Hand mit `sc.exe`.

---

## 10. Dateien, Logs und Backups

Alles liegt neben der EXE des Bots:

| Pfad | Inhalt |
|---|---|
| `config.json` | Sämtliche Einstellungen. |
| `phrases.json` | Feste Frage-/Antwortpaare. |
| `vocabulary.json` | Erkennungshinweise. |
| `corrections.json` | Deine eigenen Korrekturen: Wörter, die die Spracherkennung schreibt, und was gemeint war. Siehe 5.4. |
| `airfield-charts.json` | Haltepunkte und Towerfrequenzen, die du eingelesen oder geändert hast. Siehe 5.5. |
| `speech-review.json` | Was der Bot gehört und nicht verstanden hat, das Häufigste zuerst — vom Bot geschrieben, solange das Logging an ist, vom Konfigurationseditor gelesen (CH7). Darf gelöscht werden. |
| `logs\` | Logdateien mit Zeitstempel, eine pro Start, benannt `darkstar_<Datum>_<Zeit>.log`. Ausführliche Paketdetails nur mit `DebugLogging`; bei einem Fehler kommen die letzten 200 ausführlichen Zeilen automatisch mit. |
| `recordings\` | Nur mit aktivem `SaveRecordings`. Eine WAV pro Aussendung, etwa 100 KB pro Sekunde Sprache. |
| `Backup\` | Automatische Sicherungskopien vor jeder automatischen Änderung, und die Backups von CH3 (`Darkstar-Backup-<Datum>_<Uhrzeit>.zip`). |
| `grpc-dumps\` | Gespeicherte JSON-Ergebnisse aus dem Missionsdaten-Explorer. |
| `Profiles\` | Gespeicherte `config.json`-Varianten, eine Datei je Profil. Wird nur von CH3 des Konfigurationseditors geschrieben und gelesen — der Bot sieht hier nie hinein. Siehe [die Anleitung zum Editor](gui.md#ch3--profiles--backup). |

**Keiner der beiden Ordner wächst unbegrenzt.** Beim Start und einmal pro Stunde löscht der Bot seine eigenen alten Dateien: Aufnahmen nach `RecordingRetentionDays` (7) oder sobald `recordings\` über `RecordingRetentionMaxMb` (500) liegt, Logs nach `LogRetentionDays` (30) bzw. `LogRetentionMaxMb` (200). Erst das Alter, dann die Größe: Was das Alterslimit überlebt, wird von den ältesten Dateien her gekürzt, bis der Ordner passt. Die drei neuesten Logdateien werden nie gelöscht, egal was die Limits sagen — ein versehentlich gesetztes 1-MB-Budget kann also nicht das Log löschen, in das gerade geschrieben wird. Ein Limit auf `0` schaltet es ab. Jede Löschung steht mit Begründung im Log:

```
[Retention] Removed 12 recording(s), freeing 340.5 MB (9 past the age limit, 3 over the size budget).
```

Angetastet wird sonst nichts — nur `*.wav` in `recordings\` und `*.log` in `logs\`. `Backup\` und `grpc-dumps\` bleiben absichtlich unberührt: Die gibt es ja gerade für den Fall, dass man sie später noch braucht.

**Ein Backup des ganzen Setups** entsteht im Konfigurationseditor auf **CH3 Profiles & Backup**: eine ZIP-Datei mit `config.json`, `phrases.json`, `vocabulary.json`, `corrections.json`, `airfield-charts.json` und, wenn eingeschaltet, den Profilen — so, wie sie auf der Platte stehen, also vorher speichern. Sie landet in `Backup\` oder mit **Back up to a file…** woanders, etwa auf einem USB-Stick. Mit **Leave out keys and passwords** werden Gemini-Schlüssel, DCS-gRPC-Schlüssel, Discord-Webhook und AWACS-Passwort in der Kopie geleert; ohne diese Option die Datei wie ein Passwort behandeln.

**Beim Wiederherstellen** wird jede Datei im Backup so geprüft, wie der Bot sie liest, bevor irgendetwas geändert wird, und der aktuelle Stand vorher als `…-before-restore.zip` gesichert — wer diese Datei wiederherstellt, macht den Restore rückgängig. Profile, die nicht im Backup sind, bleiben. Ein Backup ohne Schlüssel behält die Schlüssel, die auf dem Ziel-PC eingetragen sind. Danach den Bot neu starten.

Das Log ist die erste Anlaufstelle, wenn etwas klemmt. Ein gesunder Start sieht ungefähr so aus:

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

Und während einer Anfrage:

```
[Hotword Detected] 251.000 MHz: starting recording (sender: "Enfield 1-1 | maverick" -> callsign "Enfield 1-1", ...)
[Recording finished] 251.000 MHz: 96000 bytes of PCM, transcribing...
[STT] "overlord bogey dope"
[Intel] 251.000 MHz: BogeyDope request answered from mission data (source=..., contacts=3, reference=unit 'Enfield-1-1')
[Reply] 251.000 MHz: "Enfield 1-1, this is Overlord... Bogey, bearing ..."
```

Am nützlichsten sind die `[STT]`-Zeilen: Sie zeigen, was der Bot tatsächlich *verstanden* hat, und beantworten die meisten „Warum hat er das gemacht?“-Fragen sofort.

### Welcher Build läuft gerade

Die erste Zeile jedes Logs sagt es, und die Titelleiste des Konfigurationseditors ebenfalls:

```
D.A.R.K.S.T.A.R. 1.2 (built 2026-10-08 14:33 UTC) - Digital Assistant for Radio Keyword-...
```

`Darkstar.exe --version` gibt dieselbe Zeile aus und beendet sich, ohne irgendetwas zu starten —
der schnellste Weg auf einem Server, auf dem der Bot als Dienst läuft.

Version und Bauzeit stempelt `build-installer.ps1` ein, sie bezeichnen also genau einen Installer.
Ein Build aus der IDE oder per `dotnet run` meldet **`0.0.0-dev`**, und das Log sagt das in einer
zweiten Zeile — normal beim Arbeiten aus dem Quelltext, auf einem Server, der ein Release fahren
soll, einen zweiten Blick wert.

Das gibt es wegen eines Fehlers, der ohne diese Anzeige unsichtbar war: Eine Quelldatei, die älter
datiert ist als die Ausgabe des vorherigen Builds, wird vom Compiler übersprungen — der Installer
konnte also älteren Code enthalten als der Baum, aus dem er gebaut wurde, ohne dass irgendwo etwas
darauf hinwies. Das Build-Script verhindert und prüft das jetzt (siehe
[building-the-installer.md](building-the-installer.md)); diese beiden Zeilen sind die Stelle, an
der man das Ergebnis nachsieht, statt es zu glauben.

### Alle Kennzeichen im Log

Jede Zeile trägt das Kennzeichen des Teils, aus dem sie stammt. Eine Startzeile sagt, wie eine Funktion eingestellt ist; die Zeilen während einer Anfrage sagen, was sie getan hat.

| Kennzeichen | Wird geschrieben bei | Wissenswert |
|---|---|---|
| `[SRS]` | Verbinden, verbunden, Verbindungsversuch fehlgeschlagen, neuer Versuch | Der Bot versucht es **alle 5 Sekunden, endlos**. Ein zurückkehrender Server wird ohne Neustart wieder aufgenommen. |
| `[SRS UDP]` | Die Sprachverbindung ist abgerissen oder die Empfangsschleife lief auf einen unerwarteten Fehler | Auch das ist nicht tödlich, es geht zurück über `[SRS]`. |
| `[Watchdog]` | Eine Aufnahme wurde beendet, weil keine weiteren Audiopakete kamen | Normal, wenn jemand abrupt aufhört zu senden statt in Stille auszulaufen. |
| `[Hotword]` | Beim Start, und wenn ein Pilot nah am Hotword war | Ob das Sprachmodell das Hotword kennt, die automatische Verstärkung, und Beinahe-Treffer mit der Schreibweise zum Eintragen — siehe [Kapitel 12](#12-hotword-genauigkeit). |
| `[Hotword Detected]` | Das Hotword hat ausgelöst: Frequenz, SRS-Name, erkanntes Rufzeichen | Der Anfang jeder Anfrage. |
| `[Recording finished]` | Die Aussendung ist zu Ende, mit der Menge Audio | |
| `[STT]` | Was die Transkription verstanden hat — oder dass nichts Verständliches dabei war | Die mit Abstand nützlichste Zeile der Datei. |
| `[Phrase Match]` | Eine bekannte Auslösephrase hat die Antwort bestimmt, oder keine und es wurde die Fallback-Antwort benutzt | |
| `[Intel]` | Taktische Antworten: der Zustand beim Start, pro Anfrage Art, Auslöser und Datenquelle | Sagt auch, wenn `DcsIntelEnabled` an ist, während DCS-gRPC aus ist — das beantwortet diese Frage, bevor sie gestellt wird. |
| `[Menu]` | Das F10-Menü: wie viele Menüs geschrieben, entfernt oder wegen der Obergrenze übersprungen wurden, und jeder Klick mit Call, Flight und der Frequenz, auf der geantwortet wurde | Schweigt, solange sich nichts ändert — eine Zeile hier heißt also, dass ein Menü neu gebaut oder benutzt wurde. |
| `[Chat]` | Anfragen aus dem Chat: Ordner und Rufzeichen beim Start, jede Anfrage mit Call und der Frequenz, auf der geantwortet wurde, und verworfene Anfragen, weil zu alt oder keine Anfrage | Eine Anfrage, die hier nie auftaucht, hat den Bot nie erreicht — prüfen, ob der Hook installiert ist und `ChatBridgeFolder` der Ordner ist, in den er schreibt. |
| `[Correct]` | Ein Transkript wurde vor der Verwendung korrigiert, mit jeder Änderung und ihrem Grund (Schreibweise, `corrections.json`, Rufzeichen); beim Start jede Korrektur, die Wörter zu einer Anfrage macht | Zusammen mit `[STT]` steht hier, was gehört und was verwendet wurde. |
| `[Confirm]` | Der Bot hat bei einer unsicheren Anfrage nachgefragt, und was der Pilot geantwortet hat: bestätigt, verworfen oder stattdessen eine neue Anfrage | Eine unbeantwortete Rückfrage läuft nach 30 Sekunden einfach ab; ausgeführt wird nichts. |
| `[Piper]` | Beim Start jede Piper-Stimme, die die Konfiguration nutzt, und ob sie bereit ist; bei einer Aussendung, wenn Piper scheiterte und stattdessen die Standardstimme sprach | Klingt ein Radio plötzlich wieder nach Windows, steht hier der Grund. |
| `[Speech]` | Welche Engine transkribiert, bei Whisper zusätzlich die Modellprüfung samt Hinweisen | Eine Zeile beim Start. Hier nachsehen, wenn der Bot hört, aber nichts beantwortet. |
| `[Privacy]` | Eine Zeile bei jedem Start, die nennt, was mit den aktuellen Einstellungen ins Internet geht, plus eine Zeile je Posten | Keine Posten heißt, dass nichts hinausgeht. Hier nachsehen, bevor du deiner Staffel sagst, der Server laufe offline. |
| `[Airfield]` | Bahn in Benutzung und ATIS: Zustand beim Start, jede Anfrage, und gRPC-Fehler darunter | |
| `[RadioCheck]` | Ein Radio Check wurde beantwortet, mit der Phrase, die gepasst hat | |
| `[Roster]` | Ein Pilot hat ein- oder ausgecheckt oder um Wiederholung gebeten — mit der Phrase, die gepasst hat, und wie viele Piloten erfasst sind | Sagt auch, ob für ein „say again" überhaupt etwas vorlag. Eine durch `DcsIntelCheckInGatesCalls` zurückgehaltene Warnung ist eine `[ThreatCircle]`-Debug-Zeile, keine `[Roster]`-Zeile. |
| `[ThreatCircle]` | Ein Circle wurde aktiviert, abgebrochen oder lief ab; die Warnungen jedes Durchlaufs | |
| `[Radio]` | Eine Anfrage kam auf einer Frequenz an, die sie nicht bedient; oder eine Aussendung ohne Hotword auf einem Radio, auf dem die Sprechtaste genügt | An die richtige Frequenz verwiesen oder zu `phrases.json` durchgefallen; beantwortet und warum, oder in Ruhe gelassen. |
| `[Coalition Check]` | Beim Start, und immer wenn eine Aussendung der gegnerischen Koalition ignoriert wurde | |
| `[Rate limit]` | Ein Pilot ist über dem Limit, und wenn er erneut sendet, während er noch darüber ist | Der zweite Fall wird protokolliert, aber **nicht** beantwortet — das ist die Regel „einmal gesagt, dann still". |
| `[Ack]` | Die Standby-Zwischenmeldung wurde scharf geschaltet, gesendet oder konnte nicht gesendet werden | |
| `[Greeting]` | Ein Pilot hat sich aufgeschaltet und wurde begrüßt, mit laufender Zählung | |
| `[Taxi]` | Rollanfragen: pro Karte, wie viele Plätze ein Rollnetz haben, und was fehlt (keine DCS-Installation, kein `Eval`) — einmal, nicht pro Anfrage | Die Anfrage selbst steht unter `[Airfield]`, mit Länge, Kurven und Bahnen des Wegs oder warum es keinen gibt. |
| `[Tower]` | Ein Start- oder Landeruf wurde gesendet; beim Start, ob die Tower-Rufe aktiv sind oder warum nicht | Mit Debug-Logging auch die Ereignisse, die still blieben, und warum — Pilot nicht auf der Tower-Frequenz, kein Tower für diesen Platz. |
| `[Announce]` | Wie viele F10-Marker gesetzt wurden, oder warum keine | |
| `[Reply]` | Der genaue Satz, der rausgegangen ist | Zusammen mit `[STT]` ist das das ganze Gespräch. |
| `[ExternalAudio]` | `DCS-SR-ExternalAudio.exe` hat sich mit einem Fehlercode beendet | Die erste Stelle, wenn der Bot im Log antwortet, aber nicht auf dem Funk. |
| `[Gemini]` | Ein API-Fehler mit der Angabe, was als Nächstes passiert; ein neuer Versuch; eine nicht lesbare Antwort | |
| `[Discord]` | Benachrichtigungen aktiv, oder warum sie trotz Aktivierung aus sind | |
| `[Retention]` | Alte Aufnahmen oder Logs wurden gelöscht, mit Begründung | |
| `[Error]` | Das Verarbeiten einer Aufnahme oder die Audiobehandlung ist fehlgeschlagen | Der Stacktrace steht dabei. |

### Wenn die SRS-Verbindung abreißt

Der Bot hört nicht auf. `[SRS UDP]` hält den Abriss fest, `[SRS]` versucht es alle fünf Sekunden erneut, bis der Server wieder da ist, und der erste erfolgreiche Versuch schreibt wieder `Connected.` — ohne Neustart, ohne Eingriff.

Mit Discord-Benachrichtigungen (`DiscordEnabled`) wird der Ausfall **einmal** gemeldet, nicht einmal pro Versuch, und die Rückkehr bekommt eine eigene Meldung. Über denselben Webhook laufen auch Start (mit den überwachten Frequenzen), Herunterfahren, ein fehlgeschlagener Start und ein unerwarteter Abbruch — das ist das, was einen als Windows-Dienst laufenden Bot überhaupt sichtbar macht.

Ein Reconnect löst **keine** Welle von Begrüßungen aus: der Bot weiß weiterhin, wen er schon begrüßt hat, und die Clientliste, die er zurückbekommt, entspricht der, die er hatte — nichts sieht nach einer Ankunft aus. Piloten, die *während* des Ausfalls gegangen sind, werden erst vergessen, wenn SRS ihren Disconnect meldet; ging diese Nachricht verloren, bleibt ihr Eintrag bis zum nächsten Neustart stehen, was ein paar Bytes kostet und sonst nichts.

---

## 11. Fehlersuche

| Symptom | Wahrscheinliche Ursache und Abhilfe |
|---|---|
| **Eine Einstellung ist sichtbar gefüllt, das Log nennt sie trotzdem leer** | Der Bot liest eine andere `config.json`. Er sucht die Datei im Ordner seiner eigenen `.exe` — ein Windows-Dienst würde sonst in `C:\Windows\System32` nachsehen — und sagt beim Start, welche: `Settings read from: …`, darunter je Datei Größe und Zeitpunkt der letzten Änderung. Steht dort nicht die Datei, die du bearbeitet hast, dann bearbeite die dort genannte. Eine zweite Kopie entsteht leicht: ein `bin\Debug\net8.0`-Build neben dem Repository, eine alte Installation neben einer neuen, oder eine Config, die der Editor durch Suche nach oben gefunden hat (er zeigt seinen Ordner als *Loaded from …*). Ein `last changed` von vor Wochen, obwohl du gerade gespeichert hast, bedeutet dasselbe. Darum trägt jede Prüfwarnung den vollen Pfad. |
| **Bot beendet sich gleich nach dem Start, im Log steht „the wake word model could not be loaded"** | Der Ordner in `VoskModelPath` fehlt oder enthält kein Vosk-Modell. Das Log nennt den Ordner und was zu tun ist; ein Modellordner enthält `am\`, `conf\`, `graph\` und `ivector\`. Nach einer `-slim`-Installation muss das Modell separat geladen werden. |
| **Bot erscheint nicht in der SRS-Clientliste** | Falscher `SrsHost`/`SrsPort`, Server läuft nicht, oder Firewall. Verbindungszeile im Log prüfen. |
| **Bot verhört dieselben Wörter immer wieder** | Im Konfigurationseditor CH7 öffnen: Die Liste der Fehlschläge zeigt, was er gehört hat, das Häufigste zuerst. *Correct it* macht daraus eine Korrektur in `corrections.json` (5.4). Bei Rufzeichen prüfen, dass der SRS-Name so geschrieben ist, wie er gesprochen wird — knappe Verfehlungen werden auf den SRS-Namen hin korrigiert. |
| **Bot beantwortet die falsche Anfrage, wenn er dich nicht verstanden hat** | Eine Auslösephrase steht in `vocabulary.json` — siehe [5.3](#53-vocabularyjson). Der Bot warnt beim Start davor, der Konfigurationseditor markiert es rot. Die `[STT]`-Zeile im Log zeigt, was tatsächlich transkribiert wurde, die `[Intel]`-Zeile darunter nennt die Auslösephrase, die gegriffen hat. |
| **Bot reagiert auf gar nichts** | `VoskModelPath` leer oder falsch (das Log sagt es beim Start), falsche Frequenz/Modulation, oder ein Hotword, das das Sprachmodell nicht kennt — beim Start auf `[Hotword] WARNING` achten, siehe [Kapitel 12](#12-hotword-genauigkeit). |
| **Hotword wird nur manchmal erkannt** | Zuerst auf `[Hotword]`-Zeilen achten: Sie nennen, was stattdessen gehört wurde, fertig zum Eintragen. Danach das Modell — auf `Standard` wechseln (`-VoskModelSize Standard`), vorher den alten Modellordner löschen; das kleine ist mit Abstand die häufigste Ursache. Systematisch nachmessen: [Kapitel 12](#12-hotword-genauigkeit). |
| **Ein Radio reagiert auf das falsche Hotword** | Fast immer eine Fehltranskription des schwachen Modells — `[STT]` prüfen. Schlüsselwörter werden als ganze Wörter verglichen, ein längeres Wort löst also nicht aus. |
| **Keine Antwort, im Log ein Gemini-Fehler** | Key fehlt/ungültig oder Kontingent erschöpft. `GeminiFallbackModel` setzen oder auf die Zurücksetzung warten. |
| **Antwort wird erzeugt, aber nie gehört** | `ExternalAudioExePath` falsch oder TTS-Stimme nicht installiert. Auf CH1 **Detect SRS installation** drücken, dann eine Aussendung manuell testen (siehe [Kapitel 4](#4-erster-start)). Das Log nennt den gefundenen Pfad, wenn der eingetragene nicht existiert. |
| **Bot antwortet auf seine eigenen Antworten** | Die eigene Stimme wird ignoriert, sie kommt also über einen Piloten zurück, der neben einem Lautsprecher sendet: `[Hotword Detected]` nennt ihn. Ein Headset behebt es. Steht dort der Bot, bitte mit Log melden. |
| **Zahlen werden heruntergerattert / sind schwer verständlich** | `DcsIntelSlowSpeech` einschalten (GUI: CH8 → **Tactical replies** → *Slow, clearly spoken numbers*). Ist die Stimme insgesamt zu schnell, eine andere `VoiceName` probieren oder — falls deine SRS-Version das kann — einen Tempo-Parameter über `ExternalAudioExtraArgs` setzen. |
| **Der Tower sagt nach Start oder Landung nichts** | Die Startzeile `[Tower] Tower calls active` prüfen — sonst fehlt DCS-gRPC oder ein Platz-Radio. Mit Debug-Logging sagt `[Tower]`, warum ein Ereignis still blieb: meist war der Pilot in SRS nicht auf der Tower-Frequenz, oder der Platz hat keinen nach ihm benannten Tower, während es mehrere Platz-Radios gibt. |
| **Eine Piper-Stimme spricht stattdessen mit der Windows-Stimme** | Die `[Piper]`-Zeile nennt den Grund: Piper oder die Stimme nicht geladen, oder Piper ist gescheitert. Auf CH5 → Piper voices laden, in dem Editor, der mit dem Ordner des Bots arbeitet — Piper wird nur in dessen Unterordner `piper\` gesucht. |
| **Ein Radio ist nach dem Setzen einer Stimme verstummt** | Den Stimmennamen hat dieser Rechner nicht. **List available voices** auf CH4 drücken und einen Namen aus dieser Liste verwenden — die „natürlichen“ Windows-Stimmen sind meist nicht dabei. Das Startup-Log nennt die Stimme jedes Radios, `[ExternalAudio:ERR]`-Zeilen zeigen die Beschwerde des Tools. |
| **„Where is X" wird mit „say again, which aircraft?" beantwortet** | Der Name muss hinter der Triggerphrase stehen: *„where is Springfield 2-1"*, nicht *„Springfield 2-1, where is he"*. Siehe [7 → Wo ist jemand](#wo-ist-jemand). |
| **„Where is X" ergibt „unable to identify your coalition"** | Der Anrufer steht in der SRS-Clientliste nicht auf Rot oder Blau — typischerweise ein Zuschauerslot. Diese Anfrage lehnt ab statt eine Seite zu raten. |
| **„Where is X" findet nie einen KI-Wingman** | So gewollt: gemeldet werden nur menschliche Spieler. |
| **Der Bot antwortet „standby, working other traffic" und ignoriert mich danach** | Das Rate-Limit pro Pilot. Das Log nennt die Wartezeit (`[Rate limit]`). Auf CH5 `RateLimitMaxRequests` erhöhen oder `RateLimitWindowSeconds` senken, wenn es für deinen Server zu streng ist. |
| **Alle Radios sprechen mit derselben Stimme** | `Radios[].Voice` ist bei allen leer, sie fallen also auf die globale `VoiceName` zurück. Pro Radio auf CH4 setzen. |
| **Antwort kommt sehr spät** | 2–5 s sind normal. Zwischenansage aktivieren, damit Piloten wissen, dass sie gehört wurden. |
| **Threat-Circle-Warnungen kommen nie an** | Im Log nach `[ThreatCircle]`-Zeilen sehen, die jeden Durchlauf protokollieren. Meist lässt sich das Flugzeug des Piloten nicht seinem SRS-Namen zuordnen (der Kreis braucht es als Mittelpunkt), oder der Kreis ist bereits abgelaufen. |
| **Taktische Anfragen liefern „no tactical data“** | DCS-gRPC läuft nicht, keine Mission geladen, falsche Adresse, oder `DcsGrpcEnabled` aus. Auf CH8 → **Server & test** testen. |
| **Taktische Antworten nutzen immer Bullseye statt BRAA** | Dein SRS-Name ließ sich keinem DCS-Spielernamen zuordnen. Namen angleichen oder die Trennzeichen-Konvention nutzen (`CALLSIGN 1-1 \| handle`). Am schnellsten bestätigt: *„radio check“* rufen — *„no radar contact on you“* heißt genau das. |
| **`recordings\` oder `logs\` haben die Platte gefüllt** | Sollte nicht mehr passieren: Beide werden beim Start und stündlich aufgeräumt. Die `[Retention]`-Zeilen im Log prüfen, und dass `RecordingRetentionDays`/`RecordingRetentionMaxMb` nicht beide `0` sind. |
| **Die Antwort auf `radio check` ist nicht die auf CH6 eingestellte** | Eine Zeile `radio check` in der `phrases.json` hat absichtlich Vorrang vor der eingebauten Antwort. Zeile löschen, um das eingebaute Verhalten zu bekommen. |
| **„Picture clean“, obwohl Feinde in der Luft sind** | Die konfigurierte AWACS-Einheit ist spielergeflogen oder existiert nicht, dazu eine zu enge Reichweitengrenze. Zum Test `DcsIntelAwacsUnitName` leeren oder `DcsIntelMaxRangeNm` erhöhen. |
| **Dienst startet nicht** | Meist ein Pfadproblem: Auf CH2 die registrierte EXE prüfen und ob die `config.json` in *diesem* Ordner liegt. |
| **Dienst lässt sich nicht entfernen** | Etwas hält noch ein Handle darauf (services.msc, Task-Manager). Beides schließen und erneut versuchen; ein Neustart räumt es immer auf. |
| **GUI meldet „config.json exists but has invalid JSON“** | Absicht: Der Editor weigert sich, eine kaputte Datei mit Standardwerten zu überschreiben. Syntax korrigieren (das Log nennt die Stelle) und neu laden. |
| **Aussendung an einen entfernten SRS-Server kommt nicht an** | `DCS-SR-ExternalAudio.exe` wird derzeit ohne Serverparameter aufgerufen und sendet damit an `127.0.0.1`. Bei entferntem SRS-Server bleiben die Antworten lokal. Den richtigen Parameternamen in `--help` nachsehen und einbauen lassen. |
| **Funkrad: eine Meldung sagt *"Picture" was not sent*** | DCS ist nicht als Client mit einem Server verbunden (Einzelspieler, oder die Mission selbst gehostet), oder dem geflogenen DCS fehlt der Hook. Das Funkrad-Setup erneut ausführen, dieses DCS anhaken, DCS neu starten. |
| **Funkrad: die Anfrage steht in meinem Chat, aber es kommt keine Antwort** | Die Serverseite: `ChatBridgeEnabled` aus, `ChatBridgeFolder` falsch oder der Server-Hook fehlt — das Server-Log zeigt für jede angekommene Anfrage eine `[Chat]`-Zeile. Außerdem prüfen, ob `Callsign` in `wheel.json` eines der Rufzeichen des Bots ist. |
| **Funkrad: ein Segment ist ausgegraut** | Der Bot hat kein Funkgerät, das diese Art Call beantwortet (CH4: *Tactical*, *Airfield*), oder bei *Off* läuft kein eigener Threat Circle. Der Grund steht unter dem Segment. |
| **Funkrad öffnet sich nicht** | Es reagiert nur, solange DCS im Vordergrund ist, und DCS muss im Fenster oder randlos laufen. Prüfen, ob das Symbol im Infobereich da ist (Autostart ist eine Wahl im Setup), dann sein Statusfenster öffnen: Die Lampe zeigt, ob Taste oder Knopf überhaupt ankommen, die Checks, was sonst fehlt. Eine versehentlich angelernte Taste: dort *Reset…*, oder *Reset the Darkstar Radio Wheel's keys* im Startmenü. |

Kommst du nicht weiter: Die Logdatei samt den `[STT]`-Zeilen rund um den Fehler erklärt das meiste — und genau das gehört in einen Fehlerbericht (mit geschwärztem `GeminiApiKey`, `DiscordWebhookUrl` und `DcsGrpcApiKey`).

---

## 12. Hotword-Genauigkeit

Ein Hotword, das nicht anspringt — oder anspringt, obwohl niemand es gesagt hat — ist die häufigste Beschwerde über so einen Aufbau. Vier Dinge entscheiden darüber, in dieser Reihenfolge — oder es spielt gar keine Rolle:

### 12.0 Die Sprechtaste genügt

Am sichersten hilft gegen ein überhörtes Hotword, keines zu brauchen. **CH4 Radios → „The transmit key is enough — answer without the wake word"** (`Radios[].AnswerWithoutWakeWord`) lässt die Transkription entscheiden statt des kleinen Offline-Modells. Taste drücken, fragen, loslassen: *„Request bogey dope."*

- **Beantwortet:** jede Anfrage, die dieses Radio bedient, feste Phrasen, Radio Check, *Say again*, Check-in — und alles, in dessen Transkript das Hotword oder das Rufzeichen steht, in jeder akzeptierten Schreibweise.
- **In Ruhe gelassen:** alles andere. Piloten, die miteinander reden, bekommen kein „Say again" und keine Ersatzantwort; im Log steht eine Zeile `[Radio] … not answered`.
- **Eine freie Frage** („how is the weather over the target") braucht das Rufzeichen: *„Overlord, how is …"*.

Gedacht ist das für eine Frequenz, die dem Bot gehört. Auf einer Staffelfrequenz fragt ein Pilot, der seinem Wingman von einem *Picture* erzählt, aus Sicht des Bots nach einem.

> **Mit Gemini geht jede Aussendung auf dieser Frequenz an Google** und zählt gegen das Kontingent, auch Gespräche zwischen Piloten. Die `[Privacy]`-Zeilen beim Start nennen die Frequenz. Mit Whisper bleibt alles auf deinem Rechner.

Eine Zwischenansage gibt es bei so einer Anfrage nicht, und das Anfragelimit des Piloten zählt sie erst, wenn feststeht, dass es eine ist.

### 12.1 Die Modellgröße (mit Abstand der größte Effekt)

Das kleine Modell (~40 MB) ist ein Kompromiss für Rechner, die nichts übrig haben. Es verhört sich leicht, und jedes Verhören ist eine Gelegenheit, dein Schlüsselwort entweder zu überhören oder zu erfinden. Der Wechsel auf `Standard` (~1,8 GB) klärt die Sache meist:

```powershell
.\setup-dev-environment.ps1 -VoskModelSize Standard    # aus dem Quellcode
.\build-installer.ps1 -VoskModelSize Standard          # in einen neuen Installer
```

Vorher den alten Modellordner löschen, dann `VoskModelPath` auf den neuen zeigen lassen.

### 12.2 Audio-Aufbereitung (CH5 Speech → „Audio preparation")

SRS liefert 48 kHz, Vosk will 16 kHz. Der Weg dorthin bedeutet, zwei von drei Samples wegzuwerfen — und was im Original über 8 kHz liegt, verschwindet dabei nicht einfach. Es klappt als Spiegelbild in den hörbaren Bereich zurück: 10 kHz erscheint wieder bei 6 kHz, 11 kHz bei 5 kHz, 12 kHz bei 4 kHz. Genau dort werden Konsonanten unterschieden — deshalb äußert sich der Effekt als verhörte Wörter und nicht als hörbares Rauschen.

| Einstellung | Wirkung |
|---|---|
| **Low-pass** (Standard) | Filtert zuerst, sodass über 8 kHz nichts mehr übrig ist, das zurückklappen könnte. Gegen Testtöne gemessen liegen die Faltungsprodukte 60–79 dB darunter. |
| **Average** (alt) | Das frühere Verhalten: drei Samples mitteln, zwei wegwerfen. Gleich gemessen liegen die Faltungsprodukte nur 5–22 dB darunter, das meiste kommt also durch. |

`Average` ist für genau einen Zweck erhalten: den Vergleich beider Wege an deinen eigenen Aufnahmen (siehe 12.4). Sonst gibt es keinen Grund dafür.

### 12.3 Leise Piloten (optional)

**„Even out quiet pilots"** verstärkt Aussendungen, die zu leise für die Erkennung ankommen. Bewusst standardmäßig aus: jede automatische Verstärkung hebt auch Hintergrundgeräusche, und in den Sprachbereich gehobenes Rauschen ist genau das, was Hotwords erzeugt, die niemand gesagt hat. Wer es einschaltet, sollte danach auf Fehlauslösungen achten. Das transkribierte und gespeicherte Audio bleibt unberührt — es betrifft nur, was der Detektor hört.

### 12.3b Ein zweiter Blick auf verpasste Rufe

Du hörst das Hotword in einer `_missed_`-Aufnahme klar, der Bot aber nicht? So arbeitet der Erkenner: Er schreibt mit, jedes englische Wort konkurriert, und ein Hotword mit Akzent verliert gegen die gewöhnlichen Wörter, die am nächsten kommen. Eine verpasste Aussendung wird deshalb noch einmal durchgegangen (**CH5 → „Second look at missed calls"**, `HotwordSecondLook`, standardmäßig an), wobei nur das Hotword und „etwas anderes" zugelassen sind.

Das findet mehr und irrt öfter, deshalb antwortet es nie von selbst. Die Aussendung wird transkribiert und nur beantwortet, wenn im Text das Hotword, das Rufzeichen oder eine Anfrage steht, die dieses Radio bedient. Im Log steht `[Hotword] … second look at "Enfield 1-1"`, danach `[Radio] … answering` oder `not answered`. Mit Gemini ist das jedes Mal eine Aussendung mehr, die an Google geht.

Allein auf das Hotword zu hören geht nur mit einem **kleinen** Modell; ein großes geht nur Beinahe-Treffern nach.

### 12.4 Was das Log schon verrät

Bevor man etwas aufsetzt: Der Bot führt im Betrieb Buch über sein eigenes Zuhören und schreibt es ins Log. Eine Zeile alle fünfundzwanzig Aussendungen, und das ganze Bild beim Beenden:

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

**Die Wiederholungszahl ist die ehrliche.** Alles andere ist die Meinung des Bots über sich selbst; ein Pilot, der vier Sekunden später erneut sendet, sagt damit, dass die Antwort nichts taugte. Ist diese Zahl hoch, während der Prozentsatz gut aussieht, antwortet der Bot selbstbewusst auf das Falsche — ein anderer Fehler als gar nicht zu hören.

**Die Liste unten ist der verwertbare Teil.** Das sind die Wörter, die der Transkriber wirklich geliefert hat; eine Schreibweise von dort lässt sich direkt in eine Triggerliste oder in `KeywordVariants` übernehmen ([12.5](#125-akzent-akzeptieren-wie-das-wort-wirklich-ankommt)). Die sechs Verhörer oben sind sechs Calls, die unbemerkt an Gemini durchgereicht wurden.

Prozentsätze beginnen bei zehn Aussendungen, denn ein verstandener Call von einem ist keine hundert Prozent von irgendetwas. Einschalten muss man nichts, und die letzten 2.000 Aussendungen werden behalten.

Das deckt Stufe 2 und 3 ab — Transkription und Zuordnung. Ein Hotword, das nie auslöst, hinterlässt nichts zum Zählen, und dafür ist der Rest dieses Kapitels da.

### 12.4b Das Hotword messen

**Das Log sagt, wenn jemand nah dran war.** Eine Aussendung ohne Hotword, aber mit etwas Ähnlichem, bekommt pro Radio und Schreibweise eine Zeile:

```
[Hotword] 251.000 MHz: "Enfield 1-1" was heard saying "overload", which is close to "overlord" but not accepted. If that was a call, add it under "Also accept as the wake word" (CH4/CH5).
```

Mit eingeschaltetem Debug-Log steht jede Aussendung ohne Hotword mit dem Gehörten darin. Zum richtigen Messen dienen Aufnahmen:

**„Save every transmission to `recordings\`"** (CH5 Speech) einschalten und eine Weile normal fliegen. Der Bot schreibt eine WAV-Datei pro Aussendung, benannt nach dem, was passiert ist:

- `..._hit_...` — das Hotword hat ausgelöst.
- `..._missed_...` — jemand hat gesendet und es hat nicht ausgelöst. Das sind die interessanten, und ihretwegen gibt es das Ganze. Sie enthalten die ganze Aussendung, bis zu 20 Sekunden. Ältere Versionen behielten nur die letzten zwei Sekunden, meist ohne das Hotword: diese Dateien vor dem Messen löschen.

Dann lässt man den Bot sich selbst bewerten:

```powershell
Darkstar.exe --test-hotword recordings --compare
```

Das schickt jede Aufnahme durch den echten Detektor, in denselben 20-ms-Blöcken wie im Betrieb, mit beiden Audio-Aufbereitungen nebeneinander — und zählt, wie viele wie erwartet herauskommen. Es verbindet sich mit nichts, läuft also auch bedenkenlos, während der Dienst aktiv ist.

```
file                                   expected  Average   LowPass
------------------------------------------------------------------
..._0.000MHz_missed_Enfield 1-1.wav    trigger   MISSED    ok
..._0.000MHz_hit_Springfield 2-1.wav   trigger   ok        ok

Average: 4 of 6 as expected (67%), 2 missed, 0 fired when they shouldn't.
LowPass: 6 of 6 as expected (100%), 0 missed, 0 fired when they shouldn't.
```

`2nd look` in einer Spalte heißt: zuerst verpasst, vom [zweiten Blick](#123b-ein-zweiter-blick-auf-verpasste-rufe) gefunden.

Alle Optionen — keine davon fasst `config.json` an:

| Option | Wirkung |
|---|---|
| `--verbose` | Zeigt, was Vosk tatsächlich transkribiert hat. Meist der Moment, in dem klar wird, was schiefging. |
| `--compare` | Lässt beide Audiowege laufen und stellt sie nebeneinander. |
| `--filter LowPass\|Average` | Nur einen der beiden Wege. |
| `--keyword <wort>` | Ein anderes Hotword. Ohne diese Option wird jede Aufnahme gegen das Hotword des Radios geprüft, dessen Frequenz in ihrem Namen steht. |
| `--variants <a,b,c>` | Andere akzeptierte Schreibweisen — eine Variantenliste ausprobieren, bevor man sie festschreibt (siehe [12.5](#125-akzent-akzeptieren-wie-das-wort-wirklich-ankommt)). |
| `--suggest-variants` | Schlägt Schreibweisen aus den verpassten Aufnahmen vor. Impliziert `--verbose` und endet immer mit 0. |
| `--model <ordner>` | Ein anderes Vosk-Modell — so vergleicht man Modellgrößen an den eigenen Aufnahmen. |
| `--autogain` | Wendet zusätzlich die optionale Verstärkung für leise Piloten an, um zu sehen, ob sie hier hilft. |

`Darkstar.exe --test-hotword` ohne Pfad nimmt den Ordner `recordings`. Exit-Code 0 heißt, alle Erwartungen aus den Dateinamen wurden erfüllt, 2 heißt, mindestens eine nicht — damit lässt sich das Werkzeug in einem Skript als Prüfung verwenden.

Eigene Fälle ergänzt man durch Umbenennen: eine Datei mit `_silence_` im Namen soll *nicht* auslösen. So lässt sich ein Satz Aufnahmen pflegen, der den Bot niemals wecken darf — Motorengeräusch, Funkverkehr anderer Piloten, die eigene Stimme des Bots.

> Aufnahmen kosten etwa 100 KB pro Sekunde Sprache. Sie werden automatisch aufgeräumt (siehe [Kapitel 10](#10-dateien-logs-und-backups)), die Einstellung sollte nach der Messung aber trotzdem wieder aus.

### 12.5 Akzent: akzeptieren, wie das Wort wirklich ankommt

Das ist der Abschnitt für einen Server, dessen Piloten überwiegend keine englischen Muttersprachler sind — also für die meisten deutschsprachigen Server.

Das Hotword läuft durch ein kleines **englisches** Modell. „Overlord" aus einem deutschen Mund kommt typischerweise als eines davon zurück:

```
over lord      ← nur das Leerzeichen ist anders: wird immer akzeptiert
oberlord
of a lord
```

Für den ersten Fall ist nichts zu tun: Wo der Erkenner ein Leerzeichen setzt, spielt keine Rolle, `over lord` ist *Overlord* und `dark star` ist *Darkstar*. Die anderen sind für ihn andere Wörter, und noch deutlicher zu sprechen hilft dagegen nicht.

Deshalb kann ein Radio **mehrere Schreibweisen** seines Hotwords akzeptieren — `VoskKeywordVariants` global, `Radios[].KeywordVariants` pro Radio, oder das Feld *„Also accept as the wake word"* auf CH4/CH5:

```json
"VoskKeyword": "Overlord",
"VoskKeywordVariants": ["oberlord", "overload"]
```

Das ist **kein** Nachtrainieren des Modells. Das Modell hört weiterhin, was es hört; der Bot besteht nur nicht mehr auf einer einzigen Schreibweise davon. (Bei den Anfragen funktioniert das längst so — `DcsIntelBogeyDopeTriggers` enthält absichtlich `"bogie dope"` und `"bogey dobe"`.)

Die Tower haben eine eigene Liste, `TowerKeywordVariants`. Eine Abkürzung in Großbuchstaben, bis zu vier, braucht fürs Buchstabieren keinen Eintrag: `ATC` akzeptiert auch `a t c` und `eighty see`, das sind dieselben Laute.

**Varianten gehören zum Wort, nicht zum Radio.** Ein Radio, das das globale Hotword nutzt, nutzt auch die globalen Varianten. Ein Radio mit eigenem `Keyword` beginnt mit einer leeren Liste — sonst würde ein Tanker auf „Texaco" stillschweigend auf „oberlord" antworten.

#### Die Liste nicht raten — aus den Aufnahmen ablesen

Jede akzeptierte Variante erhöht auch die Fehltriggerrate. Die Liste soll deshalb aus einer Messung kommen, und der Bot ermittelt sie für dich:

```powershell
Darkstar.exe --test-hotword recordings --suggest-variants
```

Er nimmt die Aufnahmen, die auslösen sollten und es nicht taten, sammelt, was das Modell dort tatsächlich gehört hat, und schlägt die Schreibweisen vor, die deinem Hotword ähneln — sortiert nach Häufigkeit:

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

Zwei Dinge an dieser Ausgabe sind wichtig:

- **`edits` ist der Abstand zu deinem Hotword, ohne Leerzeichen gerechnet.** Je kleiner, desto eher ist es wirklich dein verhörtes Wort, und desto sicherer kann man es akzeptieren.
- **Die Spalte `note` ist der eigentliche Zweck.** Ein Kandidat, der auch auf Aufnahmen auftaucht, bei denen niemand den Bot gerufen hat, wird aufgeführt, aber *nicht* empfohlen — und bleibt aus der fertigen Zeile heraus. Ihn zu akzeptieren würde Treffer gegen einen Bot eintauschen, der Leuten ins Wort fällt.

Danach denselben Lauf mit der neuen Liste wiederholen. Die verpassten Aufnahmen sollten jetzt Treffer sein — und deine `_silence_`-Aufnahmen sollten weiterhin still bleiben. **Diese zweite Zahl entscheidet, ob eine Variante es wert war**, also lohnt sich ein Satz `_silence_`-Dateien: Motorengeräusch, Funk anderer Piloten, normales Durcheinander.

> **Hotwords und Triggerphrasen niemals in die `vocabulary.json`.** Diese Liste sagt dem Transkriber, alles, was einem Eintrag bloß *ähnlich klingt*, auf dessen exakte Schreibweise einzuschnappen — aus unverständlichem Audio wird so ein Befehl, den niemand gegeben hat, siehe [5.3](#53-vocabularyjson). Aussprachevarianten gehören in die Varianten- und Triggerlisten, nie ins Vokabular.

Das Startup-Log nennt jede akzeptierte Schreibweise, damit ein Radio, das auf etwas Überraschendes reagiert, auf das zurückgeführt werden kann, worauf es reagieren durfte:

```
251.000 MHz (AM): wake word "Overlord" (also: "oberlord", "overload"), callsign "Overlord", answers: tactical
```

#### Wörter, die das Modell nicht kennt

Vosk liefert immer nur Wörter aus dem Wortschatz seines Modells. Ein erfundenes oder deutsches Hotword steht womöglich nicht darin und kann dann nie erkannt werden, so deutlich man es auch spricht. Der Bot fragt das Modell einmal beim Start:

```
[Hotword] The speech model has no word "darkstar"; "Darkstar" will be recognized as "dark star".
[Hotword] WARNING: the speech model has no word "adlerhorst", so "Adlerhorst" can never be recognized as written. ...
```

Die erste Zeile ist in Ordnung. Bei der zweiten ein Hotword aus gewöhnlichen englischen Wörtern wählen oder die Schreibweise eintragen, die das Modell stattdessen liefert.

#### Was das nicht behebt

Wenn in den Transkripten von `--verbose` überhaupt nichts vorkommt, was dem Hotword ähnelt, helfen Varianten nicht — dann kommt das Modell gar nicht dorthin. Das ist ein Problem der Modellgröße (12.1) oder des Audios (12.2). Ein Hotword, das ein gängiges englisches Wort ist, kommt außerdem häufiger unbeschädigt an als ein erfundenes — bei der Wahl für eine nicht englischsprachige Crew ein Argument.

### 12.6 Wenn es weiterhin nicht stimmt

| Symptom | Wo ansetzen |
|---|---|
| Löst auf andere Wörter aus | Größeres Modell. Schlüsselwörter werden schon als ganze Wörter verglichen, ein längeres Wort mit deinem darin kann also nicht auslösen — `--verbose` zeigt, was wirklich gehört wurde. |
| Löst bei einem bestimmten Piloten nie aus | Zuerst die `[Hotword]`-Zeilen mit seinem Namen. Gibt es keine: sein Pegel, nicht deine Einstellungen — mit einer Aufnahme prüfen, dann 12.3 erwägen. |
| Löst auf die eigenen Antworten aus | Die eigene Stimme wird ignoriert, also hat ein Pilot sie gesendet, neben dessen Mikrofon ein Lautsprecher steht; `[Hotword Detected]` nennt ihn. Ein Headset behebt es. |
| Verpasst nur bei Nicht-Muttersprachlern | [12.5](#125-akzent-akzeptieren-wie-das-wort-wirklich-ankommt) — die Schreibweisen akzeptieren, die das Modell wirklich produziert, aus den Aufnahmen ermittelt. |
| Zwei Radios reagieren auf das Hotword des anderen | Fast immer ein Verhören des schwachen Modells; `--verbose` bestätigt es. |

---

## 13. Kosten, Grenzen und Datenschutz

- **Was Geld kostet:** im Normalbetrieb nichts. Vosk, SRS und DCS-gRPC sind kostenlos und laufen lokal; Geminis Freikontingent reicht für Tests und kleine Gruppen. Bei starker Nutzung kann das Tageskontingent überschritten werden — dafür gibt es `GeminiFallbackModel`.
- **Was deinen Rechner verlässt:** mit Gemini die aufgenommene Aussendung nach Auslösen des Hotwords – jede, denn sie muss transkribiert werden, bevor der Bot weiß, was gefragt wurde, und die ohne Hotword auf einem Radio mit `AnswerWithoutWakeWord` oder wenn ein zweiter Blick (`HotwordSecondLook`) es darin vermutet – und mit `SpeechMissionHints` die Rufzeichen der Piloten auf SRS und die Flugplatznamen der Mission als Schreibhinweise. Die Suche nach dem Hotword geschieht vollständig lokal. Mit `SpeechEngine` auf Whisper verlässt nichts davon den Rechner. Die `[Privacy]`-Zeile bei jedem Start sagt, was mit deinen Einstellungen hinausgeht.
- **Was protokolliert wird:** Der erkannte Text jeder verarbeiteten Anfrage landet in der Logdatei. Falls das in deiner Gruppe relevant ist, sag es den Leuten — oder schalte das Logging über `LoggingEnabled` ab.
- **Grenzen, die man kennen sollte:** Die Antworten nutzen Windows-TTS, die Qualität hängt also von den installierten Stimmen ab. Vosk arbeitet am besten mit englischer Sprache. Die taktischen Antworten sind nur so gut wie die Daten, die DCS bereitstellt.

---

## Weiterführend

- [README.de.md](../README.de.md) — Projektüberblick
- [configuration.md](configuration.md) — Konfigurationsreferenz
- [gui.md](gui.md) — der Konfigurationseditor im Detail
- [contributing.md](contributing.md) — Entwicklungshinweise
- [building-the-installer.md](building-the-installer.md) — Installer bauen
- [changelog.md](changelog.md) — Änderungen

Lizenz: GPL-3.0 — siehe [LICENSE](../LICENSE).
