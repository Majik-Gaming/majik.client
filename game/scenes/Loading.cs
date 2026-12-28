using Godot;
using Majik.Client.Game.Autoload;
using Majik.Client.Game.Debug;
using Majik.Client.Game.Theme;
using static Majik.Client.Game.Theme.UiKit;
using V = Majik.Client.Game.Theme.NightglassTheme.V;

namespace Majik.Client.Game.Scenes;

/// <summary>Shown while the engine starts on a background task (card pool, decks, opening hands).</summary>
public partial class Loading : Control
{
    private Label _title = null!;
    private Label _sub = null!;
    private Button _back = null!;
    private double _t;

    public override void _Ready()
    {
        AddChild(new TableBackground().Full());
        var host = SessionHost.Instance;
        var o = host.Options;
        var startupFailed = o == null && host.StartError != null;
        _title = Label("Shuffling up", V.Title, HorizontalAlignment.Center);
        _sub = Label(o == null ? "" : $"{Matchup(o)}. Loading the card pool and dealing opening hands.",
            V.Sub, HorizontalAlignment.Center, wrap: true).MinSize(560, 0);
        _back = Button(startupFailed ? "Quit" : "Back to deck select", V.Secondary,
            startupFailed ? () => host.Quit(1) : Back, 52);
        _back.SizeFlagsHorizontal = SizeFlags.ShrinkCenter;
        var heading = startupFailed ? "Majik" : host.Online != null ? "Play a friend" : "Play against the bot";
        var box = VBox(18, Label(heading, V.Eyebrow, HorizontalAlignment.Center), _title, Scrolling(_sub, 560, 320), _back);
        var centre = new CenterContainer().Full();
        centre.AddChild(box);
        AddChild(centre);
        if (startupFailed && host.Args.Get("shots") is { Length: > 0 } directory)
        {
            var shots = new Screenshots(directory);
            AddChild(shots);
            shots.Take("startup-error");
        }
    }

    public override void _Process(double delta)
    {
        var host = SessionHost.Instance;
        if (host.StartError is { } error)
        {
            _title.Text = "The game could not start";
            _sub.Text = error;
            return;
        }
        _t += delta;
        _title.Text = "Shuffling up" + new string('.', 1 + (int)(_t * 2) % 3);
        if (CardImages.Instance is { Online: true } images && host.ImageNames.Count > 0)
        {
            var (cached, total) = images.Cached(host.ImageNames);
            var o = host.Options;
            var matchup = o == null ? "" : Matchup(o);
            _sub.Text = cached >= total
                ? $"{matchup}. Dealing opening hands."
                : $"{matchup}. Fetching card images: {cached} of {total}"
                  + (host.WaitingForImages ? " (the game starts shortly either way)." : ".");
        }
    }

    // The decks, and the format when it is not the usual one (#183). A joined game always names
    // it, as the host's: the player did not choose it (#219).
    private static string Matchup(Majik.Client.Session.LocalGameOptions o)
    {
        // The Commander lists have names for people that differ from their own.
        Func<string, string> name = o.Format.HasCommander ? Majik.Client.Session.BuiltInDecks.Label : d => d;
        return $"{o.PlayerList?.Name ?? name(o.PlayerDeck)} against {o.Against(name)}"
            + (SessionHost.Instance.IsJoinedGame ? $", {Majik.Client.Ui.Online.OnlineCopy.InHostsFormat(o.Format.Name)}"
                : o.Format == Majik.Client.Session.MatchFormat.Modern ? "" : $" in {o.Format.Name}");
    }

    private void Back()
    {
        SessionHost.Instance.AbandonStart();
        SessionHost.Instance.GoTo(Screens.DeckSelect);
    }
}
