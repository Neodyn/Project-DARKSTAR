<#
.SYNOPSIS
    Builds the complete D.A.R.K.S.T.A.R. Windows installer in one go.

.DESCRIPTION
    Takes this source tree and produces two installers in installer\output\:

      DARKSTAR-Setup-<version>.exe        for the SERVER: the bot, the config GUI, a Vosk model and
                                          every runtime dependency (.NET 8 Desktop Runtime, Visual
                                          C++ Redistributable, WebView2 Runtime) - each of them
                                          skipped on the target machine if it is already present.
      DARKSTAR-Wheel-Setup-<version>.exe  for every PILOT who wants the radio wheel: the wheel, its
                                          DCS client hook, and the .NET 8 Desktop Runtime if
                                          missing. Per user, no administrator rights except for
                                          that runtime.

    Steps performed:
      1. Check the prerequisites on THIS machine (.NET 8 SDK, Inno Setup 7 compiler).
      2. Publish the bot, the GUI and the radio wheel, framework-dependent, into installer\publish\.
      3. Download the three dependency installers into installer\ (skipped if already there).
      4. Download and unpack a Vosk model into installer\vosk-model\ (skipped if already there).
      5. Compile installer\Setup.iss, then installer\Wheel.iss, with Inno Setup.

    Safe to re-run: every step skips itself when its result is already in place.

.EXAMPLE
    .\build-installer.ps1
    Asks step by step: version, speech model, radio wheel, downloads, symbols, clean build - then
    shows the plan and the command line that builds the same without questions.

.EXAMPLE
    .\build-installer.ps1 -NoWizard
    Builds with the defaults without asking: small Vosk model, version 1.0.

.EXAMPLE
    .\build-installer.ps1 -VoskModelSize Standard -Version 1.1
    Bundles the recommended (much better, but ~1.8 GB) model and stamps the installer as 1.1.

.EXAMPLE
    .\build-installer.ps1 -SkipWheel
    Only the server installer - quicker when the wheel has not changed.

.EXAMPLE
    .\build-installer.ps1 -DryRun
    Only checks the prerequisites and prints what would happen - nothing is built or downloaded.
#>
[CmdletBinding()]
param(
    # Repository root. Defaults to the folder this script sits in.
    [string]$ProjectRoot = $PSScriptRoot,

    # Which Vosk model gets bundled into the installer.
    #   Small    ~40 MB   - fine for a first test, noticeably error-prone
    #   Standard ~1.8 GB  - recommended for real use, makes a ~1.8 GB Setup.exe
    #   Large    ~2.3 GB  - best accuracy, biggest installer
    [ValidateSet("Small", "Standard", "Large")]
    [string]$VoskModelSize = "Small",

    # Version stamped into the installer and its file name. It is also what the NEXT installer
    # compares against to decide whether it is upgrading, reinstalling or downgrading, so give
    # every build you hand out its own number. Digits and dots only (1.0, 1.2.3, 2.0.0.0).
    [ValidatePattern('^\d+(\.\d+){0,3}$')]
    [string]$Version = "1.0",

    # Slim installer: no speech model bundled, which cuts the Setup.exe down to a few MB. The
    # target machine then needs a model of its own and VoskModelPath set by hand.
    [Alias("Slim")]
    [switch]$SkipVoskModel,

    # Don't download the dependency installers. Anything missing is simply not bundled, and that
    # dependency won't be installed on the target machine.
    [switch]$SkipDependencyDownload,

    # Delete previous publish output and installers before building.
    [switch]$Clean,

    # Keep the debug symbols (.pdb) and XML documentation in the installed files. Left out by
    # default: they are several MB that nothing needs to RUN the bot, and a .pdb also carries the
    # absolute path of the machine it was built on. Pass this when a stack trace with line numbers
    # is worth more than those two things - a bug you are chasing on the target machine.
    [switch]$WithSymbols,

    # Build only the server installer, not the radio wheel's. Saves a publish and a compile when
    # the wheel has not changed; the wheel setup from the previous build stays in installer\output
    # (unless -Clean empties that folder too).
    [switch]$SkipWheel,

    # Run the checks and print the plan without publishing, downloading or compiling anything.
    [switch]$DryRun,

    # Ask for the options one at a time instead of taking them from the command line. Starts by
    # itself when the script is run without any parameter in a console that can answer; with
    # parameters, their values are the suggestions.
    [switch]$Wizard,

    # Never ask: a run without parameters builds with the defaults, as before the wizard existed -
    # for a scheduled build or a CI job.
    [switch]$NoWizard
)

$ErrorActionPreference = "Stop"

# Everything shipped is built in Release. Visual Studio's default is Debug, and a Debug build
# carries debug assertions, no JIT optimizations and a DebuggableAttribute into the installer -
# this is hardcoded rather than exposed as a parameter so an installer can't accidentally be
# built from Debug output.
$Configuration = "Release"

# ---------------------------------------------------------------------------------------------
# Output helpers (same style as setup-dev-environment.ps1)
# ---------------------------------------------------------------------------------------------

function Write-Step($message) {
    Write-Host ""
    Write-Host "==> $message" -ForegroundColor Cyan
}

function Write-Ok($message)   { Write-Host "    [OK] $message"   -ForegroundColor Green }
function Write-Warn2($message){ Write-Host "    [!]  $message"   -ForegroundColor Yellow }
function Write-Fail($message) { Write-Host "    [FAIL] $message" -ForegroundColor Red }
function Write-Info($message) { Write-Host "    $message"        -ForegroundColor Gray }

$summary = New-Object System.Collections.Generic.List[string]

# Official download locations. All are permanent "latest" links maintained by the vendors.
$dependencyDownloads = [ordered]@{
    "WindowsDesktopRuntime8-x64.exe"  = @{
        Url   = "https://aka.ms/dotnet/8.0/windowsdesktop-runtime-win-x64.exe"
        Needs = ".NET 8 Desktop Runtime - needed by the bot, the GUI and the radio wheel"
    }
    "VC_redist.x64.exe"               = @{
        Url   = "https://aka.ms/vs/17/release/vc_redist.x64.exe"
        Needs = "Visual C++ Redistributable - needed by Vosk's native libvosk.dll"
    }
    "MicrosoftEdgeWebview2Setup.exe"  = @{
        Url   = "https://go.microsoft.com/fwlink/p/?LinkId=2124703"
        Needs = "WebView2 Runtime - needed by the GUI"
    }
}

$voskModelUrls = @{
    "Small"    = "https://alphacephei.com/vosk/models/vosk-model-small-en-us-0.15.zip"
    "Standard" = "https://alphacephei.com/vosk/models/vosk-model-en-us-0.22.zip"
    "Large"    = "https://alphacephei.com/vosk/models/vosk-model-en-us-0.42-gigaspeech.zip"
}

# ---------------------------------------------------------------------------------------------
# Paths
# ---------------------------------------------------------------------------------------------

if ([string]::IsNullOrWhiteSpace($ProjectRoot)) { $ProjectRoot = (Get-Location).Path }
$ProjectRoot   = (Resolve-Path -LiteralPath $ProjectRoot).Path

$botProject    = Join-Path $ProjectRoot "src\Darkstar.Bot\Darkstar.Bot.csproj"
$guiProject    = Join-Path $ProjectRoot "src\Darkstar.Gui\Darkstar.Gui.csproj"
$wheelProject  = Join-Path $ProjectRoot "src\Darkstar.Wheel\Darkstar.Wheel.csproj"
$installerDir  = Join-Path $ProjectRoot "installer"
$issFile       = Join-Path $installerDir "Setup.iss"
$publishBot    = Join-Path $installerDir "publish\bot"
$publishGui    = Join-Path $installerDir "publish\gui"
$publishWheel  = Join-Path $installerDir "publish\wheel"
$wheelIssFile  = Join-Path $installerDir "Wheel.iss"
$voskModelDir  = Join-Path $installerDir "vosk-model"
$outputDir     = Join-Path $installerDir "output"
# Which model installer\vosk-model holds, written when it is unpacked. Beside the folder, not in
# it: everything in vosk-model is packed into the Setup.exe.
$voskModelSizeFile = Join-Path $installerDir "vosk-model.size"

# ---------------------------------------------------------------------------------------------
# The wizard: the options, asked one at a time
# ---------------------------------------------------------------------------------------------

function Get-PreparedVoskModelSize {
    # "Small", "Standard", "Large"; "unknown" for a model unpacked before the size was recorded;
    # null when there is none.
    if (-not (Test-Path -LiteralPath (Join-Path $voskModelDir "am"))) { return $null }
    if (-not (Test-Path -LiteralPath $voskModelSizeFile)) { return "unknown" }
    $recorded = (Get-Content -LiteralPath $voskModelSizeFile -Raw).Trim()
    if ($recorded -in @("Small", "Standard", "Large")) { return $recorded }
    return "unknown"
}

function ConvertTo-SortableVersion([string]$text) {
    $parts = @($text.Split('.'))
    while ($parts.Count -lt 4) { $parts += "0" }
    return [version]($parts[0..3] -join '.')
}

function Get-BuiltVersions {
    # The newest DARKSTAR-Setup-<version>.exe in installer\output, and the one after it: the last
    # part counted up, 1.2 -> 1.3, 1.2.3 -> 1.2.4. "1.0" when nothing was built yet.
    $newest = Get-ChildItem -LiteralPath $outputDir -Filter "DARKSTAR-Setup-*.exe" -ErrorAction SilentlyContinue |
        ForEach-Object { if ($_.Name -match '^DARKSTAR-Setup-(\d+(?:\.\d+){0,3})(?:-slim)?\.exe$') { $Matches[1] } } |
        Sort-Object { ConvertTo-SortableVersion $_ } -Descending |
        Select-Object -First 1
    if (-not $newest) { return @{ Last = $null; Next = "1.0" } }
    $numbers = @($newest.Split('.') | ForEach-Object { [int]$_ })
    $numbers[$numbers.Count - 1]++
    return @{ Last = $newest; Next = ($numbers -join '.') }
}

function Read-Answer([string]$question, [string]$suggestion) {
    $answer = Read-Host "    $question [$suggestion]"
    if ([string]::IsNullOrWhiteSpace($answer)) { return $suggestion }
    return $answer.Trim()
}

function Read-YesNo([string]$question, [bool]$suggestion) {
    $hint = if ($suggestion) { "Y/n" } else { "y/N" }
    while ($true) {
        $answer = Read-Host "    $question [$hint]"
        if ([string]::IsNullOrWhiteSpace($answer)) { return $suggestion }
        if ($answer.Trim() -match '^(y|yes|j|ja)$') { return $true }
        if ($answer.Trim() -match '^(n|no|nein)$') { return $false }
        Write-Warn2 "Please answer y or n."
    }
}

$canAsk = [Environment]::UserInteractive -and -not [Console]::IsInputRedirected
$noParameters = $PSBoundParameters.Count -eq 0

if (($Wizard -or ($noParameters -and -not $NoWizard)) -and -not $canAsk) {
    Write-Warn2 "No console to answer in - building with the parameters given (or the defaults)."
}
elseif ($Wizard -or ($noParameters -and -not $NoWizard)) {
    Write-Host ""
    Write-Host "D.A.R.K.S.T.A.R. installer build - wizard" -ForegroundColor White
    Write-Host "-----------------------------------------" -ForegroundColor White
    Write-Info "Six questions. Enter takes the suggestion in brackets; Ctrl+C stops without building anything."
    Write-Info "-NoWizard builds with the defaults without asking."

    # --- 1. Version ---------------------------------------------------------------------------
    Write-Step "1/6  Version"
    $built = Get-BuiltVersions
    if ($built.Last) {
        Write-Info "Last built here: $($built.Last). Every installer you hand out needs a number of its own -"
        Write-Info "the next installer compares against it to decide between upgrade, reinstall and downgrade."
    }
    $suggestion = if ($PSBoundParameters.ContainsKey('Version')) { $Version } else { $built.Next }
    while ($true) {
        $answer = Read-Answer "Version" $suggestion
        if ($answer -match '^\d+(\.\d+){0,3}$') { $Version = $answer; break }
        Write-Warn2 "Digits and dots only, up to four parts: 1.3, 1.2.4."
    }

    # --- 2. Speech model ----------------------------------------------------------------------
    Write-Step "2/6  Speech model in the server installer"
    $prepared = Get-PreparedVoskModelSize
    Write-Info "1  Small     ~40 MB    quick to build, makes noticeably more mistakes"
    Write-Info "2  Standard  ~1.8 GB   recommended for real use"
    Write-Info "3  Large     ~2.3 GB   best accuracy, biggest installer"
    Write-Info "4  none      a few MB  'slim': the server needs a model of its own, VoskModelPath set by hand"
    if ($prepared -eq "unknown") {
        Write-Info "installer\vosk-model holds a model from an older build, size not recorded - it is used for any"
        Write-Info "size but 'none'. Delete that folder to bundle a different one."
    }
    elseif ($prepared) {
        Write-Info "Already in installer\vosk-model: $prepared - no download for that one; another size replaces it."
    }
    $numberOf = @{ Small = "1"; Standard = "2"; Large = "3" }
    $suggestion = if ($SkipVoskModel) { "4" }
                  elseif ($PSBoundParameters.ContainsKey('VoskModelSize')) { $numberOf[$VoskModelSize] }
                  elseif ($numberOf.ContainsKey([string]$prepared)) { $numberOf[[string]$prepared] }
                  else { "1" }
    while ($true) {
        $answer = (Read-Answer "Model (1-4)" $suggestion).ToLowerInvariant()
        $chosen = switch ($answer) {
            { $_ -in "1", "small" }            { "Small" }
            { $_ -in "2", "standard" }         { "Standard" }
            { $_ -in "3", "large" }            { "Large" }
            { $_ -in "4", "none", "slim" }     { "none" }
            default                            { $null }
        }
        if ($chosen) { break }
        Write-Warn2 "1, 2, 3 or 4."
    }
    if ($chosen -eq "none") { $SkipVoskModel = $true }
    else { $SkipVoskModel = $false; $VoskModelSize = $chosen }

    # --- 3. Radio wheel -----------------------------------------------------------------------
    Write-Step "3/6  Radio wheel"
    Write-Info "DARKSTAR-Wheel-Setup-<version>.exe for the pilots. Skipping it saves a publish and a compile"
    Write-Info "when the wheel has not changed; the previous wheel setup stays in installer\output."
    $SkipWheel = -not (Read-YesNo "Build the radio wheel's setup too?" (-not $SkipWheel))

    # --- 4. Dependency installers -------------------------------------------------------------
    Write-Step "4/6  Runtime installers"
    Write-Info ".NET 8 Desktop Runtime, Visual C++ Redistributable, WebView2 - packed into the server installer"
    Write-Info "so the target machine needs nothing beforehand. Ones already in installer\ are not downloaded again."
    $SkipDependencyDownload = -not (Read-YesNo "Download the ones that are missing?" (-not $SkipDependencyDownload))

    # --- 5. Debug symbols ---------------------------------------------------------------------
    Write-Step "5/6  Debug symbols"
    Write-Info "Line numbers in stack traces on the target machine, for chasing a bug there. A few MB more,"
    Write-Info "and a .pdb carries the folder path of this machine."
    $WithSymbols = Read-YesNo "Include the .pdb files?" ([bool]$WithSymbols)

    # --- 6. Clean build -----------------------------------------------------------------------
    Write-Step "6/6  Clean build"
    Write-Info "Deletes previous publish output, installers and every project's obj\ and bin\ first."
    Write-Info "Slower; worth it for a release or when a build behaves strangely."
    $Clean = Read-YesNo "Build from scratch?" ([bool]$Clean)

    # --- The plan -----------------------------------------------------------------------------
    $setupName = "DARKSTAR-Setup-$Version$(if ($SkipVoskModel) { '-slim' }).exe"
    $command = ".\build-installer.ps1 -Version $Version"
    $command += if ($SkipVoskModel) { " -SkipVoskModel" } else { " -VoskModelSize $VoskModelSize" }
    if ($SkipWheel)              { $command += " -SkipWheel" }
    if ($SkipDependencyDownload) { $command += " -SkipDependencyDownload" }
    if ($WithSymbols)            { $command += " -WithSymbols" }
    if ($Clean)                  { $command += " -Clean" }

    Write-Step "The plan"
    Write-Info "Server installer:  installer\output\$setupName"
    Write-Info "Speech model:      $(if ($SkipVoskModel) { 'none (slim)' } else { $VoskModelSize })"
    Write-Info "Radio wheel setup: $(if ($SkipWheel) { 'not built' } else { "installer\output\DARKSTAR-Wheel-Setup-$Version.exe" })"
    Write-Info "Runtime installers:$(if ($SkipDependencyDownload) { ' only those already there' } else { ' downloaded where missing' })"
    Write-Info "Debug symbols:     $(if ($WithSymbols) { 'included' } else { 'left out' })"
    Write-Info "Clean build:       $(if ($Clean) { 'yes' } else { 'no' })"
    Write-Host ""
    Write-Info "The same build without questions:"
    Write-Host "    $command" -ForegroundColor White
    Write-Host ""

    while ($true) {
        $answer = (Read-Answer "[B]uild, [D]ry run (check and show only), [A]bort" "B").ToLowerInvariant()
        if ($answer -in "b", "build") { break }
        if ($answer -in "d", "dry run", "dryrun") { $DryRun = $true; break }
        if ($answer -in "a", "abort") { Write-Info "Nothing was built."; exit 0 }
        Write-Warn2 "B, D or A."
    }
}

# The .iss appends "-slim" to the file name when built without a model, so the two variants can
# sit next to each other without overwriting one another.
$setupSuffix   = if ($SkipVoskModel) { "-slim" } else { "" }
$expectedSetup = Join-Path $outputDir "DARKSTAR-Setup-$Version$setupSuffix.exe"
# The wheel's setup has no slim variant: it never carries a model.
$expectedWheelSetup = Join-Path $outputDir "DARKSTAR-Wheel-Setup-$Version.exe"

# The stamp that goes into every assembly this build produces, and that is read back out of the
# published one afterwards. Two jobs in one string:
#
#   1. It tells anyone looking at a running bot or at the config editor's title bar WHICH build
#      they have. Nothing used to say: every assembly reported 1.0.0.0.
#   2. It is different on every run, which is what forces MSBuild to recompile. Without that, a
#      source file whose timestamp is older than the previous output is silently skipped - the
#      compile is considered up to date and the installer ends up packing the PREVIOUS build.
#      That is not a theory: it reproduces in four lines (edit a file, set its date to last week,
#      publish - the old code is still in the output, with no warning anywhere).
function Expand-ToFourPartVersion {
    <#
        Turns "1", "1.2" or "1.2.3" into the four-part form Windows requires for a file's
        VersionInfo ("1.0.0.0", "1.2.0.0", "1.2.3.0"). A version that already has four parts is
        returned unchanged. Kept as its own function so it can be tested without running a build.
    #>
    param([Parameter(Mandatory)] [string]$Version)

    $parts = @($Version.Split('.'))
    while ($parts.Count -lt 4) { $parts += "0" }
    return ($parts[0..3] -join '.')
}

$buildStamp    = (Get-Date).ToUniversalTime().ToString("yyyyMMddHHmmss")
$informational = "$Version+build.$buildStamp"
# Windows' file-version fields insist on exactly four numbers, while -Version may be "1.2".
$versionInfo   = Expand-ToFourPartVersion $Version

Write-Host ""
Write-Host "D.A.R.K.S.T.A.R. installer build" -ForegroundColor White
Write-Host "--------------------------------" -ForegroundColor White
Write-Info "Source:        $ProjectRoot"
Write-Info "Version:       $Version"
Write-Info "Configuration: $Configuration (Debug is never used for an installer)"
Write-Info "Vosk model:    $(if ($SkipVoskModel) { 'not bundled' } else { $VoskModelSize })"
if ($DryRun) { Write-Warn2 "DRY RUN - nothing will be built, downloaded or compiled." }

# ---------------------------------------------------------------------------------------------
# 1. Project structure
# ---------------------------------------------------------------------------------------------

Write-Step "Project structure"

$requiredPaths = [ordered]@{
    "src\Darkstar.Bot\Darkstar.Bot.csproj (the bot)" = $botProject
    "src\Darkstar.Gui\Darkstar.Gui.csproj (the editor)" = $guiProject
    "installer\Setup.iss"                                  = $issFile
}

if (-not $SkipWheel) {
    $requiredPaths["src\Darkstar.Wheel\Darkstar.Wheel.csproj (the radio wheel)"] = $wheelProject
    $requiredPaths["installer\Wheel.iss"] = $wheelIssFile
}

$structureOk = $true
foreach ($entry in $requiredPaths.GetEnumerator()) {
    if (Test-Path -LiteralPath $entry.Value) {
        Write-Ok $entry.Key
    }
    else {
        Write-Fail "$($entry.Key) not found at $($entry.Value)"
        $structureOk = $false
    }
}

if (-not $structureOk) {
    Write-Host ""
    Write-Fail "The source tree doesn't look complete - pass -ProjectRoot pointing at the repository root."
    exit 1
}

# ---------------------------------------------------------------------------------------------
# 2. .NET SDK
# ---------------------------------------------------------------------------------------------

Write-Step ".NET 8 SDK"

$dotnetOk = $false
$dotnetCmd = Get-Command dotnet -ErrorAction SilentlyContinue
if ($null -eq $dotnetCmd) {
    Write-Fail "'dotnet' not found. Install the .NET 8 SDK: https://dotnet.microsoft.com/download/dotnet/8.0"
    $summary.Add("[FAIL] .NET 8 SDK missing")
}
else {
    $sdks = & dotnet --list-sdks 2>$null
    $sdk8 = $sdks | Where-Object { $_ -match "^8\." }
    if ($sdk8) {
        Write-Ok "found: $((($sdk8 | Select-Object -First 1) -split ' ')[0])"
        $dotnetOk = $true
    }
    else {
        Write-Fail "no 8.x SDK installed (found: $($sdks -join '; ')). Install the .NET 8 SDK."
        $summary.Add("[FAIL] .NET 8 SDK missing")
    }
}

# ---------------------------------------------------------------------------------------------
# 3. Inno Setup compiler
# ---------------------------------------------------------------------------------------------

Write-Step "Inno Setup compiler (ISCC.exe)"

# Inno Setup 7 or newer: both .iss files build 64-bit installers (SetupArchitecture=x64), a
# directive Inno Setup 6 does not know. Inno Setup 6 may stay installed next to it - it is
# simply not used.
$MinInnoMajor = 7

# What each Inno Setup entry in the registry says about itself, by folder - one of the ways
# Get-IsccVersion finds out which version an ISCC.exe belongs to. Filled by Find-InnoSetupCompiler.
$script:InnoRegistryVersions = @{}
$script:IsccVersions = @{}

function ConvertTo-InnoVersion([string]$text) {
    # "7.1.1", "6.4.3.0", "7" - whatever stands first in the text. 0.x is no answer: it is what an
    # empty version resource reads as.
    if ([string]::IsNullOrWhiteSpace($text)) { return $null }
    $m = [regex]::Match($text, '(\d+)(?:\.(\d+))?(?:\.(\d+))?(?:\.(\d+))?')
    if (-not $m.Success) { return $null }
    $parts = foreach ($g in 1..4) { if ($m.Groups[$g].Success) { [int]$m.Groups[$g].Value } else { 0 } }
    $version = [version]::new($parts[0], $parts[1], $parts[2], $parts[3])
    if ($version.Major -eq 0) { return $null }
    return $version
}

function Get-FileVersionOf([string]$file) {
    try {
        $info = (Get-Item -LiteralPath $file -ErrorAction Stop).VersionInfo
        $numeric = [version]::new($info.FileMajorPart, $info.FileMinorPart, $info.FileBuildPart, $info.FilePrivatePart)
        if ($numeric.Major -gt 0) { return $numeric }
        foreach ($text in @($info.ProductVersion, $info.FileVersion)) {
            $parsed = ConvertTo-InnoVersion $text
            if ($parsed) { return $parsed }
        }
    }
    catch { }
    return $null
}

function Get-IsccVersion([string]$exe) {
    # ISCC.exe's own version resource is not enough: on some Inno Setup versions it reads as
    # 0.0.0.0, and a check built on it alone took Inno Setup 7 for "not installed" and Inno Setup 6
    # for "version 0". So it is asked in turn, and the first real answer wins.
    if ($script:IsccVersions.ContainsKey($exe)) { return $script:IsccVersions[$exe] }
    $folder = Split-Path -Parent $exe
    $version = $null

    # 1. Its own version resource.
    $version = Get-FileVersionOf $exe

    # 2. The files installed beside it, which do carry one: the compiler DLL and the IDE
    #    (ISIDE.exe in Inno Setup 7, Compil32.exe before).
    if (-not $version) {
        foreach ($name in @("ISCmplr.dll", "ISIDE.exe", "Compil32.exe", "ISPP.dll")) {
            $sibling = Join-Path $folder $name
            if (Test-Path -LiteralPath $sibling) { $version = Get-FileVersionOf $sibling }
            if ($version) { break }
        }
    }

    # 3. What its installer recorded in the registry for that folder.
    if (-not $version) {
        $key = $folder.TrimEnd('\').ToLowerInvariant()
        if ($script:InnoRegistryVersions.ContainsKey($key)) { $version = ConvertTo-InnoVersion $script:InnoRegistryVersions[$key] }
    }

    # 4. The compiler itself: started without arguments it prints its name and version
    #    ("Inno Setup 7.1.1 Command-Line Compiler") and its usage, and exits.
    if (-not $version) {
        try {
            # Its usage text may go to stderr; with "Stop" in force that would end the try at the
            # first line, banner unread.
            $ErrorActionPreference = "Continue"
            $banner = (& $exe 2>&1 | Select-Object -First 5 | Out-String)
            $m = [regex]::Match($banner, 'Inno Setup (\d+(?:\.\d+)*)')
            if ($m.Success) { $version = ConvertTo-InnoVersion $m.Groups[1].Value }
        }
        catch { }
        $global:LASTEXITCODE = 0
    }

    # 5. Last: the folder's name, "Inno Setup 7".
    if (-not $version) {
        $m = [regex]::Match((Split-Path -Leaf $folder), 'Inno Setup (\d+)')
        if ($m.Success) { $version = [version]::new([int]$m.Groups[1].Value, 0) }
    }

    if (-not $version) { $version = [version]::new(0, 0) }
    $script:IsccVersions[$exe] = $version
    return $version
}

function Find-InnoSetupCompiler {
    # Every ISCC.exe there is, then the newest one of version 7 or later. Asking each ISCC.exe
    # its own version rather than trusting a registry key name or a folder name: the 64-bit and
    # 32-bit editions of Inno Setup 7 and Inno Setup 6 can all be installed side by side.
    $candidates = New-Object System.Collections.Generic.List[string]

    # The registry first: this is where Inno Setup records where it put itself, so it finds an
    # installation wherever it lives - including a per-user one (winget installs that way when it
    # cannot elevate), which the fixed paths below miss entirely. Every "Inno Setup ..._is1" entry,
    # in both registry views and per user.
    $uninstallRoots = @(
        "HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall",
        "HKLM:\SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall",
        "HKCU:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall"
    )
    foreach ($root in $uninstallRoots) {
        Get-ChildItem -LiteralPath $root -ErrorAction SilentlyContinue |
            Where-Object { $_.PSChildName -like "Inno Setup*_is1" } |
            ForEach-Object {
                $entry = Get-ItemProperty -LiteralPath $_.PSPath -ErrorAction SilentlyContinue
                $location = $entry.InstallLocation
                if (-not [string]::IsNullOrWhiteSpace($location)) {
                    $candidates.Add((Join-Path $location "ISCC.exe"))
                    if ($entry.DisplayVersion) { $script:InnoRegistryVersions[$location.TrimEnd('\').ToLowerInvariant()] = [string]$entry.DisplayVersion }
                }
            }
    }

    # Then the usual folders, wildcarded by version.
    $roots = @(${env:ProgramFiles(x86)}, $env:ProgramFiles, "$env:LOCALAPPDATA\Programs") |
             Where-Object { -not [string]::IsNullOrWhiteSpace($_) }
    foreach ($root in $roots) {
        Get-ChildItem -LiteralPath $root -Directory -Filter "Inno Setup*" -ErrorAction SilentlyContinue |
            ForEach-Object { $candidates.Add((Join-Path $_.FullName "ISCC.exe")) }
    }

    # And the PATH.
    Get-Command "ISCC.exe" -All -ErrorAction SilentlyContinue | ForEach-Object { $candidates.Add($_.Source) }

    $found = $candidates | Where-Object { Test-Path -LiteralPath $_ } | Select-Object -Unique |
             ForEach-Object { [pscustomobject]@{ Path = $_; Version = (Get-IsccVersion $_) } }

    $script:InnoFound = @($found)
    $script:OlderInnoSetup = $found | Where-Object { $_.Version.Major -lt $MinInnoMajor } |
                             Sort-Object Version -Descending | Select-Object -First 1

    $usable = $found | Where-Object { $_.Version.Major -ge $MinInnoMajor } |
              Sort-Object Version -Descending | Select-Object -First 1
    if ($usable) { return $usable.Path }
    return $null
}

$iscc = Find-InnoSetupCompiler

if ($null -eq $iscc -and -not $DryRun) {
    if ($script:OlderInnoSetup) {
        Write-Warn2 "Only Inno Setup $($script:OlderInnoSetup.Version) found ($($script:OlderInnoSetup.Path)) - version $MinInnoMajor or newer is needed. It can stay installed alongside."
        foreach ($other in $script:InnoFound) { Write-Info "  seen: $($other.Path) ($($other.Version))" }
    }
    else {
        Write-Warn2 "Inno Setup not found."
    }

    $winget = Get-Command winget -ErrorAction SilentlyContinue
    if ($winget) {
        Write-Info "Installing Inno Setup 7 via winget (JRSoftware.InnoSetup.7)..."
        & winget install --id JRSoftware.InnoSetup.7 -e --accept-package-agreements --accept-source-agreements
        $iscc = Find-InnoSetupCompiler
    }
}

if ($null -ne $iscc) {
    Write-Ok "found: $iscc ($(Get-IsccVersion $iscc))"
}
else {
    Write-Fail "Inno Setup $MinInnoMajor or newer is required to compile the installer: https://jrsoftware.org/isdl.php (winget install --id JRSoftware.InnoSetup.7 -e)"
    $summary.Add("[FAIL] Inno Setup missing")
}

if (-not $dotnetOk -or ($null -eq $iscc -and -not $DryRun)) {
    Write-Host ""
    Write-Fail "Prerequisites missing - see above. Nothing was built."
    exit 1
}

# ---------------------------------------------------------------------------------------------
# 4. Clean
# ---------------------------------------------------------------------------------------------

<#
.SYNOPSIS
    The obj\ and bin\ folders of every project under the root - and nothing else.
.DESCRIPTION
    Every project in the solution, found rather than listed - a hard-coded list is what made the
    bot's own compile exclusion go stale when Darkstar.Tests was added. Searched recursively so
    it keeps working wherever the projects sit.

    Found through the .csproj files with -Filter, never with "-Include obj, bin": Windows
    PowerShell 5.1 ignores -Include when it is combined with -LiteralPath, so that search
    returned EVERY folder in the tree, and the loop deleting them took src\ with it - the
    publish then failed with "Project file does not exist". PowerShell 7 does not have the bug,
    which is why it went unnoticed. The name check below is the second line of defence: whatever
    the search returns, only a folder called obj or bin directly beside a .csproj is ever deleted.
#>
function Get-ProjectIntermediates($root) {
    $projectDirs = Get-ChildItem -LiteralPath $root -Filter *.csproj -File -Recurse -ErrorAction SilentlyContinue |
        ForEach-Object { $_.DirectoryName } |
        Sort-Object -Unique

    foreach ($projectDir in $projectDirs) {
        foreach ($name in @("obj", "bin")) {
            $dir = Join-Path $projectDir $name
            if ((Split-Path -Leaf $dir) -in @("obj", "bin") -and (Test-Path -LiteralPath $dir -PathType Container)) {
                $dir
            }
        }
    }
}

if ($Clean) {
    Write-Step "Cleaning previous build output"
    foreach ($dir in @($publishBot, $publishGui, $publishWheel, $outputDir)) {
        if (Test-Path -LiteralPath $dir) {
            if (-not $DryRun) { Remove-Item -LiteralPath $dir -Recurse -Force }
            Write-Ok "removed $dir"
        }
    }

    # Also the per-project intermediate and build folders. Publishing wipes its own target, so
    # these can't leak into the installer - but leaving them means "-Clean" doesn't actually
    # rebuild from scratch, and a stale obj\ is exactly what hides a restore or asset problem
    # that would otherwise show up now rather than on somebody else's machine.
    foreach ($dir in Get-ProjectIntermediates $ProjectRoot) {
        if (-not $DryRun) { Remove-Item -LiteralPath $dir -Recurse -Force }
        Write-Ok "removed $dir"
    }
}

# ---------------------------------------------------------------------------------------------
# 5. Publish bot and GUI
# ---------------------------------------------------------------------------------------------

Write-Step "Publishing bot, GUI$(if (-not $SkipWheel) { ' and radio wheel' }) ($Configuration, framework-dependent, win-x64)"

<#
.SYNOPSIS
    The informational version stamped into a published executable, '' when there is none.
.DESCRIPTION
    ProductVersion is where .NET puts AssemblyInformationalVersion, which is the field carrying
    the build stamp. Read from the file rather than from the build log: the log says what the
    compiler was asked to do, the file says what somebody is actually going to install.
#>
function Get-PublishedVersion($exePath) {
    try {
        return [System.Diagnostics.FileVersionInfo]::GetVersionInfo($exePath).ProductVersion
    }
    catch {
        return ""
    }
}

function Invoke-Publish($projectPath, $outputPath, $label, $expectedExe) {
    Write-Info "$label -> $outputPath ($Configuration)"

    if ($DryRun) {
        Write-Ok "$label would be published in $Configuration"
        return $true
    }

    # Wipe the target first: publishing doesn't remove files that are no longer produced, so
    # leftovers from an earlier build (or from someone copying Debug output in here) would
    # otherwise be picked up by the installer.
    if (Test-Path -LiteralPath $outputPath) { Remove-Item -LiteralPath $outputPath -Recurse -Force }

    # And the intermediates of the project being published, together with those of everything it
    # references. This is the fix for an installer that contains an older version of the code than
    # the source tree it was built from: MSBuild decides whether to recompile by comparing
    # timestamps, so a source file dated earlier than the last build's output is treated as
    # already built - which is what happens to every file in an archive unpacked over a working
    # copy. Nothing warns; the publish reports success and copies the previous assemblies.
    #
    # Costs a full compile per installer build. An installer is a release artefact: it has to
    # contain the tree it was built from, and ten seconds is not a reason to gamble on that.
    foreach ($intermediate in Get-ProjectIntermediates $ProjectRoot) {
        Remove-Item -LiteralPath $intermediate -Recurse -Force -ErrorAction SilentlyContinue
    }

    # IncludeSourceRevisionInInformationalVersion=false: in a git checkout the .NET 8 SDK appends
    # "+<commit>" to the stamp (here ".<commit>", since there is a "+" already), and the comparison
    # below then fails a perfectly fresh build. The projects switch it off too; passing it here
    # keeps the check working even for a project that forgets.
    # Out-Host rather than letting it run bare: the output of an external command goes into the
    # FUNCTION'S return value, so every line dotnet printed used to come back alongside the
    # $true/$false - and "if (-not $botOk)" on a non-empty array is never true. The failure
    # guards below this line could not fire at all. Out-Host writes the same text to the console
    # and keeps the return value a single boolean.
    & dotnet publish $projectPath -c $Configuration -r win-x64 --self-contained false -o $outputPath --nologo `
        -p:Version=$versionInfo -p:FileVersion=$versionInfo -p:InformationalVersion=$informational `
        -p:IncludeSourceRevisionInInformationalVersion=false | Out-Host
    if ($LASTEXITCODE -ne 0) {
        Write-Fail "$label failed to publish (dotnet exit code $LASTEXITCODE)."
        return $false
    }

    $exePath = Join-Path $outputPath $expectedExe
    if (-not (Test-Path -LiteralPath $exePath)) {
        Write-Fail "$label published, but $expectedExe is missing in $outputPath."
        return $false
    }

    # The point of the whole exercise: prove that what is about to be packed is the build that was
    # just made, rather than taking the compiler's word for it. The stamp is unique per run, so an
    # assembly carrying anything else was not produced by this build - which is exactly the failure
    # that put an older version of the bot into the installer with nothing to show for it.
    # Read from the managed assembly rather than from the .exe next to it. The .exe is the
    # apphost - a native launcher the SDK stamps separately - and verifying the thing that
    # actually contains the code is one less assumption. The .exe is the fallback for the case
    # where there is no .dll beside it.
    $assemblyPath = [System.IO.Path]::ChangeExtension($exePath, ".dll")
    if (-not (Test-Path -LiteralPath $assemblyPath)) { $assemblyPath = $exePath }

    $stamped = Get-PublishedVersion $assemblyPath
    if ($stamped -eq $informational) {
        Write-Ok "$label published in $Configuration ($expectedExe, $stamped)"
    }
    elseif ([string]::IsNullOrWhiteSpace($stamped)) {
        Write-Warn2 "$label published, but $expectedExe carries no version at all - cannot confirm it is this build."
        $summary.Add("[!] $label could not be verified against this build")
    }
    else {
        Write-Host ""
        Write-Fail "$label is NOT the build that was just made."
        Write-Info "  expected: $informational"
        Write-Info "  packed:   $stamped"
        Write-Info "That means the compile was skipped and older output was published. Re-run with"
        Write-Info "-Clean; if it happens again, something outside this script is writing into"
        Write-Info "$outputPath."
        return $false
    }

    return $true
}

$botOk = Invoke-Publish $botProject $publishBot "Bot" "Darkstar.exe"
$guiOk = Invoke-Publish $guiProject $publishGui "GUI" "Darkstar.ConfigEditor.exe"
$wheelOk = if ($SkipWheel) { $true } else { Invoke-Publish $wheelProject $publishWheel "Wheel" "Darkstar.Wheel.exe" }

if (-not $botOk -or -not $guiOk -or -not $wheelOk) {
    Write-Host ""
    Write-Fail "Publishing failed - see the dotnet output above. No installer was built."
    exit 1
}

$summary.Add("$(if ($DryRun) { "[OK] Bot and GUI would be published ($Configuration)" } else { "[OK] Bot and GUI published ($Configuration)" })")
if (-not $SkipWheel) {
    $summary.Add("$(if ($DryRun) { "[OK] Radio wheel would be published ($Configuration)" } else { "[OK] Radio wheel published ($Configuration)" })")
}

# ---------------------------------------------------------------------------------------------
# 5b. What actually goes into the installer
# ---------------------------------------------------------------------------------------------

# Setup.iss packs publish\bot\* and publish\gui\* wholesale, so whatever a NuGet package decides
# to drop in there gets installed on somebody's machine. The two publish folders are therefore
# inventoried rather than trusted: this prints what is going in, and says so when something turns
# up that a running bot has no use for. It never fails the build - a new file type might be
# legitimate, and only a human can tell.
#
# The project files already exclude the two known offenders (localized resource DLLs and the XML
# API documentation of referenced assemblies) via SatelliteResourceLanguages and
# AllowedReferenceRelatedFileExtensions. This check is what notices when a package finds a third
# way, or when one of those properties gets lost in a merge.

function Show-PublishInventory($path, $label) {
    if (-not (Test-Path -LiteralPath $path)) { return }

    $files = Get-ChildItem -LiteralPath $path -Recurse -File
    if ($files.Count -eq 0) { return }

    $totalMb = [math]::Round(($files | Measure-Object -Property Length -Sum).Sum / 1MB, 1)
    Write-Info "$label`: $($files.Count) file(s), $totalMb MB"

    # Everything a framework-dependent app legitimately needs at runtime: its own assemblies and
    # their symbols, the dependency/runtime manifests, the GUI's web assets under wwwroot, and the
    # DCS hooks the bot ships for the server (Lua).
    $expected = @(".exe", ".dll", ".pdb", ".json", ".config",
                  ".html", ".htm", ".css", ".js", ".mjs", ".map",
                  ".woff", ".woff2", ".ttf", ".eot", ".svg", ".png", ".jpg", ".jpeg", ".gif", ".ico",
                  ".wasm", ".dat", ".br", ".gz", ".txt",
                  ".lua",   # the DCS hooks that travel with the bot, dcs\Scripts\Hooks
                  ".miz")   # the empty missions for the taxi check, dcs\Missions\TaxiCheck

    $unexpected = $files | Where-Object { $expected -notcontains $_.Extension.ToLowerInvariant() }
    if ($unexpected) {
        Write-Warn2 "$label contains $($unexpected.Count) file(s) that a running bot has no use for:"
        foreach ($file in ($unexpected | Sort-Object -Property Length -Descending | Select-Object -First 8)) {
            $relative = $file.FullName.Substring($path.Length).TrimStart('\', '/')
            Write-Info "  $relative ($([math]::Round($file.Length / 1KB, 1)) KB)"
        }
        if ($unexpected.Count -gt 8) { Write-Info "  ... and $($unexpected.Count - 8) more" }
        Write-Info "  These will be installed on the target machine. Exclude them in the .csproj if they are not needed."
    }

    # A surviving language folder means SatelliteResourceLanguages didn't take effect.
    $languageDirs = Get-ChildItem -LiteralPath $path -Directory |
        Where-Object { $_.Name -match '^[a-z]{2}(-[A-Za-z]{2,4})?$' -and $_.Name -ne 'en' }
    if ($languageDirs) {
        Write-Warn2 "$label still has localized resource folder(s): $(($languageDirs | ForEach-Object { $_.Name }) -join ', ')"
        Write-Info "  Expected none - check that SatelliteResourceLanguages is still set in the .csproj."
    }
}

if (-not $DryRun) {
    Write-Step "Checking what goes into the installer"
    Show-PublishInventory $publishBot "Bot"
    Show-PublishInventory $publishGui "GUI"
    if (-not $SkipWheel) { Show-PublishInventory $publishWheel "Wheel" }
    Write-Ok "publish folders inventoried (warnings above, if any, are advisory)"
}

# ---------------------------------------------------------------------------------------------
# 6. Dependency installers
# ---------------------------------------------------------------------------------------------

Write-Step "Dependency installers (bundled into the Setup.exe)"

foreach ($entry in $dependencyDownloads.GetEnumerator()) {
    $fileName = $entry.Key
    $target   = Join-Path $installerDir $fileName

    if (Test-Path -LiteralPath $target) {
        $sizeMb = [math]::Round((Get-Item -LiteralPath $target).Length / 1MB, 1)
        Write-Ok "$fileName already present ($sizeMb MB)"
        continue
    }

    if ($SkipDependencyDownload) {
        Write-Warn2 "$fileName missing and -SkipDependencyDownload was given - $($entry.Value.Needs) will NOT be installed on the target machine."
        $summary.Add("[!] $fileName not bundled")
        continue
    }

    if ($DryRun) {
        Write-Info "$fileName would be downloaded ($($entry.Value.Needs))"
        continue
    }

    try {
        Write-Info "Downloading $fileName ..."
        Invoke-WebRequest -Uri $entry.Value.Url -OutFile $target -UseBasicParsing
        $sizeMb = [math]::Round((Get-Item -LiteralPath $target).Length / 1MB, 1)
        Write-Ok "$fileName downloaded ($sizeMb MB)"
    }
    catch {
        Write-Warn2 "Could not download $fileName ($($_.Exception.Message)) - that dependency will not be bundled."
        $summary.Add("[!] $fileName not bundled (download failed)")
    }
}

# ---------------------------------------------------------------------------------------------
# 7. Vosk model
# ---------------------------------------------------------------------------------------------

Write-Step "Vosk model (bundled into the Setup.exe)"

function Test-VoskModelFolder($path) {
    # A usable model always has these two subfolders; a half-extracted download does not.
    return (Test-Path -LiteralPath (Join-Path $path "am")) -and (Test-Path -LiteralPath (Join-Path $path "conf"))
}

<#
.SYNOPSIS
    Unpacks a downloaded Vosk model archive into the folder the installer expects.
.DESCRIPTION
    The archives contain one top-level folder (vosk-model-...), while installer\vosk-model must
    hold the model's own files (am\, conf\, ...) directly. This flattens that one level when it is
    present, tolerates archives that are already flat, and refuses anything that isn't a model.
    Throws on failure so the caller can carry on without a bundled model.
#>

function Expand-VoskModel {
    param(
        [Parameter(Mandatory)] [string]$ZipPath,
        [Parameter(Mandatory)] [string]$TargetDir,
        [Parameter(Mandatory)] [string]$ExtractDir
    )

    if (Test-Path -LiteralPath $ExtractDir) { Remove-Item -LiteralPath $ExtractDir -Recurse -Force }
    Expand-Archive -LiteralPath $ZipPath -DestinationPath $ExtractDir -Force

    $sourceDir = $ExtractDir
    if (-not (Test-VoskModelFolder $sourceDir)) {
        $inner = Get-ChildItem -LiteralPath $ExtractDir -Directory |
                 Where-Object { Test-VoskModelFolder $_.FullName } |
                 Select-Object -First 1
        if ($null -ne $inner) { $sourceDir = $inner.FullName }
    }

    if (-not (Test-VoskModelFolder $sourceDir)) {
        throw "the archive doesn't look like a Vosk model (no am\ and conf\ folders inside)"
    }

    if (Test-Path -LiteralPath $TargetDir) { Remove-Item -LiteralPath $TargetDir -Recurse -Force }
    New-Item -ItemType Directory -Path $TargetDir -Force | Out-Null
    Copy-Item -Path (Join-Path $sourceDir "*") -Destination $TargetDir -Recurse -Force
}

$modelBundled = $false

if ($SkipVoskModel) {
    Write-Warn2 "-SkipVoskModel: no model is bundled. VoskModelPath has to be set by hand after installing."
    $summary.Add("[!] no Vosk model bundled")
}
elseif ((Test-Path -LiteralPath $voskModelDir) -and (Test-VoskModelFolder $voskModelDir) -and
        ((Get-PreparedVoskModelSize) -in @($VoskModelSize, "unknown"))) {
    if ((Get-PreparedVoskModelSize) -eq "unknown") {
        Write-Ok "model already prepared in installer\vosk-model, size not recorded (delete that folder to bundle a different size)"
    }
    else {
        Write-Ok "$VoskModelSize model already prepared in installer\vosk-model"
    }
    $modelBundled = $true
}
elseif ($DryRun) {
    $replacing = Get-PreparedVoskModelSize
    Write-Info "$VoskModelSize model would be downloaded and unpacked into installer\vosk-model$(if ($replacing) { " (replacing the $replacing model there)" })"
    $modelBundled = $true
}
else {
    $url = $voskModelUrls[$VoskModelSize]
    $tempRoot = [System.IO.Path]::GetTempPath()
    $zipPath = Join-Path $tempRoot "darkstar-vosk-$VoskModelSize.zip"
    $extractDir = Join-Path $tempRoot "darkstar-vosk-extract"

    try {
        if ($VoskModelSize -eq "Small") {
            Write-Info "Downloading the small model (~40 MB)..."
        }
        else {
            Write-Info "Downloading the $VoskModelSize model - this is one to a few GB and will take a while."
        }

        Invoke-WebRequest -Uri $url -OutFile $zipPath -UseBasicParsing
        Expand-VoskModel -ZipPath $zipPath -TargetDir $voskModelDir -ExtractDir $extractDir
        Set-Content -LiteralPath $voskModelSizeFile -Value $VoskModelSize -Encoding ASCII

        Write-Ok "$VoskModelSize model unpacked into installer\vosk-model"
        $modelBundled = $true
    }
    catch {
        $kept = Get-PreparedVoskModelSize
        if ($kept) {
            # The folder still holds the model it had before - and the compile packs that folder.
            Write-Warn2 "Could not prepare the $VoskModelSize model ($($_.Exception.Message)) - the $kept model already in installer\vosk-model is bundled instead."
            $summary.Add("[!] $kept Vosk model bundled - the $VoskModelSize download failed")
        }
        else {
            Write-Warn2 "Could not prepare the Vosk model ($($_.Exception.Message)) - building without it."
            $summary.Add("[!] no Vosk model bundled (download failed)")
        }
    }
    finally {
        if (Test-Path -LiteralPath $zipPath)    { Remove-Item -LiteralPath $zipPath -Force -ErrorAction SilentlyContinue }
        if (Test-Path -LiteralPath $extractDir) { Remove-Item -LiteralPath $extractDir -Recurse -Force -ErrorAction SilentlyContinue }
    }
}

if ($modelBundled) {
    $summary.Add("$(if ($DryRun) { "[OK] Vosk model would be bundled ($VoskModelSize)" } else { "[OK] Vosk model bundled ($VoskModelSize)" })")
}

# ---------------------------------------------------------------------------------------------
# 8. Compile the installer
# ---------------------------------------------------------------------------------------------

Write-Step "Compiling the installer"

<#
.SYNOPSIS
    Checks that everything Setup.iss packs with a wildcard actually exists.
.DESCRIPTION
    Inno Setup does not warn about a Source: line that matches nothing - it stops with an error.
    So a Vosk download that failed four steps earlier (a warning that scrolls past) used to end
    the build with "No files found matching ...\vosk-model\*" and no installer, which reads like
    a broken script rather than a missing download.

    Returns the number of files found, 0 for "would make the compiler stop".
#>
function Measure-PayloadFolder($path) {
    if (-not (Test-Path -LiteralPath $path)) { return 0 }
    return @(Get-ChildItem -LiteralPath $path -File -Recurse -ErrorAction SilentlyContinue).Count
}

# Starts as what was asked for and may be forced on below - building a slim installer is always
# better than building none, as long as it says so clearly.
$buildSlim = [bool]$SkipVoskModel

if (-not $DryRun) {
    foreach ($payload in @(
        @{ Path = $publishBot; What = "the bot (installer\publish\bot)" },
        @{ Path = $publishGui; What = "the GUI (installer\publish\gui)" })) {

        if ((Measure-PayloadFolder $payload.Path) -eq 0) {
            Write-Host ""
            Write-Fail "Nothing to pack for $($payload.What) - the publish step produced no files."
            Write-Info "Re-run with -Clean, and check the dotnet output above for a restore or build error."
            exit 1
        }
    }

    if (-not $SkipWheel) {
        if ((Measure-PayloadFolder $publishWheel) -eq 0) {
            Write-Host ""
            Write-Fail "Nothing to pack for the radio wheel (installer\publish\wheel) - the publish step produced no files."
            Write-Info "Re-run with -Clean, and check the dotnet output above for a restore or build error."
            exit 1
        }

        # Wheel.iss copies the client hook out of the publish folder into Saved Games. It gets there
        # through a link in Darkstar.Wheel.csproj; without it the setup would install a wheel whose
        # requests reach nobody, and only a pilot would notice.
        $wheelHook = Join-Path $publishWheel "dcs\Scripts\Hooks\Darkstar-Wheel.lua"
        if (-not (Test-Path -LiteralPath $wheelHook)) {
            Write-Host ""
            Write-Fail "The radio wheel was published without its DCS hook ($wheelHook)."
            Write-Info "Check the link to dcs\Scripts\Hooks\Darkstar-Wheel.lua in src\Darkstar.Wheel\Darkstar.Wheel.csproj."
            exit 1
        }
    }

    if (-not $buildSlim -and (Measure-PayloadFolder $voskModelDir) -eq 0) {
        Write-Warn2 "installer\vosk-model holds no files, so there is no model to bundle."
        Write-Warn2 "Building the SLIM installer instead - it works, but VoskModelPath has to be set by hand"
        Write-Warn2 "on the target machine. Re-run once the model download works to get the full one."
        $summary.Add("[!] built slim: no speech model was available")
        $buildSlim = $true
    }
    elseif (-not $buildSlim -and -not (Test-VoskModelFolder $voskModelDir)) {
        Write-Warn2 "installer\vosk-model has files but no am\ and conf\ folders - that is a half-extracted"
        Write-Warn2 "download, not a usable model. Building the SLIM installer; delete the folder and re-run"
        Write-Warn2 "to try the download again."
        $summary.Add("[!] built slim: the model folder is incomplete")
        $buildSlim = $true
    }
}

# The file name carries the variant, so recompute it when the variant was just forced to change.
if ($buildSlim -ne [bool]$SkipVoskModel) {
    $setupSuffix   = if ($buildSlim) { "-slim" } else { "" }
    $expectedSetup = Join-Path $outputDir "DARKSTAR-Setup-$Version$setupSuffix.exe"
}

if ($DryRun) {
    Write-Info "ISCC would compile $issFile into $expectedSetup"
    if ($buildSlim) { Write-Info "  (slim build: /DNoVoskModel - no model component in the installer)" }
    if (-not $WithSymbols) { Write-Info "  (debug symbols and XML docs are left out - pass -WithSymbols to keep them)" }
    if (-not $SkipWheel) { Write-Info "ISCC would compile $wheelIssFile into $expectedWheelSetup" }
    Write-Host ""
    Write-Host "Dry run finished - prerequisites checked, nothing built." -ForegroundColor White
    foreach ($line in $summary) { Write-Info $line }
    exit 0
}

$isccArgs = @("/DMyAppVersion=$Version", "/DMyVersionInfo=$versionInfo")
if ($buildSlim)   { $isccArgs += "/DNoVoskModel" }   # leaves the model component out entirely
if ($WithSymbols) { $isccArgs += "/DWithSymbols" }   # keeps the .pdb files in the payload

& $iscc @isccArgs $issFile
if ($LASTEXITCODE -ne 0) {
    Write-Host ""
    Write-Fail "Inno Setup failed (exit code $LASTEXITCODE) - see its output above."
    exit 1
}

if (-not (Test-Path -LiteralPath $expectedSetup)) {
    # Older/modified .iss files may name the output differently - report whatever landed there.
    $produced = Get-ChildItem -LiteralPath $outputDir -Filter "*.exe" -ErrorAction SilentlyContinue |
                Sort-Object LastWriteTime -Descending | Select-Object -First 1
    if ($null -eq $produced) {
        Write-Fail "Inno Setup reported success, but no .exe was found in $outputDir."
        exit 1
    }
    $expectedSetup = $produced.FullName
}

$setupSizeMb = [math]::Round((Get-Item -LiteralPath $expectedSetup).Length / 1MB, 1)
Write-Ok "installer built ($setupSizeMb MB)"
$summary.Add("[OK] $expectedSetup ($setupSizeMb MB)")

# ---------------------------------------------------------------------------------------------
# 9. Compile the radio wheel's installer
# ---------------------------------------------------------------------------------------------

$wheelFailed = $false

# Second, and on its own: a failure here leaves the server installer above intact and says so,
# rather than taking it down with it.
if (-not $SkipWheel) {
    Write-Step "Compiling the radio wheel installer"

    $wheelFailed = $true
    $wheelIsccArgs = @("/DMyAppVersion=$Version", "/DMyVersionInfo=$versionInfo")
    if ($WithSymbols) { $wheelIsccArgs += "/DWithSymbols" }

    & $iscc @wheelIsccArgs $wheelIssFile
    if ($LASTEXITCODE -ne 0) {
        Write-Fail "Inno Setup failed on Wheel.iss (exit code $LASTEXITCODE) - see its output above."
        Write-Info "The server installer was built and is fine: $expectedSetup"
        $summary.Add("[FAIL] radio wheel installer not built")
    }
    elseif (-not (Test-Path -LiteralPath $expectedWheelSetup)) {
        Write-Fail "Inno Setup reported success, but $expectedWheelSetup is not there."
        $summary.Add("[FAIL] radio wheel installer not found after compiling")
    }
    else {
        $wheelSizeMb = [math]::Round((Get-Item -LiteralPath $expectedWheelSetup).Length / 1MB, 1)
        Write-Ok "radio wheel installer built ($wheelSizeMb MB)"
        $wheelFailed = $false
        $summary.Add("[OK] $expectedWheelSetup ($wheelSizeMb MB)")
    }
}

# ---------------------------------------------------------------------------------------------
# Summary
# ---------------------------------------------------------------------------------------------

Write-Host ""
Write-Host "Done." -ForegroundColor White
Write-Host "-----" -ForegroundColor White
foreach ($line in $summary) {
    $color = if ($line.StartsWith("[OK]")) { "Green" } elseif ($line.StartsWith("[!]")) { "Yellow" } else { "Red" }
    Write-Host "    $line" -ForegroundColor $color
}

Write-Host ""
Write-Host "    For the server - copy it there and run it:" -ForegroundColor White
Write-Host "      $expectedSetup" -ForegroundColor Cyan
if (-not $SkipWheel -and (Test-Path -LiteralPath $expectedWheelSetup)) {
    Write-Host "    For every pilot who wants the radio wheel (no administrator rights needed):" -ForegroundColor White
    Write-Host "      $expectedWheelSetup" -ForegroundColor Cyan
}
Write-Host ""
Write-Info "On the target machine the installer installs whatever is missing (.NET 8 Desktop Runtime,"
Write-Info "Visual C++ Redistributable, WebView2 Runtime), puts the bot and GUI in place, writes the"
Write-Info "bundled model's path into a fresh config.json, and can register the Windows Service."
Write-Info "Still to be filled in after installing: GeminiApiKey, the SRS server and the radios."
if ($SkipVoskModel) {
    Write-Host ""
    Write-Warn2 "Slim build: no speech model included. Without VoskModelPath pointing at a model on the"
    Write-Warn2 "target machine, the bot falls back to a volume-based placeholder that recognizes no words."
}

# A wheel setup that failed to build is a failed build, even with the server installer in place -
# a script calling this one must not take the exit code for "both are there".
if ($wheelFailed) { exit 1 }
