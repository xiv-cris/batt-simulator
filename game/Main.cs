using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using Hedgerow.Rules;
using V = System.Numerics.Vector2;
namespace Hedgerow;

/// <summary>The battle screen. It shows a Match and turns clicks into commands; it holds no rules.</summary>
public partial class Main : Node3D
{
    private static readonly Color[] SideColor = { new("4f7f52"), new("6b7480") };
    /// <summary>Brighter than the uniforms, so flags stand out from the ground.</summary>
    public static readonly Color[] FlagColor = { new("3f9b4a"), new("4a6fa5") };
    private static readonly Color Gold = new("f2c14e"), Bad = new("e07a5f"), Ink = new("1c211b");

    public Match Match { get; private set; } = null!;
    private Unit? _selected;
    private Order _order;
    private Vector2 _mouse;
    private V? _cursor;
    private int _logShown;
    private readonly List<(Vector3 From, Vector3 To, float Left)> _tracers = new();
    private readonly HashSet<int> _keep = new();
    private Font _font = null!;
    private Label _title = null!, _prompt = null!, _hint = null!;
    private VBoxContainer _buttons = null!;
    private RichTextLabel _log = null!;

    private const float PanelX = 1096;
    private readonly World _world = new();
    private readonly Camera3D _camera = new() { Fov = 45, Far = 900 };
    private readonly Control _overlay = new() { MouseFilter = Control.MouseFilterEnum.Ignore };
    private readonly CanvasLayer _ui = new();
    private V _focus;
    private float _yaw, _pitch, _zoom;
    private Unit? _painted;

    /// <summary>Where a point on the ground appears on screen.</summary>
    public Vector2 ToScreen(V p) => _camera.UnprojectPosition(_world.On(p));
    /// <summary>Where the counter floating above a unit appears on screen.</summary>
    public Vector2 CounterOf(Unit u) => _camera.UnprojectPosition(_world.On(_world.Shown(u), 7));
    public V? GroundUnder(Vector2 screen) =>
        screen.X >= PanelX ? null : _world.Hit(_camera.ProjectRayOrigin(screen), _camera.ProjectRayNormal(screen));

    public override void _Ready()
    {
        _font = ThemeDB.FallbackFont;
        AddChild(_world);
        AddChild(_camera);
        AddChild(_ui);
        _overlay.SetAnchorsPreset(Control.LayoutPreset.FullRect);
        _overlay.Draw += DrawOverlay;
        _ui.AddChild(_overlay);
        _ui.AddChild(new ColorRect { Position = new(PanelX, 0), Size = new(384, 800), Color = new("23291f") });
        _ui.AddChild(new ColorRect { Size = new(PanelX, 50), Color = new(0.1f, 0.12f, 0.09f, 0.85f) });
        ResetCamera();
        _title = AddLabel(new(12, 10), new(1080, 40), 24);
        _prompt = AddLabel(new(1108, 12), new(360, 78), 18);
        _buttons = new VBoxContainer { Position = new(1108, 94), Size = new(360, 330) };
        _ui.AddChild(_buttons);
        _hint = AddLabel(new(1108, 372), new(360, 140), 15);
        _log = new RichTextLabel { Position = new(1108, 516), Size = new(360, 264), ScrollFollowing = true };
        _log.AddThemeFontSizeOverride("normal_font_size", 14);
        _ui.AddChild(_log);
        NewGame((int)(GD.Randi() & 0x7fffffff));
        if (OS.IsDebugBuild() && OS.GetCmdlineUserArgs() is ["--uitest", var dir]) AddChild(new UiTest { Game = this, Dir = dir });
    }

    private Label AddLabel(Vector2 pos, Vector2 size, int font)
    {
        var l = new Label { Position = pos, Size = size, AutowrapMode = TextServer.AutowrapMode.WordSmart };
        l.AddThemeFontSizeOverride("font_size", font);
        _ui.AddChild(l);
        return l;
    }

    public void NewGame(int seed)
    {
        Match = Match.New(seed);
        _tracers.Clear(); _log.Clear(); _logShown = 0;
        _painted = null;
        _world.Build(Match);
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
            if (e.Kind == EventKind.Shot) _tracers.Add((_world.On(e.From, 2), _world.On(e.To, 2), 1.5f));
        }
        _title.Text = $"Turn {Math.Min(Match.Turn, Tuning.Turns)} of {Tuning.Turns}     Dice in bag: Allies {Match.DiceInBag(0)}, Germans {Match.DiceInBag(1)}     Points: Allies {Match.Points(0)}, Germans {Match.Points(1)}";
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
            case Phase.ChooseOrder when _selected == null && Match.Commander is { } officer:
                _prompt.Text = $"{side}: the {officer.Name} can order one nearby unit to act now. Click a highlighted unit.";
                AddButton("No extra order", () => Send(new EndCommand(p)));
                break;
            case Phase.ChooseOrder when _selected == null:
                _prompt.Text = $"{side}: your die was drawn. Click one of the highlighted units.";
                break;
            case Phase.ChooseOrder:
                var u = _selected!;
                _prompt.Text = $"{side} {u.Name}: {u.Men.Count} men, pins: {u.Pins}, morale {Match.MoraleOf(u)}. " +
                    (_order == Order.None ? "Choose an order." : _order == Order.Fire ? "Click a target." : _order == Order.Run ? "Click a spot, or an enemy to assault." : "Click a spot to move to.");
                AddOrder(Order.Fire, "Fire: shoot at full effect");
                AddOrder(Order.Advance, $"Advance: move {Tuning.Advance} m, " + (u.Men.Any(w => w.SetUp) ? "but can't fire the MG" : "then shoot"));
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
                _prompt.Text = (Match.Winner is int w ? $"The {Match.Sides[w]} win!" : "The battle is a draw.") + $" Points: Allies {Match.Points(0)}, Germans {Match.Points(1)}.";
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

    public Unit? UnitAt(Vector2 p)
    {
        float Gap(Unit u) => Math.Min(CounterOf(u).DistanceTo(p), ToScreen(_world.Shown(u)).DistanceTo(p));
        return Match.Units.Where(u => u.Alive && Gap(u) < 20).OrderBy(Gap).FirstOrDefault();
    }

    private GiveOrder? OrderAt(Vector2 p)
    {
        if (_selected == null) return null;
        var enemy = UnitAt(p) is { } u && u.Owner != Match.Decider ? u : null;
        return _order switch
        {
            Order.Fire when enemy != null => new(Match.Decider, _selected.Id, Order.Fire, null, enemy.Id),
            Order.Run when enemy != null => new(Match.Decider, _selected.Id, Order.Run, null, enemy.Id),
            Order.Run or Order.Advance when GroundUnder(p) is V to => new(Match.Decider, _selected.Id, _order, to),
            _ => null
        };
    }

    public override void _UnhandledInput(InputEvent e)
    {
        if (e is InputEventMouseMotion m) { _mouse = m.Position; if (m.ButtonMask.HasFlag(MouseButtonMask.Middle)) Turn(m.Relative); UpdateHint(); }
        if (e is InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.WheelUp }) _zoom = Math.Max(40, _zoom * 0.9f);
        if (e is InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.WheelDown }) _zoom = Math.Min(260, _zoom / 0.9f);
        if (e is InputEventKey { Pressed: true, Echo: false, Keycode: Key.Home }) ResetCamera();
        if (e is InputEventKey { Pressed: true, Echo: false, Keycode: Key.T }) _pitch = _pitch > 1.5f ? 0.96f : 1.55f;
        bool cancel = e is InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.Right } || e.IsActionPressed("ui_cancel");
        if (cancel && Match.Phase == Phase.ChooseOrder)
        {
            if (_order != Order.None) _order = Order.None; else _selected = null;
            BuildPanel();
        }
        if (e is not InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.Left } click) return;
        _mouse = click.Position;
        if (_mouse.X >= PanelX) return;
        var hit = UnitAt(_mouse);
        if (Match.Phase == Phase.ChooseShot) { if (hit != null) Send(new Shoot(Match.Decider, hit.Id)); return; }
        if (Match.Phase != Phase.ChooseOrder) return;
        if (hit != null && hit.Owner == Match.Decider)
        {
            if (!Match.CanOrder(hit)) { _hint.Text = Match.Check(new GiveOrder(Match.Decider, hit.Id, Order.Down)) ?? ""; return; }
            _selected = hit; _order = Order.None; BuildPanel();
        }
        else if (OrderAt(_mouse) is { } g) Send(g);
    }

    private void UpdateHint()
    {
        _cursor = GroundUnder(_mouse);
        if (_mouse.X >= PanelX) return;
        var over = UnitAt(_mouse);
        if (Match.Phase == Phase.ChooseShot && over != null && over.Owner != Match.Decider)
            _hint.Text = Match.Check(new Shoot(Match.Decider, over.Id)) ?? Odds(Match.Active!, over, true);
        else if (Match.Phase == Phase.ChooseOrder && OrderAt(_mouse) is { } g)
        {
            var why = Match.Check(g);
            if (why != null) _hint.Text = why;
            else if (g.Order == Order.Fire) _hint.Text = Odds(_selected!, over!, false);
            else if (g.TargetId != null) _hint.Text = $"Assault {over!.Name}: {over.Men.Count} men.";
            else _hint.Text = MoveHint(_selected!.Pos, g.Destination!.Value);
        }
        else if (over != null && Match.Phase is Phase.ChooseOrder or Phase.ChooseShot)
            _hint.Text = over == null ? "" : $"{Match.Label(over)}: {over.Men.Count} men, pins: {over.Pins}, order: {over.Order}, height: {Match.Field.GroundAt(over.Pos):0} m";
        else if (Match.Phase is Phase.ChooseOrder or Phase.ChooseShot) _hint.Text = "";
    }

    private string MoveHint(V from, V to)
    {
        float climb = Match.Field.Climb(from, to);
        return $"Move costs {Match.Field.MoveCost(from, to):0} m" + (climb >= 0.5f ? $", including {climb:0} m of climbing" : "") + $". Height there: {Match.Field.GroundAt(to):0} m." +
            string.Concat(Match.Field.Objectives.Where(o => V.Distance(o.Pos, to) <= Tuning.ObjectiveRadius).Select(o => $" On the {o.Name} objective."));
    }

    private string Odds(Unit s, Unit t, bool moved)
    {
        var o = Match.Preview(s, t, moved);
        string save = o.SaveOn <= 6 ? $"saves on {o.SaveOn}+" : "no save";
        return $"{o.Shots} shots, hit on {o.HitOn}+{(o.Modifiers == "" ? "" : $" ({o.Modifiers})")}, damage on {o.DamageOn}+, {save} (cover: {o.Cover}{(Match.Field.HighGround(s.Pos, t.Pos) ? ", high ground" : "")}). Average losses: {o.Casualties:0.0}";
    }

    // ---------- Camera ----------

    private void ResetCamera() { _focus = new(90, 60); _yaw = 0; _pitch = 0.96f; _zoom = 185; }

    private void Turn(Vector2 drag)
    {
        _yaw -= drag.X * 0.006f;
        _pitch = Math.Clamp(_pitch + drag.Y * 0.006f, 0.3f, 1.55f);
    }

    private void MoveCamera(float delta)
    {
        float Held(Key a, Key b) => Input.IsKeyPressed(a) || Input.IsKeyPressed(b) ? 1 : 0;
        float x = Held(Key.D, Key.Right) - Held(Key.A, Key.Left), y = Held(Key.S, Key.Down) - Held(Key.W, Key.Up);
        _yaw += (Held(Key.E, Key.E) - Held(Key.Q, Key.Q)) * 1.5f * delta;
        float sin = MathF.Sin(_yaw), cos = MathF.Cos(_yaw);
        _focus += new V(x * cos + y * sin, y * cos - x * sin) * _zoom * 0.6f * delta;
        _focus = V.Clamp(_focus, V.Zero, new(Match.Field.Width, Match.Field.Height));
        var target = new Vector3(_focus.X, 0, _focus.Y);
        var back = new Vector3(sin * MathF.Cos(_pitch), MathF.Sin(_pitch), cos * MathF.Cos(_pitch));
        _camera.Position = target + back * _zoom;
        _camera.Rotation = new(-_pitch, _yaw, 0);
        // Centres the view in the space left of the panel.
        _camera.HOffset = _zoom * 0.199f;
    }

    // ---------- Drawing ----------

    public override void _Process(double delta)
    {
        MoveCamera((float)delta);
        _world.Animate(Match, (float)delta);
        var viewer = Match.Phase == Phase.ChooseShot ? Match.Active : _order == Order.Fire ? _selected : null;
        if (viewer != _painted) { _painted = viewer; _world.Paint(viewer); }
        for (int i = _tracers.Count - 1; i >= 0; i--)
        {
            var t = _tracers[i]; t.Left -= (float)delta;
            if (t.Left <= 0) _tracers.RemoveAt(i); else _tracers[i] = t;
        }
        _overlay.QueueRedraw();
    }

    private void Line(Vector3 a, Vector3 b, Color c, float width)
    {
        if (!_camera.IsPositionBehind(a) && !_camera.IsPositionBehind(b))
            _overlay.DrawLine(_camera.UnprojectPosition(a), _camera.UnprojectPosition(b), c, width, true);
    }

    private void DrawOverlay()
    {
        for (int i = 0; i < Match.Field.Objectives.Count; i++) DrawObjective(i);
        DrawAim();
        foreach (var t in _tracers) Line(t.From, t.To, new Color(Gold, Math.Min(1, t.Left)), 3);
        foreach (var u in Match.Units.Where(u => u.Alive).OrderBy(u => CounterOf(u).Y)) DrawUnit(u);
        Text(new(12, 753), $"Flags: be the only side inside the circle when a turn ends to capture. {Tuning.HoldPoints} point per flag each turn, {Tuning.KillPoints} per enemy unit destroyed.", 13, Colors.White);
        Text(new(12, 772), "Hedge 5+ save     Stone wall 4+ save     Woods 5+ save, slow     Yellow dots: pins     Dark ground while aiming: out of sight or range", 13, Colors.White);
        Text(new(12, 791), "Move view: WASD     Rotate: Q, E or middle-drag     Zoom: wheel     From above: T     Reset view: Home     Cancel: right-click", 13, Colors.White);
    }

    private void Ring(V centre, float r, Color c)
    {
        if (r <= 0) return;
        for (int i = 0; i < 180; i++)
        {
            var a = centre + r * new V(MathF.Cos(i * MathF.Tau / 180), MathF.Sin(i * MathF.Tau / 180));
            var b = centre + r * new V(MathF.Cos((i + 1) * MathF.Tau / 180), MathF.Sin((i + 1) * MathF.Tau / 180));
            if (Match.Field.Inside(a) && Match.Field.Inside(b)) Line(_world.On(a, 0.3f), _world.On(b, 0.3f), c, 2);
        }
    }

    private void DrawAim()
    {
        var officer = Match.Commander ?? (_selected?.Kind == UnitKind.Officer && _order == Order.None ? _selected : null);
        if (officer != null) Ring(officer.Pos, Tuning.OfficerRadius, Colors.White);
        var u = Match.Phase == Phase.ChooseShot ? Match.Active : _selected;
        if (u == null) return;
        Ring(u.Pos, Match.Phase == Phase.ChooseShot || _order == Order.Fire ? u.MaxRange : _order == Order.Advance ? Tuning.Advance : _order == Order.Run ? Tuning.Run : 0, Gold);
        var over = UnitAt(_mouse);
        bool? legal = Match.Phase == Phase.ChooseShot
            ? over != null && over.Owner != u.Owner ? Match.CanTarget(u, over) : null
            : OrderAt(_mouse) is { } g ? Match.Check(g) == null : null;
        if (legal is not bool ok) return;
        var color = ok ? Gold : Bad;
        if (over != null && over.Owner != u.Owner && _order != Order.Advance) Line(_world.On(u.Pos, 2), _world.On(over.Pos, 2), color, 3);
        else if (_cursor is V to)
            // Follows the slope, so the climb is visible.
            for (int i = 0; i < 20; i++) Line(_world.On(V.Lerp(u.Pos, to, i / 20f), 0.4f), _world.On(V.Lerp(u.Pos, to, (i + 1) / 20f), 0.4f), color, 3);
    }

    private void DrawObjective(int i)
    {
        var o = Match.Field.Objectives[i];
        var color = Match.HolderOf(i) is int side ? FlagColor[side].Lightened(0.3f) : Colors.White;
        Ring(o.Pos, Tuning.ObjectiveRadius, color);
        var top = _world.On(o.Pos, 12);
        if (_camera.IsPositionBehind(top)) return;
        string state = Match.IsAt(0, i) && Match.IsAt(1, i) ? "contested" : Match.HolderOf(i) is int s ? Match.Sides[s] : "nobody";
        Text(_camera.UnprojectPosition(top) + new Vector2(-40, 0), $"{o.Name}: {state}", 14, color);
    }

    private void DrawUnit(Unit u)
    {
        var foot = _world.On(_world.Shown(u), 3);
        if (_camera.IsPositionBehind(foot)) return;
        var c = CounterOf(u);
        _overlay.DrawLine(_camera.UnprojectPosition(foot), c, Ink, 2);
        var box = new Rect2(c - new Vector2(23, 13), new(46, 26));
        bool ready = Match.CanOrder(u);
        if (u == _selected || u == Match.Active || u == Match.Reactor) _overlay.DrawRect(box.Grow(6), Colors.White);
        else if (ready) _overlay.DrawRect(box.Grow(4), Gold);
        _overlay.DrawRect(box, SideColor[u.Owner]);
        _overlay.DrawRect(box, Ink, false, 2);
        string mark = u.Kind switch { UnitKind.MachineGun => "MG", UnitKind.Officer => "Lt", _ => u.Name[..1] };
        Text(c + new Vector2(-20, 6), mark, 16, Colors.White);
        Text(c + new Vector2(10, 6), u.Men.Count.ToString(), 15, Gold);
        for (int i = 0; i < Math.Min(u.Pins, 8); i++) _overlay.DrawCircle(c + new Vector2(-16 + i * 7, -20), 3, Colors.Yellow);
        if (u.Order != Order.None) Text(c + new Vector2(27, 5), u.Order.ToString(), 14, Colors.White);
    }

    private void Text(Vector2 at, string s, int size, Color c)
    {
        _overlay.DrawStringOutline(_font, at, s, HorizontalAlignment.Left, -1, size, 4, Ink);
        _overlay.DrawString(_font, at, s, HorizontalAlignment.Left, -1, size, c);
    }

    // Used by UiTest to press what a player would see.
    public IEnumerable<BaseButton> VisibleButtons => _buttons.GetChildren().OfType<BaseButton>();
}
