using System.Numerics;
using Hedgerow.Rules;

int passed = 0, failed = 0;
void Test(string name, Action body)
{
    try { body(); passed++; Console.WriteLine($"ok    {name}"); }
    catch (Exception e) { failed++; Console.WriteLine($"FAIL  {name}: {e.Message}\n{e.StackTrace}"); }
}
void Eq<T>(T want, T got, string what = "") { if (!Equals(want, got)) throw new Exception($"{what} expected {want}, got {got}"); }
void Ok(string? error) { if (error != null) throw new Exception("rejected: " + error); }

Unit U(int id, int owner, float x, float y, int men = 6, UnitKind kind = UnitKind.Squad, Weapon? w = null) => new()
{ Id = id, Owner = owner, Name = "U" + id, Kind = kind, Pos = new(x, y), Men = Enumerable.Repeat(w ?? Weapon.Rifle, men).ToList() };
// Player 0 always draws first; a second unit each keeps the turn from ending.
Match M(FakeDice d, Battlefield? f, params Unit[] us) => new(f ?? new(), us.ToList(), d);

Test("Fire: hits, damage, one pin, casualties", () =>
{
    var m = M(new FakeDice(4, 4, 3, 4, 3, 1), null, U(0, 0, 10, 10, 3), U(1, 1, 50, 10, 8));
    Ok(m.Apply(new GiveOrder(0, 0, Order.Fire, null, 1)));
    Eq(Phase.ReactDown, m.Phase);
    Ok(m.Apply(new React(1, false)));
    // man1: 4 hit, 4 wound. man2: 3 miss. man3: 4 hit, 3 no wound.
    Eq(7, m.Get(1).Men.Count, "men"); Eq(1, m.Get(1).Pins, "pins");
});
Test("Going Down uses the target's die and gives a save", () =>
{
    var m = M(new FakeDice(4, 4, 5), null, U(0, 0, 10, 10, 1), U(1, 1, 50, 10, 8));
    Ok(m.Apply(new GiveOrder(0, 0, Order.Fire, null, 1)));
    Ok(m.Apply(new React(1, true)));
    Eq(8, m.Get(1).Men.Count, "men"); Eq(1, m.Get(1).Pins, "pins");
    Eq(Phase.KeepOrders, m.Phase);
});
Test("Order test: pins lower morale, pass removes one pin", () =>
{
    var m = M(new FakeDice(4, 3), null, U(0, 0, 10, 10), U(1, 1, 170, 110));
    m.Get(0).Pins = 2; // morale 9 - 2 = 7
    Ok(m.Apply(new GiveOrder(0, 0, Order.Advance, new(20, 10))));
    Eq(1, m.Get(0).Pins, "pins"); Eq(new Vector2(20, 10), m.Get(0).Pos, "pos");
});
Test("Order test: failure means Down and no move", () =>
{
    var m = M(new FakeDice(4, 4), null, U(0, 0, 10, 10), U(1, 1, 170, 110));
    m.Get(0).Pins = 2;
    Ok(m.Apply(new GiveOrder(0, 0, Order.Advance, new(20, 10))));
    Eq(Order.Down, m.Get(0).Order); Eq(new Vector2(10, 10), m.Get(0).Pos); Eq(2, m.Get(0).Pins);
});
Test("Rally ignores pins and clears them all", () =>
{
    var m = M(new FakeDice(5, 4), null, U(0, 0, 10, 10), U(1, 1, 170, 110));
    m.Get(0).Pins = 5;
    Ok(m.Apply(new GiveOrder(0, 0, Order.Rally)));
    Eq(0, m.Get(0).Pins);
});
Test("Double six: panic fire hits a friend", () =>
{
    var m = M(new FakeDice(6, 6, 1, 4, 4), null, U(0, 0, 10, 10, 1), U(2, 0, 30, 10), U(1, 1, 170, 110));
    m.Get(0).Pins = 1;
    Ok(m.Apply(new GiveOrder(0, 0, Order.Down)));
    // Pinned shooter needs 5+, so the 4 misses.
    Eq(6, m.Get(2).Men.Count); Eq(Order.Fire, m.Get(0).Order);
});
Test("Double six: running away increases the distance", () =>
{
    var m = M(new FakeDice(6, 6, 6), null, U(0, 0, 60, 60), U(1, 1, 100, 60));
    m.Get(0).Pins = 1;
    Ok(m.Apply(new GiveOrder(0, 0, Order.Fire, null, 1)));
    Eq(new Vector2(30, 60), m.Get(0).Pos);
});
Test("Officer nearby raises morale", () =>
{
    var m = M(new FakeDice(), null, U(0, 0, 10, 10), U(2, 0, 20, 10, 2, UnitKind.Officer), U(1, 1, 170, 110));
    Eq(11, m.MoraleOf(m.Get(0))); Eq(9, m.MoraleOf(m.Get(2)), "officer does not lead itself");
});
Test("Hit modifiers: moved, pinned, close range", () =>
{
    var m = M(new FakeDice(), null, U(0, 0, 10, 10), U(1, 1, 50, 10), U(2, 1, 20, 10));
    Eq(4, m.Preview(m.Get(0), m.Get(1), false).HitOn); Eq(5, m.Preview(m.Get(0), m.Get(1), true).HitOn);
    m.Get(0).Pins = 1;
    Eq(6, m.Preview(m.Get(0), m.Get(1), true).HitOn); Eq(4, m.Preview(m.Get(0), m.Get(2), false).HitOn);
});
Test("Walls and woods: cover, sight, movement cost", () =>
{
    var f = new Battlefield { Houses = { new(80, 80, 10, 10) }, Woods = { new(100, 0, 20, 20) }, Barriers = { new(new(48, 0), new(48, 20), Cover.Hard) } };
    Eq(Cover.Hard, f.CoverFrom(new(10, 10), new(50, 10)), "behind wall");
    Eq(Cover.None, f.CoverFrom(new(10, 10), new(70, 10)), "wall too far away");
    Eq(Cover.None, f.CoverFrom(new(70, 10), new(50, 10)), "wrong side");
    Eq(Cover.Soft, f.CoverFrom(new(90, 10), new(105, 10)), "in woods");
    Eq(false, f.CanSee(new(90, 10), new(130, 10)), "through woods");
    Eq(false, f.CanSee(new(70, 85), new(100, 85)), "through house");
    Eq(15f, f.MoveCost(new(43, 10), new(53, 10)), "crossing wall");
});
Test("Illegal orders are rejected and change nothing", () =>
{
    var f = new Battlefield { Houses = { new(20, 5, 5, 10) } };
    var m = M(new FakeDice(), f, U(0, 0, 10, 10), U(1, 1, 100, 10));
    foreach (var c in new Command[] {
        new GiveOrder(1, 1, Order.Down), new GiveOrder(0, 1, Order.Down), new GiveOrder(0, 99, Order.Down),
        new GiveOrder(0, 0, Order.Fire, null, 1), new GiveOrder(0, 0, Order.Run, new(30, 10)),
        new GiveOrder(0, 0, Order.Advance, new(10, 40)), new GiveOrder(0, 0, Order.Run, new(-5, 10)),
        new GiveOrder(0, 0, Order.Run, new(float.NaN, 10)), new React(0, true), new Shoot(0, 1) })
        if (m.Apply(c) == null) throw new Exception("accepted " + c);
    Eq(Order.None, m.Get(0).Order);
});
Test("Ambush interrupts a move, then the mover continues", () =>
{
    var m = M(new FakeDice(1) { Draws = new(new[] { 1, 0 }) }, null, U(0, 0, 10, 10), U(1, 1, 90, 10, 1));
    Ok(m.Apply(new GiveOrder(1, 1, Order.Ambush)));
    Ok(m.Apply(new GiveOrder(0, 0, Order.Run, new(40, 10))));
    Eq(Phase.ReactAmbush, m.Phase); Eq(1, m.Decider);
    if (m.Get(0).Pos.X is < 30 or > 31.5f) throw new Exception("stopped at " + m.Get(0).Pos);
    Ok(m.Apply(new React(1, true)));
    Eq(new Vector2(40, 10), m.Get(0).Pos);
    // The turn has already reset orders, so look for the shot in the log.
    Eq(1, m.Log.Count(e => e.Kind == EventKind.Shot), "ambush shots");
});
Test("Assault in the open: both strike, bigger loser destroyed", () =>
{
    var m = M(new FakeDice(4, 1, 4, 4), null, U(0, 0, 10, 10, 2), U(1, 1, 30, 10, 2));
    Ok(m.Apply(new GiveOrder(0, 0, Order.Run, null, 1)));
    Eq(false, m.Get(1).Alive); Eq(1, m.Get(0).Men.Count); Eq(Phase.Over, m.Phase); Eq<int?>(0, m.Winner);
});
Test("Assault over a wall: defenders strike first", () =>
{
    var f = new Battlefield { Barriers = { new(new(27, 0), new(27, 20), Cover.Hard) } };
    var m = M(new FakeDice(4, 4), f, U(0, 0, 10, 10, 2), U(1, 1, 30, 10, 2));
    Ok(m.Apply(new GiveOrder(0, 0, Order.Run, null, 1)));
    Eq(false, m.Get(0).Alive); Eq(2, m.Get(1).Men.Count);
});
Test("Assault over a wall on a Down unit: no first strike", () =>
{
    var f = new Battlefield { Barriers = { new(new(27, 0), new(27, 20), Cover.Hard) } };
    var m = M(new FakeDice(1, 1, 4, 4) { Draws = new(new[] { 1, 0 }) }, f, U(0, 0, 10, 10, 2), U(1, 1, 30, 10, 2));
    Ok(m.Apply(new GiveOrder(1, 1, Order.Down)));
    Ok(m.Apply(new GiveOrder(0, 0, Order.Run, null, 1)));
    Eq(false, m.Get(1).Alive); Eq(2, m.Get(0).Men.Count);
});
Test("Heavy losses force a morale check", () =>
{
    var m = M(new FakeDice(4, 4, 6, 6), null, U(0, 0, 10, 10, 1), U(1, 1, 50, 10, 2));
    Ok(m.Apply(new GiveOrder(0, 0, Order.Fire, null, 1))); Ok(m.Apply(new React(1, false)));
    Eq(false, m.Get(1).Alive);
});
Test("Keeping Down clears pins and leaves the bag", () =>
{
    var m = M(new FakeDice(1, 1, 1, 1), null, U(0, 0, 10, 10), U(1, 1, 170, 110));
    m.Get(0).Pins = 3;
    Ok(m.Apply(new GiveOrder(0, 0, Order.Down))); Ok(m.Apply(new GiveOrder(1, 1, Order.Rally)));
    Ok(m.Apply(new KeepOrders(0, new[] { 0 })));
    Eq(2, m.Turn); Eq(0, m.Get(0).Pins); Eq(0, m.DiceInBag(0)); Eq(1, m.DiceInBag(1));
});
Test("2000 random full matches finish, stay valid and replay exactly", () =>
{
    int[] wins = new int[3]; int asked = 0, ambush = 0, assaults = 0;
    for (int seed = 0; seed < 2000; seed++)
    {
        var r = new Random(seed); var m = Match.New(seed); var played = new List<Command>();
        while (m.Phase != Phase.Over)
        {
            if (played.Count > 500) throw new Exception("stuck, seed " + seed);
            var c = RandomCommand(m, r);
            if (m.Phase == Phase.ReactDown) asked++;
            if (m.Phase == Phase.ReactAmbush) ambush++;
            if (c is GiveOrder { Order: Order.Run, TargetId: not null }) assaults++;
            Ok(m.Apply(c)); played.Add(c);
            foreach (var u in m.Units.Where(u => u.Alive))
                if (!m.Field.Inside(u.Pos) || u.Pins < 0 || m.Field.Houses.Any(h => h.Contains(u.Pos))) throw new Exception("bad state, seed " + seed);
        }
        wins[m.Winner ?? 2]++;
        var again = Match.New(seed);
        foreach (var c in played) Ok(again.Apply(c));
        if (!again.Log.SequenceEqual(m.Log)) throw new Exception("replay differs, seed " + seed);
    }
    Console.WriteLine($"      Allies {wins[0]}, Germans {wins[1]}, draws {wins[2]}; down prompts {asked}, ambush prompts {ambush}, assaults {assaults}");
    if (asked == 0 || ambush == 0 || assaults == 0) throw new Exception("some rules were never exercised");
});

Console.WriteLine($"\n{passed} passed, {failed} failed");
return failed == 0 ? 0 : 1;

static Command RandomCommand(Match m, Random r)
{
    int p = m.Decider;
    if (m.Phase is Phase.ReactDown or Phase.ReactAmbush) return new React(p, r.Next(2) == 0);
    if (m.Phase == Phase.KeepOrders) return new KeepOrders(p, m.Keepable(p).Where(_ => r.Next(2) == 0).Select(u => u.Id).ToArray());
    var enemies = m.Living(1 - p).ToList();
    if (m.Phase == Phase.ChooseShot) return new Shoot(p, enemies.First(e => m.CanTarget(m.Active!, e)).Id);
    var mine = m.Living(p).Where(u => u.Order == Order.None).ToList();
    for (int i = 0; i < 40; i++)
    {
        var u = mine[r.Next(mine.Count)]; var e = enemies[r.Next(enemies.Count)];
        var dir = Vector2.Normalize(e.Pos - u.Pos + new Vector2(r.Next(-30, 31), r.Next(-30, 31)) + new Vector2(0.1f, 0));
        Command c = r.Next(8) switch
        {
            0 or 1 => new GiveOrder(p, u.Id, Order.Fire, null, e.Id),
            2 or 3 => new GiveOrder(p, u.Id, Order.Advance, u.Pos + dir * r.Next(3, 16)),
            4 => new GiveOrder(p, u.Id, Order.Run, u.Pos + dir * r.Next(5, 31)),
            5 or 6 => new GiveOrder(p, u.Id, Order.Run, null, e.Id),
            _ => new GiveOrder(p, u.Id, Order.Ambush)
        };
        if (m.Check(c) == null) return c;
    }
    return new GiveOrder(p, mine[0].Id, Order.Rally);
}

class FakeDice : IDice
{
    private readonly Queue<int> _d6;
    public Queue<int> Draws = new();
    public FakeDice(params int[] d6) => _d6 = new(d6);
    public int D6() => _d6.Count > 0 ? _d6.Dequeue() : throw new Exception("unexpected dice roll");
    public int Draw(int count) => Draws.Count > 0 ? Math.Min(Draws.Dequeue(), count - 1) : 0;
}
