# Building the D.A.R.K.S.T.A.R. installer

> **Just want to install the bot?** Download `DARKSTAR-Setup-<version>.exe` from the Releases page
> instead — see [manual-en.md, chapter 3](manual-en.md#3-installation). This page is about
> *producing* that file.

*Part of the D.A.R.K.S.T.A.R. documentation — see the [manual](manual-en.md).*

This produces a normal Windows `Setup.exe` (via [Inno Setup](https://jrsoftware.org/isinfo.php),
free) that installs the bot (and optionally the config GUI + Vosk model + Windows Service) on a
target server, **including every runtime dependency both need** - the target machine only needs
to be Windows itself, nothing has to be pre-installed by hand.

## The short way: one command

From the repository root, in PowerShell:

```powershell
.\build-installer.ps1
```

Run like that, without parameters, it first asks six questions in the console — the version
(suggested: the one after the newest installer in `installer\output\`), the speech model (saying
which one is already downloaded), whether to build the radio wheel's setup, whether to download
missing runtime installers, debug symbols, and a clean build. Then it shows the plan and the
command line that builds the same without questions, and asks: **B**uild, **D**ry run, or
**A**bort. Any parameter skips the questions (`-Wizard` asks anyway, with the given values as the
suggestions); `-NoWizard` builds with the defaults; a console without input never asks.

That script does everything below for you: it checks the prerequisites, publishes the bot, the
GUI and the radio wheel **in Release** (never Debug), downloads the three dependency installers and
a Vosk model, and compiles the two `.iss` files in `installer\`.
The result is two files in `installer\output\`: `DARKSTAR-Setup-<version>.exe` for the server, and
`DARKSTAR-Wheel-Setup-<version>.exe` for the pilots (see [the radio wheel's setup](#the-radio-wheels-setup)).

| Parameter | Default | Purpose |
|---|---|---|
| `-ProjectRoot` | the script's own folder | Which source tree to build. Only needed when the script is run from somewhere else. |
| `-VoskModelSize` | `Small` | Which model gets bundled. `Standard` is the recommended one for real use but makes a ~1.8 GB installer. The size is recorded in `installer\vosk-model.size`; asking for another one replaces the model in `installer\vosk-model\` (a model from before that file existed is kept whatever the size — delete the folder to change it). |
| `-Version` | `1.0` | Stamped into the installer and its file name. |
| `-Slim` / `-SkipVoskModel` | off | Slim installer without a bundled model: a few MB instead of up to ~2 GB. Produces `DARKSTAR-Setup-<version>-slim.exe`; `VoskModelPath` then has to be set by hand on the target machine. |
| `-SkipDependencyDownload` | off | Don't fetch the dependency installers; anything missing simply isn't bundled. |
| `-Clean` | off | Delete previous publish output and installers first, plus the `obj\` and `bin\` folders of every project — so it really is a build from scratch, not just a fresh copy of a stale one. |
| `-WithSymbols` | off | Keep the `.pdb` debug symbols and the XML documentation in the installed files. Left out by default — see below. |
| `-SkipWheel` | off | Build only the server installer. Saves a publish and a compile when the wheel has not changed. |
| `-DryRun` | off | Only check prerequisites and print the plan. |
| `-Wizard` | on without parameters | Ask for the options one at a time; parameters given become the suggestions. |
| `-NoWizard` | off | Never ask: a run without parameters builds with the defaults (scheduled builds, CI). |

It is safe to re-run: every step skips itself when its result is already in place. To swap the
bundled model for a different size, delete `installer\vosk-model\` first.

Needed on the build machine: the **.NET 8 SDK** and **Inno Setup 7** (either edition; the
64-bit one is the recommended download). Inno Setup 6 may stay installed next to it — it is not
used. The script collects every `ISCC.exe` it can find — from every `Inno Setup …` uninstall
registry entry, in both registry views and per user (which is what winget makes when it cannot
elevate), from `Inno Setup*` folders in both `Program Files` folders and `%LOCALAPPDATA%\Programs`,
and from the `PATH` — asks each for its version, and takes the newest one of 7 or later. If there
is none, it says which older version it found, lists every `ISCC.exe` it saw with the version it
read, and offers to install Inno Setup 7 via winget (`winget install --id JRSoftware.InnoSetup.7 -e`).

The version is not read from `ISCC.exe` alone: its version resource can be empty (it then reads as
0.0.0.0, and a working Inno Setup 7 looked like none). In turn: `ISCC.exe` itself, the files
beside it (`ISCmplr.dll`, `ISIDE.exe`, `Compil32.exe`), the version the uninstall entry for that
folder records, the line `ISCC.exe` prints when started without arguments, and last the folder name
(`Inno Setup 7`).

### The installer contains the code it was built from

This needed fixing, and the failure is worth knowing because it is invisible and not specific to
this project.

MSBuild decides whether to recompile by comparing timestamps. A source file dated **earlier** than
the previous build's output counts as already built — and when an archive is unpacked over a
working copy, that is every file in it, because the archive carries the dates the files had when
it was made. `dotnet publish` then reports success, skips the compile and copies the **previous**
assemblies into `installer\publish\`. Nothing warns anywhere. It reproduces in four lines: edit a
file, set its date to last week, publish — the old code is still in the output.

Three things now make that impossible to miss:

1. **The intermediates are deleted before every publish** (`obj\` and `bin\` of every project in
   the tree), so no timestamp decides what gets compiled. It costs a full compile per installer
   build; an installer is a release artefact and has to contain the tree it was built from.
2. **Every build gets a unique stamp**, `-Version` plus the UTC build time, written into the
   assemblies as `InformationalVersion` (`1.2+build.20261008143300`). A version string that is
   different on every run is itself a reason for MSBuild to recompile.
3. **The stamp is read back out of the published assembly.** If what landed in
   `installer\publish\` does not carry the stamp this run asked for, the build stops and says so,
   naming both values. That is the check that turns "it feels like an old version" into a fact.

The same stamp is what the bot writes in the first line of its log and what the config editor
shows in its title bar, so the running software can be compared against the installer that
produced it.

### When something is missing, the build still finishes

Inno Setup does not warn about a `Source:` line that matches no files — it stops with an error. A
Vosk download that failed earlier (a warning that scrolls past on a slow connection or behind a
proxy) therefore used to end the build with `No files found matching "vosk-model\*"` and **no
installer at all**, which reads like a broken script rather than a missing download.

So everything the `.iss` packs with a wildcard is now checked right before the compiler runs:

- **No usable model** — missing, empty, or half-extracted without its `am\` and `conf\` folders —
  builds the **slim installer instead**, says so in the warnings and in the summary, and names the
  file `-slim.exe` accordingly. A slim installer that exists beats a full one that doesn't.
- **An empty publish folder** stops the build with that sentence, instead of letting the compiler
  report a missing wildcard three steps away from the cause.

## Doing it by hand

## One-time setup

1. Install [Inno Setup 7](https://jrsoftware.org/isdl.php) on your build machine (not the target
   server - this is only needed to *compile* the installer). Both scripts refuse Inno Setup 6 with
   a message saying so: they build 64-bit installers (`SetupArchitecture=x64`), new in 7.
2. Download the three dependency installers once and place them directly in the `installer\`
   folder (all official Microsoft download links - safe to re-download periodically to pick up
   updates):

   | Dependency | Needed by | Download | Save as |
   |---|---|---|---|
   | .NET 8 Desktop Runtime (x64) | Bot **and** GUI (superset of the plain .NET 8 runtime the bot needs) | https://aka.ms/dotnet/8.0/windowsdesktop-runtime-win-x64.exe | `installer\WindowsDesktopRuntime8-x64.exe` |
   | Visual C++ Redistributable (x64) | Bot (native `libvosk.dll` used by Vosk wake-word detection) | https://aka.ms/vs/17/release/vc_redist.x64.exe | `installer\VC_redist.x64.exe` |
   | WebView2 Evergreen Bootstrapper | GUI (renders the Blazor UI) | https://developer.microsoft.com/microsoft-edge/webview2/ → "Evergreen Bootstrapper" | `installer\MicrosoftEdgeWebview2Setup.exe` |

   Any of the three missing at compile time is fine (`skipifsourcedoesntexist`) - that dependency's
   install step is simply skipped. A normal build should have all three present, though.

## Every time you build a new installer version

1. Publish both projects **framework-dependent** (not self-contained - the dependency installers
   above now cover the runtime, keeping the published output small):
   ```
   cd C:\BOT_SRS
   dotnet publish src\Darkstar.Bot\Darkstar.Bot.csproj  -c Release -r win-x64 --self-contained false -o installer\publish\bot
   dotnet publish src\Darkstar.Gui\Darkstar.Gui.csproj  -c Release -r win-x64 --self-contained false -o installer\publish\gui
   ```
2. Download a Vosk model (https://alphacephei.com/vosk/models, e.g.
   `vosk-model-small-en-us-0.15`) and unpack it so that
   `installer\vosk-model\am\final.mdl` (and its sibling files/folders) exist directly under
   `installer\vosk-model\` - i.e. unpack the model's own top folder's *contents* there, not the
   model as one more nested folder.
3. Open `installer\Setup.iss` in the Inno Setup 7 IDE (`ISIDE.exe`, formerly `Compil32.exe`) and click **Compile** (or `Build > Compile`).
4. The finished installer appears at `installer\output\DARKSTAR-Setup.exe`.

## What the installer actually does

- Lets the person installing choose: bot only (headless server), bot + GUI, or fully custom
  (individual components: bot / GUI / Vosk model).
- Copies the published, framework-dependent bot and GUI, then installs whichever of the
  following dependencies aren't already present on the target machine (each check is
  skip-if-already-installed, so re-running the installer is always safe):
  - **.NET 8 Desktop Runtime** — always checked/installed if anything is being installed at all,
    since it covers both the bot's plain runtime need and the GUI's WPF/Blazor Hybrid need.
  - **Visual C++ Redistributable (x64)** — checked/installed only when the bot component is
    selected (it's what Vosk's native `libvosk.dll` needs at runtime; .NET publishing, even
    self-contained, doesn't bring this along since it isn't a .NET assembly).
  - **WebView2 Runtime** — checked/installed only when the GUI component is selected. Most
    current Windows 10/11 machines already have it.
- **Writes a `config.json` with the two paths it can work out itself** - this is exactly the
  manual fixing you had to do by hand after moving the project:
  - `VoskModelPath`, pointing at the model it just installed (only when that component was
    selected, so a `-slim` install leaves it out).
  - `ExternalAudioExePath`, pointing at this machine's real SRS installation. It reads SRS's
    own uninstall entry from the registry (`HKLM64`, `HKLM32`, `HKCU`, matching any
    `DisplayName` containing "SimpleRadio") and takes its `InstallLocation`; failing that it
    probes both `Program Files` folders, `%LOCALAPPDATA%\Programs` and the root,
    `Program Files` and `Games` folder of every drive from C: to Z: for the known layouts.
    The layout and folder-name lists mirror `src\Darkstar.Core\SrsPaths.cs`, which does the same
    at runtime behind the GUI's "Detect SRS installation" button - `srstest` asserts that the
    two lists stay in sync.

  It runs at `ssPostInstall` for every variant (the slim one included, which still has the SRS
  path to seed), writes nothing at all when neither value could be determined, and never
  touches an existing `config.json`. Every other setting still gets its normal default via the
  bot's own `AppConfig.LoadOrCreateDefault` on first run (and is merged into this file, same as
  usual) - the installer does not try to guess things it can't know, like your SRS server
  address or your Gemini API key.
- Optional checkbox on the "Ready to Install" page: register the bot as a Windows Service
  (unchecked by default, since silently starting background services isn't something an
  installer should assume you want).
- Adds a Start Menu shortcut for the config GUI, and a clean uninstaller that also removes the
  Windows Service if one was installed.

## What goes into the installer, and what doesn't

`Setup.iss` packs exactly four things: `publish\bot\*`, `publish\gui\*`, `vosk-model\*` and the three dependency installers — the first two minus the debug symbols and XML documentation. No `bin\`, no `obj\`, no sources, no docs.

The important word is **publish**. `installer\publish\` is not the compiler's output folder — it is produced by

```
dotnet publish <project> -c Release -r win-x64 --self-contained false -o installer\publish\<bot|gui>
```

and that differs from `bin\Release\` in ways that matter here:

- **`-r win-x64` is what keeps the foreign native libraries out.** Without a RID, the build output carries a `runtimes\` tree holding every platform the referenced packages support — for Vosk that means the Linux `libvosk.so` and the macOS build travelling along to a Windows machine that can never load them. With the RID, only the win-x64 assets remain, flattened into the app folder.
- **The target folder is wiped before every publish**, so a file from an earlier build — or Debug output someone copied in by hand — cannot survive into the installer.
- `--self-contained false` leaves out the whole .NET runtime, because the installer brings the .NET 8 Desktop Runtime as a dependency instead. That is the single biggest saving.

Two more things publishing would include that the bot never reads, both excluded in the project files:

| Property (in `Darkstar.Bot.csproj` and `Darkstar.Gui.csproj`) | Keeps out |
|---|---|
| `SatelliteResourceLanguages` = `en` | The localized resource DLLs the gRPC, protobuf and Blazor WebView packages ship in a subfolder per language (`cs\`, `de\`, `es\`, `fr\`, `ja\`, `ru\`, `zh-Hans\` …). Everything this bot says is English — radio phraseology isn't translatable — so those folders are pure freight. |
| `AllowedReferenceRelatedFileExtensions` = `.pdb` | The XML API documentation that gets copied next to each referenced assembly by default. That file is for someone writing code against a library, not for running one. |

**The `.pdb` symbol files are not installed.** They are produced by the build and stay in `installer\publish\`, but `Setup.iss` excludes them from the payload (`Excludes: "*.pdb,*.xml"`), because nothing needs them to *run* the bot — and a `.pdb` additionally carries the absolute path of the machine it was built on, which is a detail a public release has no reason to ship.

The cost is real and worth knowing: a Windows Service leaves no trace except its log file, and without the symbols the stack traces in that log lose their line numbers. When that matters more — a bug you are chasing on the target machine — build with `-WithSymbols` and they are installed again.

### The build script checks this for you

Because `Setup.iss` packs those folders wholesale, whatever a NuGet package decides to drop in there gets installed on somebody's machine. So after publishing, `build-installer.ps1` inventories both folders and prints what is going in:

```
==> Checking what goes into the installer
    Bot: 41 file(s), 12.3 MB
    GUI: 96 file(s), 24.7 MB
    [OK] publish folders inventoried (warnings above, if any, are advisory)
```

It warns — without failing the build — when a file turns up whose extension a running bot has no use for (the Lua hooks and the taxi-check missions, `.miz`, are expected), and separately when a localized resource folder survived, which is how you'd notice that one of the two properties above got lost in a merge. It never fails the build on its own: a new file type may well be legitimate, and only a person can tell which.

### Whisper's native binaries, and why they are not in the installer

`Whisper.net.Runtime` ships whisper.cpp compiled for every platform it supports — Windows, Linux,
macOS, Android, iOS, WebAssembly. Left alone, that is a good ten megabytes of `.so` and `.dylib`
files on a Windows user's disk, which is exactly the freight the two properties above exist to
keep out.

Nothing extra was needed, because the publish step already passes an explicit runtime identifier:

```powershell
dotnet publish $projectPath -c $Configuration -r win-x64 --self-contained false -o $outputPath
```

With a RID named, NuGet resolves only the matching runtime assets, so `publish\bot\` gets the
Windows natives and nothing else. Worth knowing rather than rediscovering: a plain
`dotnet build` **without** `-r win-x64` — what Visual Studio does — does copy every platform's
binaries into `bin\`. That is harmless, since the installer is built from `publish\`, not from
`bin\`, but it is why the folder looks alarming if you go and look at it.

If the inventory ever does report `.so` or `.dylib` files, the RID has gone missing from the
publish command, and the installer is about to ship them.

That output is also the honest way to answer "how big is it and why": run `.\build-installer.ps1 -SkipVoskModel -SkipDependencyDownload` and read the two lines. Nothing here is estimated.

### Piper, and why it is not in the installer either

Piper (`piper.exe`, about 21 MB) and its voices (about 63 MB each) are downloaded by the config editor's buttons on CH5, into `piper\` in the bot's folder — always there, so the bot's parts stay in one place. The installer only creates that folder (`[Dirs]`, with `{app}`'s own permissions: `piper.exe` runs as the service, so a folder every user could write to would hand out SYSTEM) and deletes it on uninstall (`[UninstallDelete]`). Not bundled: the installer would grow by hundreds of megabytes for an optional feature, and several voices are licensed for non-commercial use only — a decision for the person installing, not for the installer. The only part that ships is the Ogg encoder the bot needs to send Piper's audio (`OggVorbisEncoder`, a NuGet package, pure .NET, MIT).

## The radio wheel's setup

`installer\Wheel.iss` makes `DARKSTAR-Wheel-Setup-<version>.exe`, for the **pilots'** PCs. It has
nothing of the server in it — no bot, no editor, no service, no model — and its own AppId, so it is
never taken for an update of the server installation.

| What | How |
|---|---|
| Install location | Per user, `%LOCALAPPDATA%\Programs\Darkstar Wheel`. No administrator rights: a pilot's PC is a gaming PC, and a per-user install cannot touch anything outside that user's profile. |
| .NET 8 Desktop Runtime | Bundled (the same file as the server installer) and installed only when missing. That one step needs administrator rights, so Windows asks then — and only then. |
| DCS hook | A page lists the DCS folders under `Saved Games` (`DCS`, `DCS.openbeta`, …), all ticked; dedicated-server folders are left out. `Darkstar-Wheel.lua` is copied into each one's `Scripts\Hooks`. If none exists yet, `Saved Games\DCS` is offered, so the hook is there by the time DCS creates the folder. |
| Autostart | A shortcut in the user's Startup folder (on by default), plus the Start menu; a desktop icon on request. The Start menu also gets *Reset the Darkstar Radio Wheel's keys* (`--reset`). |
| Update | Run the newer setup. It closes a running wheel first, and moves the hook if the choice of DCS changed. |
| Uninstall | Removes the program and the hooks it wrote — only files named exactly `Darkstar-Wheel.lua`, whatever its list says. `%LOCALAPPDATA%\Darkstar\wheel.json` (key, button, callsign) stays, so a reinstall picks it up. |

The build checks that the hook made it into `installer\publish\wheel\dcs\Scripts\Hooks` before it
compiles: without it the setup would install a wheel whose requests reach nobody. The wheel's
setup is compiled after the server's, so a failure there leaves the server installer intact; the
build still ends with an error, so nothing calling the script mistakes it for a full success.

## Internet access on the target machine

None of the three dependency installers download anything at install time - they're bundled
into `Setup.exe` at compile time and simply run locally. The target machine only needs internet
access if you'd rather have Windows/Windows Update handle these separately; the installer itself
works fully offline once built.

The one optional exception comes later and only on a click: the config editor's Piper buttons on CH5 download from `github.com` (Piper) and `huggingface.co` (the voices). The bot itself never downloads anything.

## Known uncertainty

The WebView2 and Visual C++ Redistributable "already installed?" checks use the registry keys
Microsoft documents them to register under. This is the standard approach used by most
installers, but registry layouts can occasionally shift between versions - if a bootstrapper runs
even though the dependency is already present, that's harmless (it just no-ops), so every check
here fails safe either way. The .NET Desktop Runtime check looks for its shared-framework folder
under `Program Files\dotnet\shared\Microsoft.WindowsDesktop.App\8.*` rather than the registry,
which is the same approach `dotnet --list-runtimes` effectively relies on.
