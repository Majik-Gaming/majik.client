using Godot;
using Majik.Client.Presentation.Match;

namespace Majik.Client.Game.Autoload;

/// <summary>Player preferences, kept in <c>user://settings.cfg</c>. Display and convenience
/// only; nothing here changes what the engine allows.</summary>
public sealed class ClientSettings
{
    private const string Path = "user://settings.cfg";

    /// <summary>No tweens or glow pulses; state changes snap.</summary>
    public bool ReduceMotion
    {
        get => _reduceMotion;
        set
        {
            if (_reduceMotion == value) return;
            _reduceMotion = value;
            ReduceMotionChanged?.Invoke();
        }
    }

    private bool _reduceMotion;
    public event Action? ReduceMotionChanged;
    public CueProfile AudioProfile { get; set; }
    public bool MuteOnFocusLoss { get; set; } = true;

    private readonly (int Volume, bool Muted)[] _audio = [(70, false), (100, false), (100, false), (100, false)];

    public (int Volume, bool Muted) Audio(CueBus bus) => _audio[(int)bus];

    public void SetAudio(CueBus bus, int volume, bool muted) =>
        _audio[(int)bus] = (Math.Clamp(volume, 0, 100), muted);

    private static string AudioKey(CueBus bus) => bus.ToString().ToLowerInvariant();

    /// <summary>Use the engine's automatic payment when the payment prompt can be skipped.</summary>
    public bool AutoPayMana { get; set; } = true;

    /// <summary>Fetch card images from Scryfall into the local cache.</summary>
    public bool DownloadImages { get; set; } = true;

    /// <summary>Stop at every priority window, even when only mana abilities are available.</summary>
    public bool FullControl { get; set; }

    /// <summary>Steps (phase-track segment names) where the client stops during the bot's
    /// turn even when you have nothing but mana abilities.</summary>
    public HashSet<string> PhaseStops { get; } = new(StringComparer.Ordinal) { "Combat", "End" };

    /// <summary>The window as last left (#39): "windowed", "maximized" or "fullscreen".</summary>
    public string WindowMode { get; set; } = "windowed";

    /// <summary>The last windowed size, or null for the default (<c>Ui.Layout.WindowPlacement</c>).</summary>
    public (int W, int H)? WindowSize { get; set; }

    /// <summary>The name a friend sees in an online game (asked the first time).</summary>
    public string OnlineName { get; set; } = "";

    public static ClientSettings Load() => Load(Path);

    internal static ClientSettings Load(string path)
    {
        var s = new ClientSettings();
        using var cfg = new ConfigFile();
        if (cfg.Load(path) != Error.Ok) return s;
        s.ReduceMotion = (bool)cfg.GetValue("display", "reduce_motion", false);
        foreach (var bus in Enum.GetValues<CueBus>())
        {
            var key = AudioKey(bus);
            var volume = (int)cfg.GetValue("audio", key + "_volume", s.Audio(bus).Volume);
            var muted = (bool)cfg.GetValue("audio", key + "_muted", false);
            s.SetAudio(bus, volume, muted);
        }
        s.AudioProfile = (string)cfg.GetValue("audio", "profile", "Full") == "Essential"
            ? CueProfile.Essential : CueProfile.Full;
        s.MuteOnFocusLoss = (bool)cfg.GetValue("audio", "mute_on_focus_loss", true);
        s.AutoPayMana = (bool)cfg.GetValue("play", "auto_pay_mana", true);
        s.DownloadImages = (bool)cfg.GetValue("images", "download", true);
        s.FullControl = (bool)cfg.GetValue("play", "full_control", false);
        var stops = (string)cfg.GetValue("play", "phase_stops", "Combat,End");
        s.WindowMode = (string)cfg.GetValue("window", "mode", "windowed");
        var ww = (int)cfg.GetValue("window", "width", 0);
        var wh = (int)cfg.GetValue("window", "height", 0);
        s.WindowSize = ww > 0 && wh > 0 ? (ww, wh) : null;
        s.OnlineName = (string)cfg.GetValue("online", "name", "");
        s.PhaseStops.Clear();
        foreach (var stop in stops.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            s.PhaseStops.Add(stop);
        return s;
    }

    public void Save() => Save(Path);

    internal void Save(string path)
    {
        using var cfg = new ConfigFile();
        cfg.SetValue("display", "reduce_motion", ReduceMotion);
        foreach (var bus in Enum.GetValues<CueBus>())
        {
            var key = AudioKey(bus);
            var (volume, muted) = Audio(bus);
            cfg.SetValue("audio", key + "_volume", volume);
            cfg.SetValue("audio", key + "_muted", muted);
        }
        cfg.SetValue("audio", "profile", AudioProfile.ToString());
        cfg.SetValue("audio", "mute_on_focus_loss", MuteOnFocusLoss);
        cfg.SetValue("play", "auto_pay_mana", AutoPayMana);
        cfg.SetValue("images", "download", DownloadImages);
        cfg.SetValue("play", "full_control", FullControl);
        cfg.SetValue("play", "phase_stops", string.Join(",", PhaseStops));
        cfg.SetValue("window", "mode", WindowMode);
        cfg.SetValue("online", "name", OnlineName);
        if (WindowSize is { } ws) { cfg.SetValue("window", "width", ws.W); cfg.SetValue("window", "height", ws.H); }
        var err = cfg.Save(path);
        if (err != Error.Ok) GD.PushWarning($"Could not save settings: {err}");
    }
}
