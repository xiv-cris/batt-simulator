using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using Hedgerow.Rules;
using V = System.Numerics.Vector2;
namespace Hedgerow;

/// <summary>The battle screen. It shows a Match and turns clicks into commands; it holds no rules.</summary>
public partial class Main : Node2D
{
    private const float Scale_ = 6;
    private static readonly Vector2 Origin = new(12, 60);
    private static readonly Color[] SideColor = { new("4f7f52"), new("6b7480") };
    private static readonly Color Gold = new("f2c14e"), Bad = new("e07a5f"), Ink = new("1c211b");

    public Match Match { get; private set; } = null!;
    private Unit? _selected;
    private Order _order;
    private Vector2 _mouse;
    private int _logShown;
    private readonly Dictionary<int, Vector2> _shown = new();
    private readonly List<(Vector2 From, Vector2 To, float Left)> _tracers = new();
    private readonly HashSet<int> _keep = new();
    private Font _font = null!;
    private Label _title = null!, _prompt = null!, _hint = null!;
    private VBoxContainer _buttons = null!;
    private RichTextLabel _log = null!;

    public static Vector2 ToScreen(V p) => Origin + new Vector2(p.X, p.Y) * Scale_;
    private static V ToField(Vector2 p) { var q = (p - Origin) / Scale_; return new(q.X, q.Y); }

    public override void _Ready()
    {
        _font = ThemeDB.FallbackFont;
        RenderingServer.SetDefaultClearColor(new Color("23291f"));
        _title = AddLabel(new(12, 10), new(1080, 40), 24);
        _prompt = AddLabel(new(1108, 12), new(360, 78), 18);
        _buttons = new VBoxContainer { Position = new(1108, 94), Size = new(360, 330) };
        AddChild(_buttons);
        _hint = AddLabel(new(1108, 410), new(360, 100), 15);
        _log = new RichTextLabel { Position = new(1108, 516), Size = new(360, 264), ScrollFollowing = true };
        _log.AddThemeFontSizeOverride("normal_font_size", 14);
        AddChild(_log);
        NewGame((int)(GD.Randi() & 0x7fffffff));
        if (OS.IsDebugBuild() && OS.GetCmdlineUserArgs() is ["--uitest", var dir]) AddChild(new UiTest { Game = this, Dir = dir });
    }

    private Label AddLabel(Vector2 pos, Vector2 size, int font)
    {
        var l = new Label { Position = pos, Size = size, AutowrapMode = TextServer.AutowrapMode.WordSmart };
        l.AddThemeFontSizeOverride("font_size", font);
        AddChild(l);
        return l;
    }

    public void NewGame(int seed)
    {
        Match = Match.New(seed);
        _shown.Clear(); _tracers.Clear(); _log.Clear(); _logShown = 0;
        foreach (var u in Match.Units) _shown[u.Id] = ToScreen(u.Pos);
        Refresh();
    }

    private void Send(Command c)
    {
        var error = Match.Apply(c);
        if (error != null) { _hint.Text = error; return; }
        Refresh();
    }

    // ---------- Side panel ----------

    private void Refresh()
    {
        _selected = null; _order = Order.None; _keep.Clear();
        for (; _logShown < Match.Log.Count; _logShown++)
        {
            var e = Match.Log[_logShown];
            _log.AppendText(e.Text + "\n");
            if (e.Kind == EventKind.Shot) _tracers.Add((ToScreen(e.From), ToScreen(e.To), 1.5f));
        }
        _title.Text = $"Turn {Math.Min(Match.Turn, Tuning.Turns)} of {Tuning.Turns}     Dice in bag: Allies {Match.DiceInBag(0)}, Germans {Match.DiceInBag(1)}     Units lost: Allies {Match.Lost(0)}, Germans {Match.Lost(1)}";
        BuildPanel();
    }

    private void BuildPanel()
    {
        foreach (var c in _buttons.GetChildren()) { _buttons.RemoveChild(c); c.QueueFree(); }
        _hint.Text = "";
        int p = Match.Decider;
        string side = Match.Sides[p];
        switch (Match.Phase)
        {
            case Phase.ChooseOrder when _selected == null:
                _prompt.Text = $"{side}: your die was drawn. Click one of the highlighted units.";
                break;
            case Phase.ChooseOrder:
                var u = _selected!;
                _prompt.Text = $"{side} {u.Name}: {u.Men.Count} men, pins: {u.Pins}, morale {Match.MoraleOf(u)}. " +
                    (_order == Order.None ? "Choose an order." : _order == Order.Fire ? "Click a target." : _order == Order.Run ? "Click a spot, or an enemy to assault." : "Click a spot to move to.");
                AddOrder(Order.Fire, "Fire: shoot at full effect");
                AddOrder(Order.Advance, $"Advance: move {Tuning.Advance} m, then shoot");
                AddOrder(Order.Run, $"Run: move {Tuning.Run} m, or assault");
                AddOrder(Order.Ambush, "Ambush: wait for an enemy to move");
                AddOrder(Order.Rally, "Rally: try to remove all pins");
                AddOrder(Order.Down, "Down: take cover");
                break;
            case Phase.ChooseShot:
                _prompt.Text = $"{side} {Match.Active!.Name} has advanced. Click a target.";
                AddButton("Hold fire", () => Send(new Shoot(p, null)));
                break;
            case Phase.ReactDown:
                _prompt.Text = $"{side}: {Match.Reactor!.Name} is being shot at by {Match.Active!.Name}. Go Down? It uses this unit's die.";
                AddButton("Go Down (better cover)", () => Send(new React(p, true)));
                AddButton("Stay up (keep the die)", () => Send(new React(p, false)));
                break;
            case Phase.ReactAmbush:
                _prompt.Text = $"{side}: {Match.Active!.Name} has moved into {Match.Reactor!.Name}'s ambush. Fire now?";
                _hint.Text = Odds(Match.Reactor, Match.Active, false);
                AddButton("Fire", () => Send(new React(p, true)));
                AddButton("Wait", () => Send(new React(p, false)));
                break;
            case Phase.KeepOrders:
                _prompt.Text = $"{side}: end of turn. Tick any unit that should keep its order next turn.";
                foreach (var k in Match.Keepable(p))
                {
                    var box = new CheckBox { Text = $"{k.Name}: stay on {k.Order}", FocusMode = Control.FocusModeEnum.None };
                    box.Toggled += on => { if (on) _keep.Add(k.Id); else _keep.Remove(k.Id); };
                    _buttons.AddChild(box);
                }
                AddButton("Continue", () => Send(new KeepOrders(p, _keep.ToArray())));
                break;
            case Phase.Over:
                _prompt.Text = Match.Winner is int w ? $"The {Match.Sides[w]} win!" : "The battle is a draw.";
                AddButton("New battle", () => NewGame((int)(GD.Randi() & 0x7fffffff)));
                break;
        }
        _prompt.Modulate = Match.Phase == Phase.Over ? Gold : SideColor[p].Lightened(0.5f);
    }

    private void AddOrder(Order o, string text)
    {
        var b = AddButton(text, () =>
        {
            if (o is Order.Ambush or Order.Rally or Order.Down) Send(new GiveOrder(Match.Decider, _selected!.Id, o));
            else { _order = o; BuildPanel(); }
        });
        if (_order == o) b.Modulate = Gold;
    }

    private Button AddButton(string text, Action act)
    {
        var b = new Button { Text = text, CustomMinimumSize = new(360, 40), FocusMode = Control.FocusModeEnum.None, Alignment = HorizontalAlignment.Left };
        // Deferred because the action rebuilds the panel this button belongs to.
        b.Pressed += () => Callable.From(act).CallDeferred();
        _buttons.AddChild(b);
        return b;
    }

    // ---------- Mouse ----------

    private Unit? UnitAt(Vector2 p) => Match.Units.Where(u => u.Alive && ToScreen(u.Pos).DistanceTo(p) < 20)
        .OrderBy(u => ToScreen(u.Pos).DistanceTo(p)).FirstOrDefault();

    private GiveOrder? OrderAt(Vector2 p)
    {
        if (_selected == null) return null;
        var enemy = UnitAt(p) is { } u && u.Owner != Match.Decider ? u : null;
        return _order switch
        {
            Order.Fire when enemy != null => new(Match.Decider, _selected.Id, Order.Fire, null, enemy.Id),
            Order.Run when enemy != null => new(Match.Decider, _selected.Id, Order.Run, null, enemy.Id),
            Order.Run or Order.Advance => new(Match.Decider, _selected.Id, _order, ToField(p)),
            _ => null
        };
    }

    public override void _UnhandledInput(InputEvent e)
    {
        if (e is InputEventMouseMotion m) { _mouse = m.Position; UpdateHint(); }
        bool cancel = e is InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.Right } || e.IsActionPressed("ui_cancel");
        if (cancel && Match.Phase == Phase.ChooseOrder)
        {
            if (_order != Order.None) _order = Order.None; else _selected = null;
            BuildPanel();
        }
        if (e is not InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.Left } click) return;
        _mouse = click.Position;
        if (!Match.Field.Inside(ToField(_mouse))) return;
        var hit = UnitAt(_mouse);
        if (Match.Phase == Phase.ChooseShot) { if (hit != null) Send(new Shoot(Match.Decider, hit.Id)); return; }
        if (Match.Phase != Phase.ChooseOrder) return;
        if (hit != null && hit.Owner == Match.Decider)
        {
            if (hit.Order != Order.None) { _hint.Text = "That unit already has an order this turn."; return; }
            _selected = hit; _order = Order.None; BuildPanel();
        }
        else if (OrderAt(_mouse) is { } g) Send(g);
    }

    private void UpdateHint()
    {
        if (!Match.Field.Inside(ToField(_mouse))) return;
        var over = UnitAt(_mouse);
        if (Match.Phase == Phase.ChooseShot && over != null && over.Owner != Match.Decider)
            _hint.Text = Match.Check(new Shoot(Match.Decider, over.Id)) ?? Odds(Match.Active!, over, true);
        else if (Match.Phase == Phase.ChooseOrder && OrderAt(_mouse) is { } g)
        {
            var why = Match.Check(g);
            if (why != null) _hint.Text = why;
            else if (g.Order == Order.Fire) _hint.Text = Odds(_selected!, over!, false);
            else if (g.TargetId != null) _hint.Text = $"Assault {over!.Name}: {over.Men.Count} men.";
            else _hint.Text = $"Move costs {Match.Field.MoveCost(_selected!.Pos, g.Destination!.Value):0} m.";
        }
        else if (over != null && Match.Phase is Phase.ChooseOrder or Phase.ChooseShot)
            _hint.Text = over == null ? "" : $"{Match.Label(over)}: {over.Men.Count} men, pins: {over.Pins}, order: {over.Order}";
        else if (Match.Phase is Phase.ChooseOrder or Phase.ChooseShot) _hint.Text = "";
    }

    private string Odds(Unit s, Unit t, bool moved)
    {
        var o = Match.Preview(s, t, moved);
        string save = o.SaveOn <= 6 ? $"saves on {o.SaveOn}+" : "no save";
        return $"{o.Shots} shots, hit on {o.HitOn}+, damage on {o.DamageOn}+, {save} (cover: {o.Cover}). Average losses: {o.Casualties:0.0}";
    }

    // ---------- Drawing ----------

    public override void _Process(double delta)
    {
        foreach (var u in Match.Units) _shown[u.Id] = _shown[u.Id].Lerp(ToScreen(u.Pos), 1 - MathF.Exp(-6 * (float)delta));
        for (int i = _tracers.Count - 1; i >= 0; i--)
        {
            var t = _tracers[i]; t.Left -= (float)delta;
            if (t.Left <= 0) _tracers.RemoveAt(i); else _tracers[i] = t;
        }
        QueueRedraw();
    }

    private static Rect2 R(Area a) => new(ToScreen(new(a.X, a.Y)), new Vector2(a.W, a.H) * Scale_);

    public override void _Draw()
    {
        var f = Match.Field;
        DrawRect(R(new(0, 0, f.Width, f.Height)), new("8a9a5b"));
        foreach (var a in f.Roads) DrawRect(R(a), new("b8a47c"));
        foreach (var a in f.Woods)
        {
            DrawRect(R(a), new("5d7a43"));
            for (float x = 3; x < a.W; x += 6)
                for (float y = 3; y < a.H; y += 6)
                    DrawCircle(ToScreen(new(a.X + x, a.Y + y)), 13, new("3f5f35"));
        }
        foreach (var a in f.Houses) { DrawRect(R(a), new("9c5b45")); DrawRect(R(a), Ink, false, 3); }
        foreach (var b in f.Barriers)
            DrawLine(ToScreen(b.A), ToScreen(b.B), b.Cover == Cover.Hard ? new("d6d3c8") : new("2f4d2a"), 7);

        DrawAim();
        foreach (var u in Match.Units.Where(u => u.Alive)) DrawUnit(u);
        foreach (var t in _tracers) DrawLine(t.From, t.To, new Color(Gold, Math.Min(1, t.Left)), 3);
        // Legend
        Text(new(12, 796), "Dark green line: hedge (5+ save)     White line: stone wall (4+ save)     Woods: 5+ save, slow     Yellow dots: pins     Right-click: cancel", 13, Colors.White);
    }

    private void DrawAim()
    {
        var u = Match.Phase == Phase.ChooseShot ? Match.Active : _selected;
        if (u == null) return;
        var at = ToScreen(u.Pos);
        float r = Match.Phase == Phase.ChooseShot || _order == Order.Fire ? u.MaxRange : _order == Order.Advance ? Tuning.Advance : _order == Order.Run ? Tuning.Run : 0;
        if (r > 0)
        {
            // Drawn as short arcs, leaving out anything beyond the edge of the map.
            for (int i = 0; i < 180; i++)
            {
                var a = u.Pos + r * new V(MathF.Cos(i * MathF.Tau / 180), MathF.Sin(i * MathF.Tau / 180));
                var b = u.Pos + r * new V(MathF.Cos((i + 1) * MathF.Tau / 180), MathF.Sin((i + 1) * MathF.Tau / 180));
                if (Match.Field.Inside(a) && Match.Field.Inside(b)) DrawLine(ToScreen(a), ToScreen(b), Gold, 2);
            }
        }
        if (!Match.Field.Inside(ToField(_mouse))) return;
        bool? legal = Match.Phase == Phase.ChooseShot
            ? UnitAt(_mouse) is { } t && t.Owner != u.Owner ? Match.CanTarget(u, t) : null
            : OrderAt(_mouse) is { } g ? Match.Check(g) == null : null;
        if (legal is bool ok) DrawLine(at, _mouse, ok ? Gold : Bad, 2);
    }

    private void DrawUnit(Unit u)
    {
        var c = _shown[u.Id];
        var box = new Rect2(c - new Vector2(23, 13), new(46, 26));
        bool ready = Match.Phase == Phase.ChooseOrder && u.Owner == Match.Decider && u.Order == Order.None;
        if (u == _selected || u == Match.Active || u == Match.Reactor) DrawRect(box.Grow(6), Colors.White);
        else if (ready) DrawRect(box.Grow(4), Gold);
        DrawRect(box, SideColor[u.Owner]);
        DrawRect(box, Ink, false, 2);
        string mark = u.Kind switch { UnitKind.MachineGun => "MG", UnitKind.Officer => "Lt", _ => u.Name[..1] };
        Text(c + new Vector2(-20, 6), mark, 16, Colors.White);
        Text(c + new Vector2(10, 6), u.Men.Count.ToString(), 15, Gold);
        for (int i = 0; i < Math.Min(u.Pins, 8); i++) DrawCircle(c + new Vector2(-16 + i * 7, -20), 3, Colors.Yellow);
        if (u.Order != Order.None) Text(c + new Vector2(-19, 29), u.Order.ToString(), 14, Ink);
    }

    private void Text(Vector2 at, string s, int size, Color c) => DrawString(_font, at, s, HorizontalAlignment.Left, -1, size, c);

    // Used by UiTest to press what a player would see.
    public IEnumerable<BaseButton> VisibleButtons => _buttons.GetChildren().OfType<BaseButton>();
}
