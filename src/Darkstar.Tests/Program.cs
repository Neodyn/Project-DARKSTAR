using Darkstar.Tests;

// Every suite, in one run: "dotnet run --project Darkstar.Tests".
//
// Exit code 0 means every assertion held, 1 means at least one did not - so this works unchanged as
// a step in CI (see .github/workflows/build.yml) and as something to run before opening a pull
// request. Nothing here connects to SRS, DCS or Gemini; the tests are about arithmetic, text and the
// arrangement of the code, and run on a machine with none of that installed.

// Everything below runs under a culture that writes 133,000 where this project means 133.000.
//
// WHY ON PURPOSE: the suite was green on an English machine and failed on the author's German one,
// on two assertions about tower frequencies - because a plain ToString("0.000") follows whoever is
// running it. The frequencies a pilot reads off an F10 marker, types into SRS, or hears spoken back
// must not depend on the operator's regional settings, and neither must a test. Running the whole
// suite under a comma-decimal culture is what makes that a property of the code rather than of the
// machine: anything formatting numbers without CultureInfo.InvariantCulture fails here, now,
// instead of on somebody else's server.
System.Globalization.CultureInfo.DefaultThreadCurrentCulture = new System.Globalization.CultureInfo("de-DE");
System.Globalization.CultureInfo.CurrentCulture = new System.Globalization.CultureInfo("de-DE");

Console.WriteLine("D.A.R.K.S.T.A.R. test suite");
Console.WriteLine($"Repository: {Test.Root}");
Console.WriteLine($"Culture:    {System.Globalization.CultureInfo.CurrentCulture.Name} " +
                  "(deliberately not invariant - see the comment in Program.cs)");

// A precondition, not an assertion inside a suite: a test that reads a file by an absolute path
// passes on the machine it was written on and throws everywhere else, halfway through the run, with a
// stack trace where an explanation belongs. Checked here so it is reported before anything runs.
//
// Not hypothetical - these suites were developed outside the repository and converted into it, and
// the conversion left twelve such paths behind. Every source read goes through
// Test.ReadSource("relative/path") for that reason.
if (Test.FindAbsolutePaths() is { Count: > 0 } strays)
{
    Console.WriteLine();
    Console.WriteLine($"ERROR: {strays.Count} test line(s) use an absolute path, which only works on");
    Console.WriteLine("       the machine they were written on. Use ReadSource(\"relative/path\").");
    foreach (var stray in strays.Take(10)) Console.WriteLine($"  {stray}");
    return 1;
}

var started = DateTime.Now;

Console.WriteLine();
Console.WriteLine("======== SRS paths, Vosk model checks, detector wiring ========");
SrsAndVoskTests.Run();

Console.WriteLine();
Console.WriteLine("======== Audio front end ========");
AudioFrontEndTests.Run();

Console.WriteLine();
Console.WriteLine("======== Who is heard on a radio ========");
RadioListenerTests.Run();

Console.WriteLine();
Console.WriteLine("======== Pilot names ========");
PilotNameTests.Run();

Console.WriteLine();
Console.WriteLine("======== Airfields, ATIS, radio roles ========");
AirfieldTests.Run();

Console.WriteLine();
Console.WriteLine("======== The Whisper model check ========");
WhisperModelTests.Run();

Console.WriteLine();
Console.WriteLine("======== The call catalogue and the F10 menu ========");
CallCatalogTests.Run();

Console.WriteLine();
Console.WriteLine("======== Declare, spike, formations, fill-ins ========");
TacticalCallTests.Run();

Console.WriteLine();
Console.WriteLine("======== Check in, say again, divert ========");
RosterAndDivertTests.Run();

Console.WriteLine();
Console.WriteLine("======== The pilot read-back on a menu click ========");
PilotEchoTests.Run();

Console.WriteLine();
Console.WriteLine("======== Requests typed into the chat ========");
ChatBridgeTests.Run();

Console.WriteLine();
Console.WriteLine("======== Setting up the chat bridge hook ========");
ChatBridgeSetupTests.Run();

Console.WriteLine();
Console.WriteLine("======== The radio wheel ========");
RadioWheelTests.Run();

Console.WriteLine();
Console.WriteLine("======== What the bot knows about its own listening ========");
SpeechQualityTests.Run();

Console.WriteLine();
Console.WriteLine("======== Where the settings came from ========");
StartupPathTests.Run();

Console.WriteLine();
Console.WriteLine("======== Config profiles ========");
ConfigProfileTests.Run();

Console.WriteLine();
Console.WriteLine("======== The editor's search ========");
EditorSearchTests.Run();

Console.WriteLine();
Console.WriteLine("======== The setup checklist ========");
SetupChecklistTests.Run();

Console.WriteLine();
Console.WriteLine("======== Hearing better, deciding safely ========");
SpeechUnderstandingTests.Run();

Console.WriteLine();
Console.WriteLine("======== Correcting the transcript ========");
TranscriptCorrectionTests.Run();

Console.WriteLine();
Console.WriteLine("======== Listening to a voice in the editor ========");
VoicePreviewTests.Run();

Console.WriteLine();
Console.WriteLine("======== Piper voices ========");
PiperTests.Run();

Console.WriteLine();
Console.WriteLine("======== Tower calls on takeoff and landing ========");
TowerCallsTests.Run();

Console.WriteLine();
Console.WriteLine("======== Taxi networks ========");
TaxiNetworkTests.Run();

Console.WriteLine();
Console.WriteLine("======== Airfield charts ========");
AirfieldChartTests.Run();

Console.WriteLine();
Console.WriteLine("======== High value ground targets ========");
GroundTargetTests.Run();

Console.WriteLine();
Console.WriteLine("======== Performance ========");
PerformanceTests.Run();

Console.WriteLine();
Console.WriteLine("======== Threat circle: merged, faded, splash ========");
ThreatCircleCallsTests.Run();

Console.WriteLine();
Console.WriteLine("======== Backup and restore ========");
BackupTests.Run();

Console.WriteLine();
Console.WriteLine("======== What pressing Save writes ========");
SavingTests.Run();

Console.WriteLine();
Console.WriteLine("======== The editor's sidebar and path fields ========");
EditorPanelTests.Run();

Console.WriteLine();
Console.WriteLine("======== Housekeeping, requests, documentation ========");
await HousekeepingTests.RunAsync();

Console.WriteLine();
Console.WriteLine(new string('=', 62));
Console.WriteLine($"{Test.Passed} passed, {Test.Failed} failed " +
                  $"in {(DateTime.Now - started).TotalSeconds:0.0}s");

return Test.Failed == 0 ? 0 : 1;
