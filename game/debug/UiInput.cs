using Godot;
using Majik.Client.Game.Table;

namespace Majik.Client.Game.Debug;

/// <summary>
/// Debug only: real input events, as the OS would deliver them (the via-UI driver and the UI
/// scenario host). Nothing here calls a controller or the view model; the UI reacts to the
/// events like it does to a player.
/// </summary>
public static class UiInput
{
    /// <summary>Where a player would click: the centre, and for a card also the parts that stay
    /// visible when it is covered (a hand card's left strip and top, a stacked card's bottom edge).</summary>
    private static readonly Vector2[] CardPoints =
        [new(0.5f, 0.5f), new(0.12f, 0.3f), new(0.12f, 0.12f), new(0.5f, 0.1f), new(0.3f, 0.2f), new(0.88f, 0.3f), new(0.5f, 0.92f), new(0.12f, 0.6f)];

    private static readonly Vector2[] Centre = [new(0.5f, 0.5f)];

    public static Vector2[] PointsFor(Control target) => target is CardNode ? CardPoints : Centre;

    /// <summary>The point (a fraction of the control's size) in the OS window's pixels.</summary>
    public static Vector2 PointInWindow(Control c, Vector2 fraction, out Viewport window)
    {
        var at = c.GetGlobalTransformWithCanvas() * (c.Size * fraction);
        window = c.GetViewport();
        var root = c.GetTree().Root;
        if (window is Window w && w != root) at += w.Position;
        return root.GetFinalTransform() * at;
    }

    /// <summary>Whether the control under the pointer is the target (or part of it).</summary>
    public static bool Hits(Control target, Control? hovered) =>
        hovered != null && (hovered == target || target.IsAncestorOf(hovered) || hovered.IsAncestorOf(target));

    /// <summary>The fraction's point lies outside a parent that clips its children (a scrolled list):
    /// a click there reaches the list, not the target.</summary>
    public static bool Clipped(Control target, Vector2 fraction)
    {
        var p = target.GetGlobalTransformWithCanvas() * (target.Size * fraction);
        for (var n = target.GetParent(); n != null; n = n.GetParent())
            if (n is Control { ClipContents: true } c && !Inside(c, p)) return true;
        return false;
    }

    /// <summary>The scroll list whose visible area the target's centre is outside of, or null.</summary>
    public static ScrollContainer? ScrolledAway(Control target)
    {
        var p = target.GetGlobalTransformWithCanvas() * (target.Size / 2);
        for (var n = target.GetParent(); n != null; n = n.GetParent())
            if (n is ScrollContainer s && !Inside(s, p)) return s;
        return null;
    }

    /// <summary>The target's centre is below the list's visible area (scroll down to reach it).</summary>
    public static bool IsBelow(Control target, Control list) =>
        (list.GetGlobalTransformWithCanvas().AffineInverse() * (target.GetGlobalTransformWithCanvas() * (target.Size / 2))).Y > list.Size.Y;

    private static bool Inside(Control c, Vector2 canvasPoint) =>
        new Rect2(Vector2.Zero, c.Size).HasPoint(c.GetGlobalTransformWithCanvas().AffineInverse() * canvasPoint);

    /// <summary>One notch of the mouse wheel at the point (in the OS window's pixels).</summary>
    public static void Wheel(Vector2 at, bool down)
    {
        Move(at);
        var button = down ? MouseButton.WheelDown : MouseButton.WheelUp;
        Send(new InputEventMouseButton { Position = at, GlobalPosition = at, ButtonIndex = button, Factor = 1, Pressed = true });
        Send(new InputEventMouseButton { Position = at, GlobalPosition = at, ButtonIndex = button, Factor = 1, Pressed = false });
    }

    public static void Send(InputEvent e) => Godot.Input.ParseInputEvent(e);

    public static void Move(Vector2 at) => Send(new InputEventMouseMotion { Position = at, GlobalPosition = at });

    public static void Click(Vector2 at, MouseButton button, bool doubleClick = false)
    {
        var mask = button == MouseButton.Right ? MouseButtonMask.Right : MouseButtonMask.Left;
        Send(new InputEventMouseButton
        {
            Position = at, GlobalPosition = at, ButtonIndex = button, ButtonMask = mask, Pressed = true, DoubleClick = doubleClick,
        });
        Send(new InputEventMouseButton { Position = at, GlobalPosition = at, ButtonIndex = button, Pressed = false });
    }

    public static void Key(Godot.Key key, bool shift = false, bool ctrl = false)
    {
        Send(new InputEventKey { Keycode = key, PhysicalKeycode = key, Pressed = true, ShiftPressed = shift, CtrlPressed = ctrl });
        Send(new InputEventKey { Keycode = key, PhysicalKeycode = key, Pressed = false, ShiftPressed = shift, CtrlPressed = ctrl });
    }

    public static void Type(string text)
    {
        foreach (var c in text)
        {
            if (c == '\n') { Key(Godot.Key.Enter); continue; }
            Send(new InputEventKey { Pressed = true, Unicode = c });
            Send(new InputEventKey { Pressed = false, Unicode = c });
        }
    }
}
