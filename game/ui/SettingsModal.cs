using Godot;
using Majik.Client.Presentation.Match;
using Majik.Client.Game.Autoload;
using static Majik.Client.Game.Theme.UiKit;
using V = Majik.Client.Game.Theme.NightglassTheme.V;

namespace Majik.Client.Game.Ui;

/// <summary>Settings: motion, mana payment, card images, forgetting your online id. Saved when closed.</summary>
public partial class SettingsModal : ModalShell
{
    /// <param name="epicBuild">Whether to show the Epic-only controls; null means this build's own
    /// (<see cref="OnlineServices.InBuild"/>). The gallery sets it to show both looks in any build.</param>
    public SettingsModal(bool? epicBuild = null)
    {
        var host = SessionHost.Instance;
        var s = host.Settings;
        PanelWidth = 690;
        Set("", "Settings");

        var profile = new OptionButton { FocusMode = FocusModeEnum.All, AccessibilityName = "Sound cues" };
        profile.AddItem("Full");
        profile.AddItem("Essential");
        profile.Select((int)s.AudioProfile);
        profile.ItemSelected += value =>
        {
            s.AudioProfile = (CueProfile)value;
            host.CueAudio.ApplySettings();
        };
        var audio = VBox(6, Label("Audio", V.Eyebrow), HBox(12, Label("Sound cues"), profile));
        foreach (var bus in Enum.GetValues<CueBus>())
            audio.AddChild(AudioRow(bus, host));
        audio.AddChild(Toggle("Mute sound when the window loses focus", s.MuteOnFocusLoss, v =>
        {
            s.MuteOnFocusLoss = v;
            host.CueAudio.ApplySettings();
        }));

        var play = VBox(4, Label("Display and play", V.Eyebrow),
            Toggle("Reduce motion", s.ReduceMotion, v => s.ReduceMotion = v),
            Toggle("Pay mana automatically", s.AutoPayMana, v => s.AutoPayMana = v),
            Label("The game can still ask when a spell counts how you pay.", V.Muted, wrap: true));
        play.AddChild(Toggle("Download card images from Scryfall", s.DownloadImages, v =>
        {
            s.DownloadImages = v;
            CardImages.Instance?.SetOnline(v);
        }));
        var status = Label("", V.Muted);
        status.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        status.Hide();
        var clear = Button("Clear image cache", V.Secondary, () =>
        {
            CardImages.Instance?.Clear();
            status.Text = "Image cache cleared.";
            status.Show();
        }, 38);
        var actions = HBox(12, clear);
        play.AddChild(actions);
        play.AddChild(status);
        if (epicBuild ?? OnlineServices.InBuild)
        {
            Button? forget = null;
            forget = Button(Majik.Client.Ui.Online.OnlineCopy.ForgetOnlineId, V.Secondary, async () =>
            {
                forget!.Disabled = true;
                host.CancelOnline(); // no lobby may be live while its sign-in is deleted
                status.Show();
                status.Text = "Working, please wait.";
                var line = await OnlineServices.ForgetOnlineIdAsync();
                if (!IsInstanceValid(this)) return;
                status.Text = line;
                forget.Disabled = false;
            }, 38);
            actions.AddChild(forget);
        }
        var sections = VBox(12, audio, play);
        sections.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        SetScrollableBody(sections, footerGap: 16);
        AddButton("Done", V.Primary, Done);
        var controls = FindChildren("*", nameof(Control), true, false).OfType<Control>()
            .Where(control => control.FocusMode == FocusModeEnum.All && (Body.IsAncestorOf(control) || control is Button))
            .ToArray();
        for (var i = 0; i < controls.Length; i++)
        {
            var control = controls[i];
            control.FocusNext = control.GetPathTo(controls[(i + 1) % controls.Length]);
            control.FocusPrevious = control.GetPathTo(controls[(i + controls.Length - 1) % controls.Length]);
        }
        FocusFirstButton();
    }

    private static Control AudioRow(CueBus bus, SessionHost host)
    {
        var settings = host.Settings;
        var (volume, muted) = settings.Audio(bus);
        var caption = bus == CueBus.Sfx ? "Sound effects" : bus.ToString();
        var name = Label(caption).MinSize(105, 0);
        var level = Label($"{volume}%", align: HorizontalAlignment.Right).MinSize(52, 0);
        var slider = new HSlider
        {
            MaxValue = 100, Step = 1, Value = volume, FocusMode = FocusModeEnum.All,
            AccessibilityName = $"{caption} volume", SizeFlagsHorizontal = SizeFlags.ExpandFill,
            SizeFlagsVertical = SizeFlags.ShrinkCenter,
        };
        var mute = Toggle("Mute", muted, v =>
        {
            settings.SetAudio(bus, (int)slider.Value, v);
            host.CueAudio.ApplySettings();
        });
        mute.AccessibilityName = $"Mute {caption}";
        slider.ValueChanged += v =>
        {
            var percent = (int)v;
            level.Text = $"{percent}%";
            settings.SetAudio(bus, percent, mute.ButtonPressed);
            host.CueAudio.ApplySettings();
        };
        return HBox(12, name, slider, level, mute);
    }

    private static CheckButton Toggle(string text, bool on, Action<bool> set)
    {
        var t = new CheckButton { Text = text, ButtonPressed = on, FocusMode = FocusModeEnum.All };
        t.Toggled += v => set(v);
        return t;
    }

    private void Done()
    {
        SessionHost.Instance.Settings.Save();
        Close();
    }

    public override void _UnhandledInput(InputEvent e)
    {
        if (e is InputEventKey { Pressed: true, Keycode: Key.Escape })
        {
            Done();
            GetViewport().SetInputAsHandled();
        }
    }
}
