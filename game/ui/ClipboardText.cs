using Godot;

namespace Majik.Client.Game.Ui;

/// <summary>Text to the player's clipboard. An automated run takes it for itself
/// (<see cref="Taken"/>), so it never writes over the clipboard of whoever is at the machine.</summary>
public static class ClipboardText
{
    /// <summary>Debug (scenarios): where the text goes instead; null = the clipboard.</summary>
    public static Action<string>? Taken { get; set; }

    public static void Copy(string text)
    {
        if (Taken is { } take) take(text);
        else if (!Majik.Client.Game.Debug.Autoplay.Active) DisplayServer.ClipboardSet(text);
    }
}
