using System.Numerics;
namespace Hedgerow.Rules;

public record ShotPreview(int Shots, int HitOn, int DamageOn, int SaveOn, Cover Cover, double Casualties, string Modifiers, WeaponKind Kind);

/// <summary>A route outdoors from Start to End, then into House if there is one.</summary>
public record MovePlan(Vector2 Start, Vector2 End, float Cost, int? House, int Floor, string? Error);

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
    private MovePlan _plan = null!;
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
            case Order.Ambush when u.Kind == UnitKind.Mortar: return "Mortars are too slow to ambush.";
            case Order.Fire: return g.TargetId is int t ? CheckTarget(u, t) : "Choose a target.";
            case Order.Advance:
                if (g.TargetId != null) return "Use Run to assault.";
                return g.Destination != null || g.House != null ? Plan(g).Error : "Choose where to go.";
            case Order.Run:
                if (g.TargetId is int e)
                {
                    var enemy = Units.FirstOrDefault(x => x.Id == e);
                    if (enemy is not { Alive: true } || enemy.Owner == u.Owner) return "Choose an enemy to assault.";
                    if (!Field.Sees(u.Spot, enemy.Spot)) return "No line of sight to assault.";
                    return Plan(g).Error;
                }
                return g.Destination != null || g.House != null ? Plan(g).Error : "Choose where to go.";
            default: return null;
        }
    }

    private string? CheckTarget(Unit shooter, int id)
    {
        var t = Units.FirstOrDefault(x => x.Id == id);
        if (t is not { Alive: true } || t.Owner == shooter.Owner) return "Choose an enemy unit.";
        if (shooter.House != null && shooter.Kind == UnitKind.Mortar) return "A mortar can't fire from inside a house.";
        float d = Vector2.Distance(shooter.Pos, t.Pos);
        if (d > shooter.MaxRange) return "Out of range.";
        var fire = shooter.Firing(d, shooter.Order == Order.Advance);
        if (!fire.Any()) return $"Too close: the mortar needs {Weapon.Mortar.MinRange:0} m.";
        if (CanReach(shooter, t.Spot)) return null;
        return fire.First().Kind == WeaponKind.Mortar ? "No friendly unit can see the target." : "No line of sight.";
    }

    /// <summary>Works out the route, cost and legality of a move. Error is null if it is legal.</summary>
    public MovePlan Plan(GiveOrder g)
    {
        var u = Get(g.UnitId);
        return Plan(u, g.Destination ?? u.Pos, g.House, g.Floor, g.Order == Order.Run ? Tuning.Run : Tuning.Advance,
            g.TargetId is int id ? Get(id) : null);
    }

    private MovePlan Plan(Unit u, Vector2 dest, int? house, int floor, float limit, Unit? assault)
    {
        MovePlan Bad(string why) => new(u.Pos, u.Pos, 0, null, 0, why);
        if (house is int n && (n < 0 || n >= Field.Houses.Count || floor is < 0 or > 1)) return Bad("There is no such house or floor.");
        if (house != null && house == u.House)
        {
            if (floor == u.Floor) return Bad("The unit is already there.");
            return new(u.Pos, u.Pos, Tuning.StairsCost, house, floor, null);
        }
        int? into = assault != null ? assault.House : house;
        var goal = into is int k ? Field.Houses[k].Centre : assault?.Pos ?? dest;
        if (!float.IsFinite(goal.X) || !float.IsFinite(goal.Y) || !Field.Inside(goal)) return Bad("Off the battlefield.");
        var from = u.House is int h ? Field.DoorFacing(h, goal) : u.Pos;
        var to = into is int door ? Field.DoorFacing(door, from) : assault != null ? ContactPoint(from, assault.Pos) : goal;
        if (Field.HouseBlocks(from, to)) return Bad("A house is in the way.");
        if (house != null && Units.FirstOrDefault(x => x.Alive && x != u && x.House == house) is { } inside)
            return Bad(inside.Owner == u.Owner ? "That house is full." : "The enemy holds that house. Use Run on them to storm it.");
        float cost = Field.MoveCost(from, to) + (u.House != null && u.Floor > 0 ? Tuning.StairsCost : 0) +
            (into != null ? Tuning.EnterCost : 0) + (house != null && floor > 0 ? Tuning.StairsCost : 0);
        if (cost > limit + 0.01f) return Bad($"Too far: needs {cost:0} m of {limit:0} m.");
        foreach (var o in Units.Where(x => x.Alive && x != u && x != assault && x.House == null))
        {
            if (o.Owner == u.Owner && into != null) continue;
            float gap = o.Owner == u.Owner
                ? Vector2.Distance(o.Pos, to)
                : Battlefield.DistanceTo(o.Pos, new Barrier(from, Vector2.Distance(from, to) < 0.01f ? to + new Vector2(0.01f, 0) : to, Cover.None));
            if (gap < Tuning.Contact - 0.01f) return Bad("Too close to another unit.");
        }
        return new(from, to, cost, house, floor, null);
    }

    private static Vector2 ContactPoint(Vector2 from, Vector2 enemy)
    {
        float d = Vector2.Distance(from, enemy);
        return d <= Tuning.Contact ? from : enemy + (from - enemy) / d * Tuning.Contact;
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

    /// <summary>Whether the unit could fire at something standing there, given range and sight.</summary>
    public bool CanReach(Unit s, Spot at)
    {
        var fire = s.Firing(Vector2.Distance(s.Pos, at.Pos), s.Order == Order.Advance);
        if (!fire.Any()) return false;
        // A mortar fires over obstacles, so any friend can spot for it.
        return fire.First().Kind == WeaponKind.Mortar
            ? Living(s.Owner).Any(f => Field.Sees(f.Spot, at))
            : Field.Sees(s.Spot, at);
    }

    public ShotPreview Preview(Unit s, Unit t, bool moved)
    {
        float d = Vector2.Distance(s.Pos, t.Pos);
        var fire = s.Firing(d, moved).ToList();
        var kind = fire.Count > 0 ? fire[0].Kind : WeaponKind.Normal;
        var notes = new List<string>();
        int hit = 4;
        void Mod(bool applies, int change, string note) { if (applies) { hit += change; notes.Add(note); } }
        var cover = Field.CoverBetween(s.Spot, t.Spot);
        switch (kind)
        {
            case WeaponKind.Mortar:
                bool sees = Field.Sees(s.Spot, t.Spot);
                hit = sees ? Tuning.MortarSeen : Tuning.MortarSpotted;
                if (!sees) notes.Add("spotted by a friend");
                // Bombs fall behind walls and hedges. Trees and roofs help a little.
                cover = t.House != null || Field.InWoods(t.Pos) ? Cover.Soft : Cover.None;
                break;
            case WeaponKind.Sniper:
                hit = Tuning.SniperHit;
                notes.Add("aimed shot");
                if (cover != Cover.None) cover--;
                break;
            default:
                Mod(d <= Tuning.CloseRange, -1, "+1 close range");
                Mod(d > Tuning.LongRange, 1, "-1 long range");
                Mod(t.Men.Count <= Tuning.SmallTarget, 1, "-1 small target");
                Mod(moved, 1, "-1 moved");
                break;
        }
        Mod(s.Pins > 0, 1, "-1 pinned");
        Mod(s.Quality == Quality.Inexperienced, 1, "-1 inexperienced");
        hit = Math.Clamp(hit, 2, 6);
        // Weapons that fire together all have the same Pen.
        int dmg = Math.Max(2, Tuning.DamageOn(t.Quality) - (fire.Count > 0 ? fire[0].Pen : 0));
        int save = cover switch { Cover.Hard => 4, Cover.Soft => 5, _ => 7 };
        if (t.Order == Order.Down) save = Math.Min(save - 1, 5);
        int shots = fire.Sum(w => w.Shots);
        double hits = shots * P(hit);
        if (kind == WeaponKind.Mortar) hits *= Enumerable.Range(1, 6).Average(roll => BlastHits(t, roll));
        return new(shots, hit, dmg, save, cover, Math.Min(hits * P(dmg) * (1 - P(save)), t.Men.Count), string.Join(", ", notes), kind);
        static double P(int on) => Math.Clamp((7 - on) / 6.0, 0, 1);
    }

    private static int BlastHits(Unit t, int roll) =>
        (t.Men.Count <= Tuning.SmallTarget ? Math.Min(roll, Tuning.MortarSmallHits) : roll) + (t.House != null ? Tuning.MortarHouseHits : 0);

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
            case Order.Advance: StartMove(Plan(g), null); break;
            case Order.Run:
                StartMove(Plan(g), g.TargetId is int t ? Get(t) : null);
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
            var friend = Living(u.Owner).Where(f => f != u && Field.Sees(u.Spot, f.Spot) && CanReach(u, f.Spot))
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
            if (Plan(u, to, null, 0, Tuning.Run, null).Error != null) continue;
            u.Pos = to; u.House = null; u.Floor = 0;
            break;
        }
        Say($"{Label(u)} runs away!");
    }

    // ---------- Moving and ambushes ----------

    private void StartMove(MovePlan plan, Unit? assault)
    {
        var u = Active!;
        var to = plan.End;
        _plan = plan; _assaulted = assault;
        _ambushes.Clear();
        if (plan.House != null && plan.House == u.House) { ContinueMove(); return; } // Only using the stairs.
        // On the way the unit is outdoors, where ambushers can catch it.
        u.Pos = plan.Start; u.House = null; u.Floor = 0;
        // Judged for the whole charge now, because ambushes stop the mover part-way.
        _defenderReady = assault != null && assault.Order != Order.Down &&
            (assault.House != null || Field.ObstacleCost(u.Pos, assault.Pos) > 0.5f || Field.InWoods(assault.Pos) ||
             Field.GroundAt(assault.Pos) - Field.GroundAt(u.Pos) >= Tuning.UphillAssault);
        var from = u.Pos;
        int steps = Math.Max(1, (int)MathF.Ceiling(Vector2.Distance(from, to)));
        var found = new List<(int Step, int Id)>();
        foreach (var a in Living(1 - u.Owner).Where(x => x.Order == Order.Ambush))
        {
            bool Sees(Vector2 p) => Vector2.Distance(a.Pos, p) <= a.MaxRange && Field.Sees(a.Spot, new(p));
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
        u.Pos = _plan.House is int home ? Field.Houses[home].Centre : _plan.End;
        u.House = _plan.House; u.Floor = _plan.Floor;
        if (u.House != null) Say($"{Label(u)} is in the house, {(u.Floor > 0 ? "upstairs" : "on the ground floor")}.");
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
        float up = Field.StandingAt(s.Spot) - Field.GroundAt(s.Pos), tUp = Field.StandingAt(t.Spot) - Field.GroundAt(t.Pos);
        bool mortar = p.Kind == WeaponKind.Mortar;
        int hits = Roll(p.Shots, p.HitOn);
        if (mortar)
        {
            if (hits == 0)
            {
                Say($"{Label(s)} fires at {t.Name}: the bomb misses.", EventKind.Blast, s.Pos, t.Pos + new Vector2(6, 6), up);
                return;
            }
            hits = BlastHits(t, _dice.D6());
        }
        int wounds = Roll(hits, p.DamageOn), saved = p.SaveOn <= 6 ? Roll(wounds, p.SaveOn) : 0;
        int dead = Math.Min(wounds - saved, t.Men.Count);
        Say($"{Label(s)} fires at {t.Name}: {(mortar ? "bomb on target" : p.Shots + (p.Shots == 1 ? " shot" : " shots"))}, {hits} hit, {wounds} wound, {saved} saved. {dead} lost.",
            mortar ? EventKind.Blast : EventKind.Shot, s.Pos, t.Pos, up, tUp);
        if (hits > 0) t.Pins += mortar ? Tuning.MortarPins : 1;
        bool heavy = dead > 0 && dead * 2 >= t.Men.Count;
        Kill(t, dead, p.Kind == WeaponKind.Sniper);
        if (!heavy || !t.Alive) return;
        int need = MoraleOf(t), roll = _dice.D6() + _dice.D6();
        Say($"Heavy losses: {t.Name} rolled {roll}, needed {need} or less.");
        if (roll > need) { Say($"{Label(t)} breaks."); Kill(t, t.Men.Count); }
    }

    /// <summary>Removes the least valuable soldiers first, or the most valuable if a sniper chose them.</summary>
    private void Kill(Unit u, int count, bool chosen = false)
    {
        if (count <= 0 || !u.Alive) return;
        count = Math.Min(count, u.Men.Count);
        u.Men.Sort((a, b) => a.Priority.CompareTo(b.Priority));
        if (chosen) Say($"The sniper picks off the {u.Men[^1].Name.ToLower()} carrier.");
        u.Men.RemoveRange(chosen ? u.Men.Count - count : 0, count);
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
        if (a.Alive && !d.Alive) { a.Pos = d.Pos; a.House = d.House; a.Floor = 0; }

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

    private void Say(string text, EventKind kind = EventKind.Info, Vector2 from = default, Vector2 to = default,
        float fromUp = 0, float toUp = 0) => Log.Add(new(kind, text, from, to, fromUp, toUp));
}
