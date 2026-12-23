<p align="center">
    <img src="docs/images/darkstar2.jpg" width="480" alt="D.A.R.K.S.T.A.R.">
</p>

# D.A.R.K.S.T.A.R.

**D**igital **A**ssistant for **R**adio **K**eyword-activated **S**peech **T**ranscription **A**nd **R**esponse

*🇬🇧 [This page in English](README.md)*

Ein sprachgesteuerter Funk-Assistent für [DCS World](https://www.digitalcombatsimulator.com/), der sich als External-AWACS-Client mit einem [DCS-SimpleRadio-Standalone](https://github.com/ciribob/DCS-SimpleRadio-Standalone)-Server (SRS) verbindet.

Ein Pilot drückt auf einer überwachten Frequenz die Sendetaste, sagt das Hotword und stellt eine Frage — der Bot transkribiert sie, ermittelt eine Antwort und funkt sie mit synthetischer Stimme zurück.

> *„Overlord, bogey dope."*
> *„Enfield 1-1, this is Overlord… Bogey, bearing zero, niner, zero, thirty five miles, twenty two thousand, hot, group of two, type MiG-29."*

## 📖 Dokumentation

**Alles steht im Handbuch — Installation, jede Einstellung, Bedienung am Funk, Fehlersuche:**

### → **[Vollständiges Handbuch (Deutsch)](docs/manual-de.md)** · **[Full manual (English)](docs/manual-en.md)**

**Für deine Piloten:** ein dreiseitiges Handout mit allen Calls — [Kneeboard & Handout](docs/kneeboard/README.de.md), fertig für DCS oder zum Ausdrucken.

Nachschlagewerke: [Konfigurationsfelder](docs/configuration.md) · [Konfigurationseditor](docs/gui.md) · [Installer bauen](docs/building-the-installer.md) · [Mitarbeiten](docs/contributing.md) · [Änderungen](docs/changelog.md) *(englisch)*

## Funktionen

| | |
|---|---|
| 🎙️ **Hotword offline** | [Vosk](https://alphacephei.com/vosk/) transkribiert lokal und achtet auf dein Schlüsselwort. Kein Account, keine Kosten pro Anfrage, kein Audio verlässt dafür den Rechner. |
| 📈 **Messbare Genauigkeit** | Richtige Anti-Aliasing-Filterung im Detektor-Audio, plus `--test-hotword`, um echte Aufnahmen erneut durchlaufen zu lassen und Treffer und Fehlschläge zu zählen statt zu raten. |
| 🗣️ **Für Nicht-Muttersprachler gebaut** | Ein Hotword kann die Schreibweisen akzeptieren, die der Erkenner wirklich produziert („over lord" für „Overlord"), und `--suggest-variants` ermittelt diese Liste aus deinen eigenen Aufnahmen — inklusive Warnung bei Varianten, die Fehltrigger verursachen würden. |
| 🛰️ **Antworten aus der laufenden Mission** | „bogey dope", „picture", „threat check" und „alpha check" aus echten DCS-Daten über [DCS-gRPC](https://github.com/DCS-gRPC/rust-server) — BRAA mit Aspect vom eigenen Flugzeug aus oder im Bullseye-Format. |
| 🤝 **Wo ist mein Rottenflieger?** | Optional, standardmäßig aus: die Position eines anderen menschlichen Spielers deiner Seite, gemessen von deinem Flugzeug. Nie KI, nie die Gegenseite, und nie für einen Anrufer, dessen Seite nicht bestimmbar ist. |
| ✅ **Radio Check, der etwas aussagt** | „Loud and clear" auf jeder Frequenz — und mit Missionsdaten dazu, ob der Bot dich wirklich auf dem Schirm hat. Antwortet, bevor irgendetwas anderes schiefgehen kann. |
| 🛫 **Bahn in Benutzung, ATIS und Rollen** | Echter Wind, Temperatur und Druck, plus das Bahnende, das der Wind tatsächlich begünstigt; Rollanweisungen zu dieser Bahn oder zu einem freien Abstellplatz, aus den Rollnetzen von DCS selbst — und auf Wunsch ein Tower, der nach dem Start „airborne, contact Overlord“ und nach der Landung „welcome back“ sagt, ganz von selbst. |
| 🎯 **Bodenziele mit Koordinaten** | „High value target near waypoint three": das gefährlichste Bodenziel, das die Mission markiert, oder die SAM-Stellung, beim Piloten, an einem Wegpunkt oder entlang der Route — Koordinaten im Format, das das Muster annimmt (MGRS, DDM oder DMS), gesprochen und als Text. Standardmäßig aus. |
| ⭕ **Threat Circle** | Ein Pilot schaltet eine mitfliegende Überwachung scharf („threat circle forty miles") und wird gewarnt, sobald ein Feind eindringt. |
| 📻 **Mehrere Radios gleichzeitig** | Jede Frequenz mit eigenem Hotword, Rufzeichen, **eigener Stimme**, Gesprächsverlauf **und Aufgabe** — Taktik auf der AWACS-Frequenz, Bahn und ATIS auf dem Tower. Drei Radios klingen nach drei Personen — und jede Stimme lässt sich im Konfigurationseditor anhören, bevor sie auf Sendung geht. Wer den falschen anruft, wird weitergeleitet. |
| 🤔 **Fragt nach statt zu raten** | Eine Anfrage, bei der er unsicher ist, wird nicht beantwortet, sondern nachgefragt — „say again, did you request bogey dope?“ — und nach „affirm“ ausgeführt. Die Spracherkennung kennt die Rufzeichen und Flugplätze im Spiel, falsch geschriebene Funkwörter und knapp verfehlte Rufzeichen werden korrigiert, Antworten nennen, was verstanden wurde — und was er immer wieder verhört, wird mit einem Klick zur Korrektur. |
| 💬 **Feste Phrasen oder freie Antworten** | Bekannte Frage-/Antwortpaare werden direkt bedient; alles andere geht an Google Gemini oder wird abgelehnt — deine Entscheidung. |
| 🔒 **Transkription in der Cloud oder auf der Maschine** | Standardmäßig Google Gemini; mit `SpeechEngine = "Whisper"` lokal — kein Key, kein Kontingent, keine Spielerstimme verlässt den PC. |
| 🎯 **Realistische Sensorlogik** | Nur melden, was eine konfigurierte KI-AWACS tatsächlich erfasst — oder alles, was in der Mission fliegt. |
| ⌨️ **Anfragen über den Chat** | `@Overlord picture` in den DCS-Chat getippt bekommt dieselbe Antwort wie der Funkspruch. Ein kleiner Server-Hook versteckt die Zeile vor allen anderen — der Weg für einen Piloten, bei dem Mikrofon oder Aussprache nicht mitspielen. |
| 🎡 **Funkrad** | Ein kleines Programm für den PC des Piloten zeigt die Calls als Rad über DCS: mit einer Taste oder einem HOTAS-Knopf öffnen, mit dem Hat oder den Zifferntasten wählen — Position und Bodenziele, Radius des Threat Circle und Platz-Calls in eigenen Unterrädern —, und die Anfrage geht über den Chat raus. Graut aus, was der Server nicht beantworten würde; `Enter` wiederholt den letzten Call. Klickt durch und nimmt nie den Fokus. |
| 🛡️ **Koalitionsbewusst** | Kann die Gegenseite vollständig ignorieren, so wie es ein echter Funkkreis täte. |
| 🖥️ **Konfigurationseditor** | Desktop-GUI für jede Einstellung, mit Suche (Strg+K) und Setup-Checkliste, DCS-gRPC-Verbindungstest, nur lesendem Missionsdaten-Explorer, Dienstverwaltung per Knopfdruck, Profilen, Backup und Wiederherstellung des ganzen Setups sowie dunklem und hellem Farbschema. |
| 🪶 **Handout für deine Piloten** | Drei Kneeboard-Seiten, deutsch und englisch, mit jedem Call im Wortlaut, was er tut und wie die Antwort klingt — [PNGs für `Saved Games\DCS\Kneeboard\` und ein PDF zum Drucken](docs/kneeboard/README.de.md). |
| 📦 **Installer in einer Datei** | Eine `Setup.exe`, die auf einem nackten Windows alle Laufzeitabhängigkeiten mitinstalliert. |

## Installation

1. **`DARKSTAR-Setup-<Version>.exe`** von der [Releases](../../releases)-Seite herunterladen. (Piloten, die das Funkrad wollen, nehmen stattdessen `DARKSTAR-Wheel-Setup-<Version>.exe`.)
2. Ausführen — sie installiert Bot, Konfigurationseditor, ein Sprachmodell und jede fehlende Runtime und legt eine `config.json` an, die schon auf das Modell und auf deine SRS-Installation zeigt.
3. Konfigurationseditor öffnen — er startet mit einer Setup-Checkliste —, SRS-Server, Radios und Gemini-API-Key eintragen, speichern, starten.

Schritt für Schritt, samt allem, was schiefgehen kann: **[Handbuch, Kapitel 3](docs/manual-de.md#3-installation)**.

## Voraussetzungen

| | Wofür | Anmerkung |
|---|---|---|
| **Windows** | alles | Antworten laufen über `DCS-SR-ExternalAudio.exe` und Windows-TTS-Stimmen — oder Pipers natürliche neuronale Stimmen, mit einem Klick im Konfigurationseditor geladen. |
| **SRS-Server** | alles | Samt `ExternalAudio\DCS-SR-ExternalAudio.exe`, worüber der Bot sendet — der Installer findet die Datei selbst. |
| **[Gemini-API-Key](https://aistudio.google.com/apikey)** | Transkription, freie Antworten | Die kostenlose Stufe reicht für Tests und kleine Gruppen. Entfällt, wenn du lokal transkribierst — siehe die Zeile darunter. |
| **[Whisper-Modell](https://huggingface.co/ggerganov/whisper.cpp)** *(optional)* | Transkription, lokal | Die Alternative zum Key: `SpeechEngine = "Whisper"`, kein Account, kein Kontingent, nichts verlässt die Maschine. Frei formulierte Antworten entfallen dafür. |
| **[Vosk-Modell](https://alphacephei.com/vosk/models)** | Hotword | Liegt dem Installer bei. Offline, kostenlos, ohne Account. |
| .NET 8 Desktop Runtime, VC++ Redistributable, WebView2 | Betrieb von Bot und GUI | Werden vom Installer **automatisch** nachinstalliert, falls sie fehlen. |
| **[DCS-gRPC](https://github.com/DCS-gRPC/rust-server)** | taktische Antworten, Threat Circle | Optional. Ohne läuft alles andere trotzdem. |
| [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0) + Visual Studio 2022 | nur zum Bauen aus dem Quellcode | Für die reine *Nutzung* nicht nötig. |

## Projektaufbau

```
src/
  ├── Darkstar.Bot/          Der Bot: SRS-Verbindung, Audio, Hotword, Antworten (ergibt Darkstar.exe)
  ├── Darkstar.Core/         Gemeinsame Bibliothek: Konfiguration, Phrasen, Logging, DCS-gRPC, Dienstverwaltung
  ├── Darkstar.Gui/          Konfigurationseditor (Blazor Hybrid über WPF)
  ├── Darkstar.Tests/        Die Testsuite — dotnet run --project src/Darkstar.Tests
  └── Darkstar.Wheel/        Das Funkrad für den PC des Piloten (baut Darkstar.Wheel.exe)
dcs/Scripts/Hooks/           DCS-Hooks: die Chat-Brücke für den Server, der des Funkrads für den Piloten
installer/                   Inno-Setup-Skript für die auslieferbare Setup.exe
docs/                        Die gesamte Dokumentation, mit images/ und kneeboard/
.github/workflows/           Baut und testet jeden Push
build-installer.ps1          Baut die Setup.exe (Release, Abhängigkeiten, Sprachmodell, ein Befehl)
setup-dev-environment.ps1    Richtet einen Entwicklungsrechner ein
```

Jedes Projekt liegt in einem eigenen Ordner unter `src/`, keines über einem anderen — ein Projekt oberhalb eines anderen kompiliert dessen Quellen mit, und zwar mit Fehlermeldungen, die nichts mit der Ursache zu tun haben. Im Wurzelverzeichnis liegt kein Code, ein Test sichert das ab.

### Tests ausführen

```powershell
dotnet run --project src/Darkstar.Tests
```

Gibt ein lesbares Protokoll aus und endet mit 0, wenn alles gehalten hat. Dafür braucht es keinen SRS-Server, kein DCS, keinen Gemini-Key und kein Sprachmodell — geprüft werden Rechenwege, gesprochene Sätze, und ob Code und Dokumentation noch übereinstimmen.

## Lizenz

GPL-3.0 — siehe [LICENSE](LICENSE).
