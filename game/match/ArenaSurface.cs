using Godot;
using Majik.Client.Game.Theme;
using Majik.Client.Ui.Board;

namespace Majik.Client.Game.Table;

/// <summary>
/// The arena (option B, #27): full-bleed behind the whole match screen (owner direction, 2026-11-29),
/// each player's half lit in their deck's colours (<see cref="DeckIdentity"/>) out to their plate,
/// zones and (yours) hand, a glowing front line across the full width where the halves meet (it
/// flares while attackers are declared), a back rank (lands) and a front rank (creatures) per side
/// in the battlefield column with ghost slots while a rank is empty, the active player's half a
/// little brighter, and the defending half's window edges flashing when combat damage lands. Soft
/// glass behind each text block keeps it readable. All procedural: one shader for the floor,
/// <see cref="Control._Draw"/> for the ghost slots; every value is in <see cref="Tokens"/>.
/// Display only: it reads the layout and the view, never decides anything.
/// </summary>
public partial class ArenaSurface : Control
{
    private static readonly Shader FloorShader = new()
    {
        Code = """
            shader_type canvas_item;
            uniform vec2 size;
            uniform vec4 field;            // x0, y0, x1, y1 of the battlefield column (px): the ranks
            uniform vec4 glass_rects[8];   // x0, y0, x1, y1 of each text block over the floor (px)
            uniform int glass_count;
            uniform float line_y;
            uniform vec4 you_a : source_color;
            uniform vec4 you_b : source_color;
            uniform vec4 shown_a : source_color;
            uniform vec4 shown_b : source_color;
            uniform vec4 centre_c : source_color;
            uniform vec4 mid_c : source_color;
            uniform vec4 edge_c : source_color;
            uniform vec4 scrim_c : source_color;
            uniform vec4 brass : source_color;
            uniform vec4 ember : source_color;
            uniform vec2 shown_back;  uniform vec2 shown_front;   // y0, y1 of each rank
            uniform vec2 you_front; uniform vec2 you_back;
            uniform vec2 plate_you; uniform vec2 plate_shown; uniform vec2 hand_you;
            uniform float active;          // +1 your turn, -1 the shown player's, 0 another player's
            uniform float flare;           // 0..1 attackers declared
            uniform float hit_you; uniform float hit_shown;
            uniform float t;
            uniform float wash; uniform float pool; uniform float line_core; uniform float line_glow; uniform float line_gain;
            uniform float band; uniform float band_edge; uniform float scrim; uniform float scrim_edge; uniform float energy;
            uniform float flare_gain; uniform float hit_gain; uniform float lift; uniform float sat;

            float hair(float y, float at) { return 1.0 - smoothstep(0.5, 1.6, abs(y - at)); }
            float inrank(vec2 p, vec2 r, float x0, float x1) {
                float v = smoothstep(r.x - 6.0, r.x + 6.0, p.y) * (1.0 - smoothstep(r.y - 6.0, r.y + 6.0, p.y));
                return v * smoothstep(x0, x0 + 40.0, p.x) * (1.0 - smoothstep(x1 - 40.0, x1, p.x));
            }

            void fragment() {
                vec2 p = UV * size;
                vec2 hs = max(size * 0.5, vec2(1.0));
                float cx = (field.x + field.z) * 0.5;
                // The night: full-bleed, lit at the front line's centre, falling to the window's edges.
                float r = length((p - vec2(cx, line_y)) / vec2(hs.x * 1.1, hs.y * 1.05));
                vec3 col = mix(centre_c.rgb, mid_c.rgb, smoothstep(0.0, 0.75, r));
                col = mix(col, edge_c.rgb, smoothstep(0.7, 1.7, r));

                float you = step(line_y, p.y);
                float gx = clamp(p.x / size.x, 0.0, 1.0);
                const vec3 lum = vec3(0.299, 0.587, 0.114);
                vec3 tint_you = mix(you_a.rgb, you_b.rgb, smoothstep(0.15, 0.85, gx));
                vec3 tint_shown = mix(shown_a.rgb, shown_b.rgb, smoothstep(0.15, 0.85, gx));
                tint_you = mix(vec3(dot(tint_you, lum)), tint_you, sat);
                tint_shown = mix(vec3(dot(tint_shown, lum)), tint_shown, sat);
                // The night is neutral: the territories carry the colour, not the teal.
                col = mix(col, vec3(dot(col, lum)) * vec3(0.92, 0.97, 1.06), 0.75);
                vec3 tint = mix(tint_shown, tint_you, you);
                float act = you > 0.5 ? max(active, 0.0) : max(-active, 0.0);

                // Glass behind each text block (plates, hint, stack text, log, action cluster): full
                // inside it, fading out over scrim_edge, so their text stays readable and the
                // territory colour still reaches the window between and beyond them.
                float glass = 0.0;
                for (int i = 0; i < 8; i++) {
                    if (i >= glass_count) break;
                    vec4 g = glass_rects[i];
                    vec2 q = abs(p - (g.xy + g.zw) * 0.5) - (g.zw - g.xy) * 0.5;
                    float d = length(max(q, vec2(0.0))) + min(max(q.x, q.y), 0.0);
                    glass = max(glass, 1.0 - smoothstep(0.0, scrim_edge, d));
                }

                // Territory light, edge to edge: a wash strongest near the front line, pooling toward
                // the player's plate (and, for you, the hand).
                float dl = abs(p.y - line_y);
                float half_h = max(you > 0.5 ? size.y - line_y : line_y, 1.0);
                float near = 1.0 - clamp(dl / half_h, 0.0, 1.0);
                vec2 plate = you > 0.5 ? plate_you : plate_shown;
                float pl = exp(-length(p - plate) / (size.y * 0.42));
                float hd = you * exp(-length((p - hand_you) / vec2(size.x * 0.32, size.y * 0.28)));
                float light = wash * (0.45 + 0.55 * near) + pool * (pl + 0.6 * hd);
                col += tint * light * mix(1.0, scrim, glass);
                col *= 1.0 + lift * act;                     // the active player's half, a little brighter

                // The ranks, edge to edge: lands at the back (darker), creatures at the front (lit).
                float back = inrank(p, shown_back, -60.0, size.x + 60.0) + inrank(p, you_back, -60.0, size.x + 60.0);
                float front = inrank(p, shown_front, -60.0, size.x + 60.0) + inrank(p, you_front, -60.0, size.x + 60.0);
                col = mix(col, col * 0.78, band * 3.0 * back * mix(1.0, 0.5, glass));
                col += tint * band * front * mix(1.0, 0.5, glass);
                float xr = smoothstep(0.0, 48.0, p.x) * (1.0 - smoothstep(size.x - 48.0, size.x, p.x)) * mix(1.0, 0.4, glass);
                float edges = hair(p.y, shown_back.x) + hair(p.y, shown_front.y) + hair(p.y, you_front.x) + hair(p.y, you_back.y);
                col += brass.rgb * band_edge * 0.35 * edges * xr;

                // The front line, the full width: both identities blended, brass at its heart; energy where they meet.
                float xm = smoothstep(0.0, 48.0, p.x) * (1.0 - smoothstep(size.x - 48.0, size.x, p.x)) * mix(1.0, 0.2, glass);
                vec3 lt = mix(mix(tint_shown, tint_you, 0.5), brass.rgb, 0.4);
                float g = 1.0 + flare * flare_gain;
                float core = exp(-pow(dl / line_core, 2.0));
                float glow = exp(-dl / (line_glow * (1.0 + 0.5 * flare)));
                float en = energy * (0.55 + 0.45 * sin(p.x * 0.045 + t * 1.7) * sin(p.x * 0.017 - t * 1.1)) * exp(-dl / (line_glow * 0.5));
                col += lt * (core * 0.9 + glow * 0.4 + en) * line_gain * g * xm;

                // The defending half's outer edges (the window's) flash when combat damage lands.
                float ed = min(min(p.x, size.x - p.x), you > 0.5 ? size.y - p.y : p.y);
                col += ember.rgb * hit_gain * exp(-ed / 26.0) * (hit_you * you + hit_shown * (1.0 - you));

                // Glass and a soft vignette at the window's edges.
                col = mix(col, scrim_c.rgb, 0.6 * glass);
                vec2 e = min(p, size - p) / min(size.x, size.y);
                col *= mix(0.78, 1.0, smoothstep(0.0, 0.16, min(e.x, e.y)));
                COLOR = vec4(col, 1.0);
            }
            """,
    };

    private readonly ColorRect _floor = new() { MouseFilter = MouseFilterEnum.Ignore };
    private readonly ShaderMaterial _material = new() { Shader = FloorShader };
    private readonly Tokens.ArenaLook _look;
    private readonly List<(Rect2 Rank, bool Front, bool You)> _ghosts = new();
    private (Color A, Color B) _you = (Tokens.ArenaSteel, Tokens.ArenaSteel), _shown = (Tokens.ArenaSteel, Tokens.ArenaSteel);
    private float _flare, _flareTarget, _hitYou, _hitShown;
    private double _clock;

    public ArenaSurface()
    {
        MouseFilter = MouseFilterEnum.Ignore;
        _look = Tokens.Arena;
        _floor.Material = _material;
        AddChild(_floor);
        _floor.SetAnchorsPreset(LayoutPreset.FullRect);
        var l = _look;
        Set("wash", l.Wash); Set("pool", l.Pool); Set("line_core", l.LineCore); Set("line_glow", l.LineGlow);
        Set("line_gain", l.LineGain); Set("band", l.Band); Set("band_edge", l.BandEdge); Set("scrim", l.Scrim);
        Set("energy", l.Energy); Set("flare_gain", l.FlareGain); Set("hit_gain", l.HitGain); Set("lift", l.Lift); Set("sat", l.Saturation);
        Set("scrim_edge", Tokens.ArenaScrimEdge); Set("scrim_c", Tokens.ArenaScrim);
        Set("centre_c", Tokens.ArenaCentre); Set("mid_c", Tokens.ArenaMid); Set("edge_c", Tokens.ArenaEdge);
        Set("brass", Tokens.Brass); Set("ember", Tokens.EmberDeep);
        // The ghost slots draw over the floor (this control draws under its children).
        var ghosts = new GhostLayer(this) { MouseFilter = MouseFilterEnum.Ignore };
        AddChild(ghosts);
        ghosts.SetAnchorsPreset(LayoutPreset.FullRect);
        _ghostLayer = ghosts;
    }

    private readonly GhostLayer _ghostLayer;

    /// <summary>Motion off (Reduce motion, golden mode): no drifting energy, no flashes, no easing.</summary>
    public bool Still { get; set; }

    private void Set(string name, Variant value) => _material.SetShaderParameter(name, value);

    /// <summary>Each side's deck colours (null keeps steel).</summary>
    public void SetIdentities(FrameTint you, FrameTint shown)
    {
        _you = Colours(you);
        _shown = Colours(shown);
        Set("you_a", _you.A); Set("you_b", _you.B); Set("shown_a", _shown.A); Set("shown_b", _shown.B);
        _ghostLayer.QueueRedraw();
    }

    /// <summary>A deck's territory light: mono one colour, a pair a gradient across the floor, three or
    /// more gold, colourless steel.</summary>
    public static (Color A, Color B) Colours(FrameTint tint) => tint.Kind switch
    {
        FrameKind.Mono => (Of(tint.Colours[0]), Of(tint.Colours[0])),
        FrameKind.Pair => (Of(tint.Colours[0]), Of(tint.Colours[1])),
        FrameKind.Gold => (Tokens.ArenaGold, Tokens.ArenaGold),
        _ => (Tokens.ArenaSteel, Tokens.ArenaSteel),
    };

    private static Color Of(char letter) => letter switch
    {
        'W' => Tokens.ArenaW,
        'U' => Tokens.ArenaU,
        'B' => Tokens.ArenaB,
        'R' => Tokens.ArenaR,
        'G' => Tokens.ArenaG,
        _ => Tokens.ArenaSteel,
    };

    /// <summary>How many text blocks can have glass behind them (the shader's array).</summary>
    public const int GlassMax = 8;

    /// <summary>The text blocks over the floor that get glass behind them (this control's coordinates).</summary>
    public void SetGlass(IReadOnlyList<Rect2> glass)
    {
        Glass = glass.Take(GlassMax).ToList();
        var rects = new Vector4[GlassMax];
        var n = Mathf.Min(glass.Count, GlassMax);
        for (var i = 0; i < n; i++)
            rects[i] = new Vector4(glass[i].Position.X, glass[i].Position.Y, glass[i].End.X, glass[i].End.Y);
        Set("glass_rects", rects);
        Set("glass_count", n);
    }

    /// <summary>The glass as last set.</summary>
    public IReadOnlyList<Rect2> Glass { get; private set; } = [];

    /// <summary>Attackers are declared: the front line is flared, or on its way there.</summary>
    public bool Flaring => _flareTarget > 0;

    /// <summary>The layout (in this control's coordinates) and the state the floor reacts to.</summary>
    public void Layout(Rect2 field, float lineY, Rect2 shownBack, Rect2 shownFront, Rect2 youFront, Rect2 youBack,
        Vector2 plateYou, Vector2 plateShown, Vector2 handYou, bool yourTurn, bool shownTurn, bool attacking,
        (bool Back, bool Front) shownEmpty, (bool Back, bool Front) youEmpty)
    {
        Set("size", Size);
        Set("field", new Vector4(field.Position.X, field.Position.Y, field.End.X, field.End.Y));
        Set("hand_you", handYou);
        Set("line_y", lineY);
        Set("shown_back", new Vector2(shownBack.Position.Y, shownBack.End.Y));
        Set("shown_front", new Vector2(shownFront.Position.Y, shownFront.End.Y));
        Set("you_front", new Vector2(youFront.Position.Y, youFront.End.Y));
        Set("you_back", new Vector2(youBack.Position.Y, youBack.End.Y));
        Set("plate_you", plateYou);
        Set("plate_shown", plateShown);
        // Neither half is the active one while a player whose side is not drawn has the turn.
        Set("active", yourTurn ? 1f : shownTurn ? -1f : 0f);
        _flareTarget = attacking ? 1f : 0f;
        if (Still) _flare = _flareTarget;
        _ghosts.Clear();
        if (shownEmpty.Back) _ghosts.Add((shownBack, false, false));
        if (shownEmpty.Front) _ghosts.Add((shownFront, true, false));
        if (youEmpty.Front) _ghosts.Add((youFront, true, true));
        if (youEmpty.Back) _ghosts.Add((youBack, false, true));
        _ghostLayer.QueueRedraw();
    }

    /// <summary>Combat damage landed on a player: their half's edge flashes (skipped when still).</summary>
    public void Hit(bool you)
    {
        if (Still) return;
        if (you) _hitYou = 1f;
        else _hitShown = 1f;
    }

    public override void _Process(double delta)
    {
        if (!Still) _clock += delta;
        var flareStep = (float)(delta / Tokens.ArenaFlareSeconds);
        _flare = Mathf.MoveToward(_flare, _flareTarget, flareStep);
        var hitStep = (float)(delta / Tokens.ArenaHitSeconds);
        _hitYou = Mathf.MoveToward(_hitYou, 0, hitStep);
        _hitShown = Mathf.MoveToward(_hitShown, 0, hitStep);
        Set("flare", _flare);
        Set("hit_you", _hitYou * _hitYou);
        Set("hit_shown", _hitShown * _hitShown);
        Set("t", (float)_clock);
    }

    /// <summary>Where a card will go while a rank is empty: a few dashed card outlines, in that
    /// side's colour; they vanish once the rank holds a card.</summary>
    private sealed partial class GhostLayer(ArenaSurface arena) : Control
    {
        public override void _Draw()
        {
            foreach (var (rank, front, you) in arena._ghosts)
            {
                var h = rank.Size.Y * (front ? 0.86f : 0.78f);
                if (h < 24) continue;
                var w = h * Tokens.CardHand.X / Tokens.CardHand.Y;
                if (!front) w = h * 0.95f; // land rank: a squarer slot
                const float gap = 18;
                var n = Tokens.ArenaGhostSlots;
                var total = n * w + (n - 1) * gap;
                if (total > rank.Size.X) continue;
                var x = rank.Position.X + (rank.Size.X - total) / 2;
                var y = rank.Position.Y + (rank.Size.Y - h) / 2;
                var (a, b) = you ? arena._you : arena._shown;
                var colour = a.Lerp(b, 0.5f).Lightened(0.35f) with { A = Tokens.ArenaGhostAlpha * arena._look.Ghost };
                for (var i = 0; i < n; i++) Dashed(new Rect2(x + i * (w + gap), y, w, h), colour);
            }
        }

        private void Dashed(Rect2 r, Color c)
        {
            var corners = new[] { r.Position, new Vector2(r.End.X, r.Position.Y), r.End, new Vector2(r.Position.X, r.End.Y) };
            for (var i = 0; i < 4; i++)
            {
                var from = corners[i];
                var to = corners[(i + 1) % 4];
                var len = from.DistanceTo(to);
                var dir = (to - from) / len;
                for (var s = 0f; s < len; s += Tokens.ArenaDash + Tokens.ArenaDashGap)
                    DrawLine(from + dir * s, from + dir * Mathf.Min(len, s + Tokens.ArenaDash), c, 1.5f, true);
            }
        }
    }
}
