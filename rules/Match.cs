using System.Numerics;
namespace Hedgerow.Rules;

public record ShotPreview(int Shots, int HitOn, int DamageOn, int SaveOn, Cover Cover, double Casualties, string Modifiers);

/// <summary>
/// The whole game with no graphics. Players change it only through Apply(command), so the same
/// seed and the same commands always replay the same match (the basis for saving and peer-to-peer).
/// </summary>
public class Match
{
    public static readonly string[] Sides = { "Allies", "Germans" };
    public Battlefield Field { get; }
    public List<Unit> Units { get; }
    public int Turn { get; private set; } = 1;
    public Phase Phase { get; private set; }
    /// <summary>The player who must make the next decision.</summary>
    public int Decider { get; private set; }
    /// <summary>The unit carrying out the current order.</summary>
    public Unit? Active { get; private set; }
    /// <summary>The unit being asked to react.</summary>
    public Unit? Reactor { get; private set; }
    /// <summary>The officer now handing out extra orders, if any.</summary>
    public Unit? Commander { get; private set; }
    /// <summary>0 or 1, or null for a draw. Only meaningful when Phase is Over.</summary>
    public int? Winner { get; private set; }
    public List<GameEvent> Log { get; } = new();

    private readonly int?[] _held;
    private readonly int[] _holdPoints = new int[2];
    private readonly IDice _dice;
    private readonly int[] _startCount = new int[2];
    private readonly HashSet<int> _kept = new();
    private readonly Queue<(int UnitId, Vector2 At)> _ambushes = new();
    private Vector2 _moveTo;
    private Unit? _assaulted, _shotTarget;
    private bool _defenderReady, _obeyed;
    private int _extraOrders;

    public Match(Battlefield field, List<Unit> units, IDice dice)
    {
        Field = field; Units = units; _dice = dice;
        _held = new int?[field.Objectives.Count];
        foreach (var u in units) _startCount[u.Owner]++;
        Say("Turn 1 begins.");
        DrawDie();
    }

    public static Match New(int seed)
    {
        var (f, u) = Scenario.Crossroads();
        return new Match(f, u, new SeededDice(seed));
    }

    public Unit Get(int id) => Units.First(u => u.Id == id);
    public IEnumerable<Unit> Living(int owner) => Units.Where(u => u.Alive && u.Owner == owner);
    /// <summary>A side has one die in the bag for each living unit with no order.</summary>
    public int DiceInBag(int owner) => Living(owner).Count(u => u.Order == Order.None);
    public int Lost(int owner) => _startCount[owner] - Living(owner).Count();
    /// <summary>Who last captured the objective. It stays theirs until the enemy takes it.</summary>
    public int? HolderOf(int objective) => _held[objective];
    public bool IsAt(int owner, int objective) =>
        Living(owner).Any(u => Vector2.Distance(u.Pos, Field.Objectives[objective].Pos) <= Tuning.ObjectiveRadius);
    public int Points(int owner) => _holdPoints[owner] + Tuning.KillPoints * Lost(1 - owner);
    public string Label(Unit u) => $"{Sides[u.Owner]} {u.Name}";

    // ---------- Legality ----------

    /// <summary>Null if the command is legal, otherwise the reason it is not.</summary>
    public string? Check(Command c)
    {
        if (Phase == Phase.Over) return "The battle is over.";
        if (c.Player != Decider) return $"Waiting for the {Sides[Decider]}.";
        switch (c)
        {
            case GiveOrder g when Phase == Phase.ChooseOrder: return CheckOrder(g);
            case EndCommand when Phase == Phase.ChooseOrder && Commander != null: return null;
            case Shoot s when Phase == Phase.ChooseShot:
                return s.TargetId is int id ? CheckTarget(Active!, id) : null;
            case React when Phase is Phase.ReactDown or Phase.ReactAmbush: return null;
            case KeepOrders k when Phase == Phase.KeepOrders:
                return k.UnitIds.All(id => Keepable(Decider).Any(u => u.Id == id)) ? null : "That unit cannot keep its order.";
            default: return "That cannot be done now.";
        }
    }

    /// <summary>Whether this unit may be given an order right now.</summary>
    public bool CanOrder(Unit u) => Phase == Phase.ChooseOrder && u.Alive && u.Owner == Decider && u.Order == Order.None &&
        (Commander == null || InCommand(Commander, u));

    private static bool InCommand(Unit officer, Unit u) => u != officer && u.Owner == officer.Owner &&
        Vector2.Distance(officer.Pos, u.Pos) <= Tuning.OfficerRadius;

    private string? CheckOrder(GiveOrder g)
    {
        var u = Units.FirstOrDefault(x => x.Id == g.UnitId);
        if (u is not { Alive: true } || u.Owner != g.Player) return "Choose one of your own units.";
        if (u.Order != Order.None) return "That unit already has an order this turn.";
        if (!CanOrder(u)) return $"Too far from the {Commander!.Name}: must be within {Tuning.OfficerRadius:0} m.";
        switch (g.Order)
        {
            case Order.None: return "Choose an order.";
            case Order.Fire: return g.TargetId is int t ? CheckTarget(u, t) : "Choose a target.";
            case Order.Advance:
                return g.Destination is Vector2 a ? CheckMove(u, a, Tuning.Advance, null) : "Choose where to go.";
            case Order.Run:
                if (g.TargetId is int e)
                {
                    var enemy = Units.FirstOrDefault(x => x.Id == e);
                    if (enemy is not { Alive: true } || enemy.Owner == u.Owner) return "Choose an enemy to assault.";
                    if (!Field.CanSee(u.Pos, enemy.Pos)) return "No line of sight to assault.";
                    return CheckMove(u, ContactPoint(u, enemy), Tuning.Run, enemy);
                }
                return g.Destination is Vector2 r ? CheckMove(u, r, Tuning.Run, null) : "Choose where to go.";
            default: return null;
        }
    }

    private string? CheckTarget(Unit shooter, int id)
    {
        var t = Units.FirstOrDefault(x => x.Id == id);
        if (t is not { Alive: true } || t.Owner == shooter.Owner) return "Choose an enemy unit.";
        if (Vector2.Distance(shooter.Pos, t.Pos) > shooter.MaxRange) return "Out of range.";
        return Field.CanSee(shooter.Pos, t.Pos) ? null : "No line of sight.";
    }

    private string? CheckMove(Unit u, Vector2 to, float limit, Unit? assault)
    {
        if (!float.IsFinite(to.X) || !float.IsFinite(to.Y) || !Field.Inside(to)) return "Off the battlefield.";
        if (Field.HouseBlocks(u.Pos, to)) return "A house is in the way.";
        float cost = Field.MoveCost(u.Pos, to);
        if (cost > limit + 0.01f) return $"Too far: needs {cost:0} m of {limit:0} m.";
        foreach (var o in Units.Where(x => x.Alive && x != u && x != assault))
        {
            float gap = o.Owner == u.Owner
                ? Vector2.Distance(o.Pos, to)
                : Battlefield.DistanceTo(o.Pos, new Barrier(u.Pos, Vector2.Distance(u.Pos, to) < 0.01f ? to + new Vector2(0.01f, 0) : to, Cover.None));
            if (gap < Tuning.Contact - 0.01f) return "Too close to another unit.";
        }
        return null;
    }

    private static Vector2 ContactPoint(Unit u, Unit enemy)
    {
        float d = Vector2.Distance(u.Pos, enemy.Pos);
        return d <= Tuning.Contact ? u.Pos : enemy.Pos + (u.Pos - enemy.Pos) / d * Tuning.Contact;
    }

    public bool CanTarget(Unit shooter, Unit target) => CheckTarget(shooter, target.Id) == null;
    public IEnumerable<Unit> Keepable(int owner) => Living(owner).Where(u => u.Order is Order.Ambush or Order.Down);

    // ---------- Odds, shared by the rules and the screen ----------

    public int MoraleOf(Unit u, bool ignorePins = false)
    {
        bool led = Living(u.Owner).Any(o => o != u && o.Kind == UnitKind.Officer &&
            Vector2.Distance(o.Pos, u.Pos) <= Tuning.OfficerRadius);
        return Tuning.Morale(u.Quality) + (led ? Tuning.OfficerBonus : 0) - (ignorePins ? 0 : u.Pins);
    }

    public ShotPreview Preview(Unit s, Unit t, bool moved)
    {
        float d = Vector2.Distance(s.Pos, t.Pos);
        int shots = s.Firing(d, moved).Sum(w => w.Shots);
        int hit = 4;
        var notes = new List<string>();
        void Mod(bool applies, int change, string note) { if (applies) { hit += change; notes.Add(note); } }
        Mod(d <= Tuning.CloseRange, -1, "+1 close range");
        Mod(d > Tuning.LongRange, 1, "-1 long range");
        Mod(t.Men.Count <= Tuning.SmallTarget, 1, "-1 small target");
        Mod(moved, 1, "-1 moved");
        Mod(s.Pins > 0, 1, "-1 pinned");
        Mod(s.Quality == Quality.Inexperienced, 1, "-1 inexperienced");
        hit = Math.Clamp(hit, 2, 6);
        int dmg = Tuning.DamageOn(t.Quality);
        var cover = Field.CoverFrom(s.Pos, t.Pos);
        int save = cover switch { Cover.Hard => 4, Cover.Soft => 5, _ => 7 };
        if (t.Order == Order.Down) save = Math.Min(save - 1, 5);
        double each = P(hit) * P(dmg) * (1 - P(save));
        return new(shots, hit, dmg, save, cover, Math.Min(shots * each, t.Men.Count), string.Join(", ", notes));
        static double P(int on) => Math.Clamp((7 - on) / 6.0, 0, 1);
    }

    // ---------- Commands ----------

    public string? Apply(Command c)
    {
        var why = Check(c);
        if (why != null) return why;
        switch (c)
        {
            case GiveOrder g: StartOrder(g); break;
            case Shoot s:
                if (s.TargetId is int id) BeginShot(Get(id));
                else { Say($"{Label(Active!)} holds fire."); EndActivation(); }
                break;
            case React r when Phase == Phase.ReactDown: ReactDown(r.Yes); break;
            case React r: ReactAmbush(r.Yes); break;
            case EndCommand:
                Say($"{Label(Commander!)} gives no extra order.");
                Commander = null;
                DrawDie();
                break;
            case KeepOrders k:
                foreach (var i in k.UnitIds) _kept.Add(i);
                AskKeep(Decider + 1);
                break;
        }
        return null;
    }

    private void StartOrder(GiveOrder g)
    {
        var u = Active = Get(g.UnitId);
        u.Order = g.Order;
        Say($"{Label(u)}: {g.Order}.");
        _obeyed = (u.Pins == 0 && g.Order != Order.Rally) || OrderTest(u, g.Order == Order.Rally);
        if (!_obeyed) { EndActivation(); return; }
        switch (g.Order)
        {
            case Order.Fire: BeginShot(Get(g.TargetId!.Value)); break;
            case Order.Advance: StartMove(g.Destination!.Value, null); break;
            case Order.Run:
                var enemy = g.TargetId is int t ? Get(t) : null;
                StartMove(enemy != null ? ContactPoint(u, enemy) : g.Destination!.Value, enemy);
                break;
            case Order.Rally: u.Pins = 0; Say("All pins removed."); EndActivation(); break;
            default: EndActivation(); break;
        }
    }

    private bool OrderTest(Unit u, bool rally)
    {
        int need = MoraleOf(u, rally), roll = _dice.D6() + _dice.D6();
        if (roll == 12) { Panic(u); return false; }
        if (roll <= need)
        {
            Say($"Order test: rolled {roll}, needed {need} or less. Obeyed.");
            if (u.Pins > 0) u.Pins--;
            return true;
        }
        Say($"Order test: rolled {roll}, needed {need} or less. Failed, unit goes Down.");
        u.Order = Order.Down;
        return false;
    }

    /// <summary>Double six: the unit fires on friends or runs from the enemy.</summary>
    private void Panic(Unit u)
    {
        Say("Double six! The order is a disaster.");
        u.Order = Order.Down;
        if (_dice.D6() <= 3)
        {
            var friend = Living(u.Owner).Where(f => f != u && Vector2.Distance(f.Pos, u.Pos) <= u.MaxRange && Field.CanSee(u.Pos, f.Pos))
                .OrderBy(f => Vector2.Distance(f.Pos, u.Pos)).FirstOrDefault();
            if (friend == null) { Say($"{Label(u)} hides."); return; }
            Say($"{Label(u)} fires on its own side!");
            u.Order = Order.Fire;
            ResolveShot(u, friend, false);
            return;
        }
        var enemy = Living(1 - u.Owner).OrderBy(e => Vector2.Distance(e.Pos, u.Pos)).First();
        var away = Vector2.Normalize(u.Pos - enemy.Pos);
        for (float d = Tuning.Run; d > 0; d -= 1)
        {
            var to = Vector2.Clamp(u.Pos + away * d, Vector2.Zero, new(Field.Width, Field.Height));
            if (CheckMove(u, to, Tuning.Run, null) != null) continue;
            u.Pos = to;
            break;
        }
        Say($"{Label(u)} runs away!");
    }

    // ---------- Moving and ambushes ----------

    private void StartMove(Vector2 to, Unit? assault)
    {
        var u = Active!;
        _moveTo = to; _assaulted = assault;
        // Judged for the whole charge now, because ambushes stop the mover part-way.
        _defenderReady = assault != null && assault.Order != Order.Down &&
            (Field.ObstacleCost(u.Pos, assault.Pos) > 0.5f || Field.InWoods(assault.Pos) ||
             Field.GroundAt(assault.Pos) - Field.GroundAt(u.Pos) >= Tuning.UphillAssault);
        _ambushes.Clear();
        var from = u.Pos;
        int steps = Math.Max(1, (int)MathF.Ceiling(Vector2.Distance(from, to)));
        var found = new List<(int Step, int Id)>();
        foreach (var a in Living(1 - u.Owner).Where(x => x.Order == Order.Ambush))
        {
            bool Sees(Vector2 p) => Vector2.Distance(a.Pos, p) <= a.MaxRange && Field.CanSee(a.Pos, p);
            // Two chances: when the mover is first seen in the open, and where it stops.
            for (int i = 1; i < steps; i++)
            {
                var p = Vector2.Lerp(from, to, i / (float)steps);
                if (Field.InWoods(p) || !Sees(p)) continue;
                found.Add((i, a.Id));
                break;
            }
            if (Sees(to)) found.Add((steps, a.Id));
        }
        foreach (var (step, id) in found.OrderBy(x => x.Step))
            _ambushes.Enqueue((id, Vector2.Lerp(from, to, step / (float)steps)));
        ContinueMove();
    }

    private void ContinueMove()
    {
        var u = Active!;
        while (_ambushes.TryDequeue(out var a))
        {
            var ambusher = Get(a.UnitId);
            if (!ambusher.Alive || ambusher.Order != Order.Ambush) continue;
            u.Pos = a.At;
            Reactor = ambusher; Decider = ambusher.Owner; Phase = Phase.ReactAmbush;
            return;
        }
        u.Pos = _moveTo;
        if (_assaulted != null) { ResolveAssault(u, _assaulted); EndActivation(); }
        else if (u.Order == Order.Advance && Living(1 - u.Owner).Any(e => CanTarget(u, e)))
        {
            Decider = u.Owner; Phase = Phase.ChooseShot;
        }
        else EndActivation();
    }

    private void ReactAmbush(bool fire)
    {
        var a = Reactor!; Reactor = null;
        if (fire)
        {
            Say($"{Label(a)} springs its ambush!");
            a.Order = Order.Fire;
            ResolveShot(a, Active!, false);
        }
        if (Active!.Alive) ContinueMove(); else EndActivation();
    }

    // ---------- Shooting ----------

    private void BeginShot(Unit target)
    {
        _shotTarget = target;
        if (target.Order == Order.None)
        {
            Reactor = target; Decider = target.Owner; Phase = Phase.ReactDown;
            return;
        }
        FinishShot();
    }

    private void ReactDown(bool down)
    {
        if (down) { Reactor!.Order = Order.Down; Say($"{Label(Reactor)} goes Down, using its die."); }
        Reactor = null;
        FinishShot();
    }

    private void FinishShot()
    {
        ResolveShot(Active!, _shotTarget!, Active!.Order == Order.Advance);
        EndActivation();
    }

    private int Roll(int count, int on) { int n = 0; for (int i = 0; i < count; i++) if (_dice.D6() >= on) n++; return n; }

    private void ResolveShot(Unit s, Unit t, bool moved)
    {
        var p = Preview(s, t, moved);
        float d = Vector2.Distance(s.Pos, t.Pos);
        int hits = 0, wounds = 0;
        foreach (var w in s.Firing(d, moved))
        {
            int h = Roll(w.Shots, p.HitOn);
            hits += h;
            wounds += Roll(h, Math.Max(2, p.DamageOn - w.Pen));
        }
        int saved = p.SaveOn <= 6 ? Roll(wounds, p.SaveOn) : 0;
        int dead = Math.Min(wounds - saved, t.Men.Count);
        Say($"{Label(s)} fires at {t.Name}: {p.Shots} shots, {hits} hit, {wounds} wound, {saved} saved. {dead} lost.", EventKind.Shot, s.Pos, t.Pos);
        if (hits > 0) t.Pins++;
        bool heavy = dead > 0 && dead * 2 >= t.Men.Count;
        Kill(t, dead);
        if (!heavy || !t.Alive) return;
        int need = MoraleOf(t), roll = _dice.D6() + _dice.D6();
        Say($"Heavy losses: {t.Name} rolled {roll}, needed {need} or less.");
        if (roll > need) { Say($"{Label(t)} breaks."); Kill(t, t.Men.Count); }
    }

    private void Kill(Unit u, int count)
    {
        if (count <= 0 || !u.Alive) return;
        u.Men.Sort((a, b) => a.Priority.CompareTo(b.Priority));
        u.Men.RemoveRange(0, Math.Min(count, u.Men.Count));
        if (!u.Alive) Say($"{Label(u)} is destroyed!", EventKind.Destroyed, u.Pos, u.Pos);
    }

    // ---------- Close combat ----------

    private void ResolveAssault(Unit a, Unit d)
    {
        Say($"{Label(a)} assaults {d.Name}!" + (_defenderReady ? " The defenders strike first." : ""));
        bool first = _defenderReady;
        for (int round = 0; round < 50 && a.Alive && d.Alive; round++)
        {
            int byD = Math.Min(Strikes(d, a), a.Men.Count), byA;
            if (first) { Kill(a, byD); byA = Math.Min(Strikes(a, d), d.Men.Count); Kill(d, byA); }
            else { byA = Math.Min(Strikes(a, d), d.Men.Count); Kill(a, byD); Kill(d, byA); }
            Say($"Close combat: attackers lose {byD}, defenders lose {byA}.");
            if (byA > byD) Kill(d, d.Men.Count);
            else if (byD > byA) Kill(a, a.Men.Count);
        }
        if (a.Alive && !d.Alive) a.Pos = d.Pos;

        int Strikes(Unit from, Unit to) =>
            Roll(from.Men.Sum(w => w == Weapon.Smg ? 2 : 1), Tuning.DamageOn(to.Quality));
    }

    // ---------- Turn flow ----------

    private void DrawDie()
    {
        int a = DiceInBag(0), b = DiceInBag(1);
        if (a + b == 0) { EndTurn(); return; }
        Decider = _dice.Draw(a + b) < a ? 0 : 1;
        Phase = Phase.ChooseOrder;
        Say($"Die drawn: {Sides[Decider]}.");
    }

    private void EndActivation()
    {
        var acted = Active!;
        Active = Reactor = _assaulted = _shotTarget = null;
        if (!Living(0).Any() || !Living(1).Any()) { Finish(); return; }
        if (Commander != null) _extraOrders--;
        else if (acted is { Kind: UnitKind.Officer, Alive: true } && _obeyed && acted.Order != Order.Down)
        {
            Commander = acted;
            _extraOrders = Tuning.ExtraOrders;
        }
        if (Commander is { Alive: true } c && _extraOrders > 0 && Living(c.Owner).Any(u => u.Order == Order.None && InCommand(c, u)))
        {
            Decider = c.Owner; Phase = Phase.ChooseOrder;
            Say($"{Label(c)} may order a nearby unit to act now.");
            return;
        }
        Commander = null;
        DrawDie();
    }

    private void ScoreObjectives()
    {
        for (int i = 0; i < _held.Length; i++)
        {
            bool a = IsAt(0, i), b = IsAt(1, i);
            int? now = a == b ? _held[i] : a ? 0 : 1;
            if (now != _held[i]) Say($"{Sides[now!.Value]} capture the {Field.Objectives[i].Name}!");
            _held[i] = now;
            if (now is int p) _holdPoints[p] += Tuning.HoldPoints;
        }
        if (_held.Length > 0) Say($"End of turn {Turn}. Points: Allies {Points(0)}, Germans {Points(1)}.");
    }

    private void EndTurn()
    {
        ScoreObjectives();
        if (Turn >= Tuning.Turns) { Finish(); return; }
        _kept.Clear();
        AskKeep(0);
    }

    private void AskKeep(int player)
    {
        for (; player < 2; player++)
            if (Keepable(player).Any()) { Decider = player; Phase = Phase.KeepOrders; return; }
        foreach (var u in Units.Where(u => u.Alive))
        {
            if (!_kept.Contains(u.Id)) u.Order = Order.None;
            else if (u.Order == Order.Down) u.Pins = 0;
        }
        Turn++;
        Say($"Turn {Turn} begins.");
        DrawDie();
    }

    private void Finish()
    {
        Phase = Phase.Over;
        Commander = null;
        int a = Points(0), b = Points(1);
        bool alive0 = Living(0).Any(), alive1 = Living(1).Any();
        // Wiping out the enemy wins outright, whatever the points say.
        Winner = alive0 != alive1 ? (alive0 ? 0 : 1) : a == b ? null : a > b ? 0 : 1;
        string why = alive0 != alive1 ? " by wiping out the enemy" : "";
        Say((Winner is int w ? $"The {Sides[w]} win{why}." : "A draw.") + $" Points: Allies {a}, Germans {b}.");
    }

    private void Say(string text, EventKind kind = EventKind.Info, Vector2 from = default, Vector2 to = default) =>
        Log.Add(new(kind, text, from, to));
}
