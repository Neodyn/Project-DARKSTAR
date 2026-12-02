namespace Darkstar.Gui;

/// <summary>
/// Plays a TTS voice through the PC's speakers, for the Listen buttons on CH4, CH5 and CH8.
///
/// An interface for the same reason as <see cref="IPathPicker"/>: System.Speech is a Windows-only
/// package, and the panels are compiled against plain <c>net8.0</c> by the offline harness. The
/// panels see these three members; <c>WindowsVoicePlayer</c> holds the Windows code, registered once
/// in <c>App.xaml.cs</c>, so only one voice ever speaks at a time across the whole editor.
/// </summary>
public interface IVoicePlayer
{
    /// <summary>The button that started what is playing now, or null when nothing is.</summary>
    object? Owner { get; }

    /// <summary>Raised when something starts or stops playing, so every Listen button can redraw.</summary>
    event Action? Changed;

    /// <summary>
    /// Speaks <paramref name="text"/> in <paramref name="voice"/> and completes when it is done or
    /// stopped. An empty voice asks for one by <paramref name="gender"/> and <paramref name="culture"/>,
    /// the way ExternalAudio does; a "piper:..." voice is made by Piper from <paramref name="piper"/>.
    /// Stops whatever was playing first. Never throws.
    /// </summary>
    Task<VoicePlayResult> PlayAsync(object owner, string? voice, string text, string gender, string culture,
        PiperSetup piper);

    /// <summary>Stops what is playing. Nothing happens when nothing is.</summary>
    void Stop();
}
