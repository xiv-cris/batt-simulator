using System.Numerics;
using Hedgerow.Rules;
using V = System.Numerics.Vector2;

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
    var m = M(new FakeDice(5, 4, 6, 6), null, U(0, 0, 10, 10, 1), U(1, 1, 50, 10, 2));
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
Test("Hills block sight, and high ground sees over a house", () =>
{
    var f = new Battlefield { Hills = { new(new(50, 50), 10, 20, 8) } };
    Eq(false, f.CanSee(new(20, 50), new(80, 50)), "through the hill");
    Eq(true, f.CanSee(new(50, 50), new(120, 50)), "from the top");
    Eq(false, f.CanSee(new(50, 50), new(72, 50)), "dead ground at the foot");
    f.Houses.Add(new(90, 45, 5, 10));
    Eq(false, f.CanSee(new(75, 50), new(170, 50)), "house blocks on the flat");
    f.Hills[0] = new(new(50, 50), 10, 20, 30);
    Eq(true, f.CanSee(new(58, 50), new(170, 50)), "over the roof");
});
Test("Climbing costs movement, going down is free", () =>
{
    var f = new Battlefield { Hills = { new(new(50, 50), 10, 20, 8) } };
    Eq(28f, MathF.Round(f.MoveCost(new(30, 50), new(50, 50)), 2), "up");
    Eq(20f, MathF.Round(f.MoveCost(new(50, 50), new(30, 50)), 2), "down");
});
Test("Firing from high ground weakens walls and hedges, not woods", () =>
{
    var f = new Battlefield { Hills = { new(new(20, 10), 5, 10, 8) }, Barriers = { new(new(48, 0), new(48, 20), Cover.Hard), new(new(68, 0), new(68, 20), Cover.Soft) }, Woods = { new(100, 0, 20, 20) } };
    Eq(Cover.Soft, f.CoverFrom(new(20, 10), new(50, 10)), "wall");
    Eq(Cover.None, f.CoverFrom(new(20, 10), new(70, 10)), "hedge");
    Eq(Cover.Soft, f.CoverFrom(new(20, 10), new(105, 10)), "woods");
    Eq(Cover.Hard, f.CoverFrom(new(35, 10), new(50, 10)), "level ground");
});
Test("Assault uphill: defenders strike first", () =>
{
    var f = new Battlefield { Hills = { new(new(30, 10), 6, 14, 8) } };
    var m = M(new FakeDice(4, 4), f, U(0, 0, 12, 10, 2), U(1, 1, 25, 10, 2));
    Ok(m.Apply(new GiveOrder(0, 0, Order.Run, null, 1)));
    Eq(false, m.Get(0).Alive); Eq(2, m.Get(1).Men.Count);
});
Test("The map is fair: sight works both ways and both sides match", () =>
{
    var (f, _) = Scenario.Crossroads(); var r = new Random(1);
    V P() => new(r.NextSingle() * 180, r.NextSingle() * 120);
    V Flip(V p) => new(180 - p.X, 120 - p.Y);
    foreach (var o in f.Objectives)
        if (!f.Objectives.Any(x => V.Distance(x.Pos, Flip(o.Pos)) < 0.01f)) throw new Exception("unfair objective " + o.Name);
    int sightDiff = 0, sideDiff = 0; const int n = 20000;
    for (int i = 0; i < n; i++)
    {
        V a = P(), b = P();
        if (f.CanSee(a, b) != f.CanSee(b, a)) sightDiff++;
        if (f.CanSee(a, b) != f.CanSee(Flip(a), Flip(b)) || MathF.Abs(f.GroundAt(a) - f.GroundAt(Flip(a))) > 0.001f) sideDiff++;
    }
    // Rounding may flip a sight line that exactly grazes an edge.
    if (sightDiff > n / 1000 || sideDiff > n / 1000) throw new Exception($"one-way sight {sightDiff}, uneven sides {sideDiff}");
});
Test("Officer: one nearby unit may act next, then a die is drawn", () =>
{
    var m = M(new FakeDice { Draws = new(new[] { 0, 99 }) }, null, U(0, 0, 10, 10, 2, UnitKind.Officer), U(2, 0, 30, 10), U(3, 0, 20, 20), U(4, 0, 60, 10), U(1, 1, 170, 110));
    // Measured after the officer moves: U2 comes into reach, U4 stays out of it.
    Ok(m.Apply(new GiveOrder(0, 0, Order.Advance, new(16, 10))));
    Eq<Unit?>(m.Get(0), m.Commander); Eq(0, m.Decider); Eq(true, m.CanOrder(m.Get(2))); Eq(false, m.CanOrder(m.Get(4)));
    if (m.Apply(new GiveOrder(0, 4, Order.Ambush)) == null) throw new Exception("ordered a distant unit");
    Ok(m.Apply(new GiveOrder(0, 2, Order.Ambush)));
    Eq<Unit?>(null, m.Commander); Eq(1, m.Decider, "next die"); Eq(2, m.DiceInBag(0));
});
Test("Officer: the extra order can be declined, but only when offered", () =>
{
    var m = M(new FakeDice { Draws = new(new[] { 0, 99 }) }, null, U(0, 0, 10, 10, 2, UnitKind.Officer), U(2, 0, 20, 10), U(1, 1, 170, 110));
    if (m.Apply(new EndCommand(0)) == null) throw new Exception("declined with no offer");
    Ok(m.Apply(new GiveOrder(0, 0, Order.Ambush))); Ok(m.Apply(new EndCommand(0)));
    Eq(1, m.Decider); Eq(Order.None, m.Get(2).Order);
});
Test("Officer: no extra order after going Down, failing or panicking", () =>
{
    foreach (var (pins, order, dice) in new[] { (0, Order.Down, new int[0]), (3, Order.Ambush, new[] { 5, 5 }), (1, Order.Ambush, new[] { 6, 6, 1, 1, 1 }) })
    {
        var m = M(new FakeDice(dice), null, U(0, 0, 10, 10, 2, UnitKind.Officer), U(2, 0, 20, 10), U(1, 1, 170, 110));
        m.Get(0).Pins = pins;
        Ok(m.Apply(new GiveOrder(0, 0, order)));
        Eq<Unit?>(null, m.Commander, $"{order} with {pins} pins");
    }
});
Test("Objectives: capture alone, contest, keep after leaving, score each turn", () =>
{
    var f = new Battlefield { Objectives = { new("Flag", new(50, 50)) } };
    var m = M(new FakeDice(), f, U(0, 0, 50, 45), U(1, 1, 50, 70));
    void Turn(V a, V b)
    {
        // Moves both units without the dice, then plays the turn out on Ambush.
        m.Get(0).Pos = a; m.Get(1).Pos = b;
        while (m.Phase == Phase.ChooseOrder) Ok(m.Apply(new GiveOrder(m.Decider, m.Living(m.Decider).First(m.CanOrder).Id, Order.Ambush)));
        while (m.Phase == Phase.KeepOrders) Ok(m.Apply(new KeepOrders(m.Decider, Array.Empty<int>())));
    }
    Turn(new(50, 45), new(50, 70)); Eq<int?>(0, m.HolderOf(0), "captured"); Eq(1, m.Points(0));
    Turn(new(50, 45), new(50, 55)); Eq<int?>(0, m.HolderOf(0), "contested stays"); Eq(2, m.Points(0));
    Turn(new(10, 10), new(50, 70)); Eq<int?>(0, m.HolderOf(0), "kept after leaving"); Eq(3, m.Points(0));
    Turn(new(10, 10), new(50, 57)); Eq<int?>(1, m.HolderOf(0), "taken"); Eq(3, m.Points(0)); Eq(1, m.Points(1));
    Turn(new(10, 10), new(50, 57)); Turn(new(10, 10), new(50, 57));
    Eq(Phase.Over, m.Phase); Eq(3, m.Points(1), "the last turn scores too"); Eq<int?>(null, m.Winner);
});
Test("Destroyed units score, and wiping out the enemy wins outright", () =>
{
    var f = new Battlefield { Objectives = { new("Flag", new(100, 100)) } };
    var m = M(new FakeDice(4, 1, 4, 4) { Draws = new(new[] { 0, 0, 0 }) }, f, U(0, 0, 10, 10, 2), U(2, 0, 10, 40), U(1, 1, 30, 10, 2));
    Ok(m.Apply(new GiveOrder(0, 0, Order.Run, null, 1)));
    Eq(1, m.Points(0)); Eq(Phase.Over, m.Phase); Eq<int?>(0, m.Winner);
});
Test("Long range and small targets are each harder to hit", () =>
{
    var m = M(new FakeDice(), null, U(0, 0, 10, 10), U(1, 1, 55, 10), U(2, 1, 56, 20), U(3, 1, 40, 10, 3), U(4, 1, 60, 30, 3));
    ShotPreview P(int id) => m.Preview(m.Get(0), m.Get(id), false);
    Eq(4, P(1).HitOn, "exactly 45 m"); Eq("", P(1).Modifiers);
    Eq(5, P(2).HitOn, "beyond 45 m"); Eq(5, P(3).HitOn, "three men"); Eq(6, P(4).HitOn, "both");
    Eq("-1 long range, -1 small target", P(4).Modifiers);
    Eq(6, m.Preview(m.Get(0), m.Get(4), true).HitOn, "never worse than 6+");
});
Test("A machine gun cannot fire on an Advance, but its crew's pistols can", () =>
{
    Unit Team(float x) => new() { Id = 0, Owner = 0, Name = "MG", Kind = UnitKind.MachineGun, Pos = new(x, 10), Men = { Weapon.Mmg, Weapon.Pistol, Weapon.Pistol } };
    var far = M(new FakeDice { Draws = new(new[] { 0, 99 }) }, null, Team(10), U(1, 1, 60, 10));
    Eq(true, far.CanTarget(far.Get(0), far.Get(1)), "standing still");
    Ok(far.Apply(new GiveOrder(0, 0, Order.Advance, new(20, 10))));
    Eq(Phase.ChooseOrder, far.Phase, "no shot offered"); Eq(1, far.Decider);
    var near = M(new FakeDice(1, 1), null, Team(10), U(1, 1, 32, 10));
    Ok(near.Apply(new GiveOrder(0, 0, Order.Advance, new(20, 10))));
    Eq(Phase.ChooseShot, near.Phase); Eq(2, near.Preview(near.Get(0), near.Get(1), true).Shots, "pistols only");
    Ok(near.Apply(new Shoot(0, 1))); Ok(near.Apply(new React(1, false)));
});
Battlefield Village() => new() { Houses = { new(30, 5, 12, 10) }, Barriers = { new(new(68, 0), new(68, 20), Cover.Hard) } };
Test("Houses: entering costs extra, and the stairs cost more", () =>
{
    var m = M(new FakeDice(), Village(), U(0, 0, 20, 10), U(1, 1, 170, 110));
    // 10 m to the wall, then 5 to enter, then 5 for the stairs.
    if (m.Check(new GiveOrder(0, 0, Order.Advance, null, null, 0, 0)) is { } e) throw new Exception(e);
    if (m.Check(new GiveOrder(0, 0, Order.Advance, null, null, 0, 1)) == null) throw new Exception("upstairs should be too far");
    foreach (var (house, floor) in new[] { (5, 0), (-1, 0), (0, 2), (0, -1) })
        if (m.Check(new GiveOrder(0, 0, Order.Run, null, null, house, floor)) == null) throw new Exception($"accepted house {house} floor {floor}");
    Ok(m.Apply(new GiveOrder(0, 0, Order.Run, null, null, 0, 1)));
    var u = m.Get(0);
    Eq<int?>(0, u.House); Eq(1, u.Floor); Eq(new Vector2(36, 10), u.Pos);
});
Test("Houses: leaving is measured from the wall, and stairs work inside", () =>
{
    var a = U(0, 0, 36, 10); a.House = 0; a.Floor = 1;
    var m = M(new FakeDice(), Village(), a, U(1, 1, 170, 110));
    Eq(15f, MathF.Round(m.Plan(new GiveOrder(0, 0, Order.Advance, new(52, 10))).Cost), "10 m plus stairs");
    if (m.Check(new GiveOrder(0, 0, Order.Advance, null, null, 0, 1)) == null) throw new Exception("moved nowhere");
    Ok(m.Apply(new GiveOrder(0, 0, Order.Advance, null, null, 0, 0)));
    Eq(0, a.Floor); Eq<int?>(0, a.House);
});
Test("Houses: hard cover inside, high ground upstairs", () =>
{
    var a = U(0, 0, 36, 10); a.House = 0; a.Floor = 1;
    var m = M(new FakeDice(), Village(), a, U(1, 1, 70, 10), U(2, 1, 20, 10));
    Eq(true, m.CanTarget(a, m.Get(1))); Eq(true, m.CanTarget(m.Get(1), a), "seen at the window");
    Eq(false, m.Field.CanSee(new(20, 10), new(70, 10)), "still blocks others");
    Eq(4, m.Preview(m.Get(1), a, false).SaveOn, "inside");
    Eq(5, m.Preview(a, m.Get(1), false).SaveOn, "wall weakened from upstairs");
    a.Floor = 0;
    Eq(4, m.Preview(a, m.Get(1), false).SaveOn, "wall from the ground floor");
});
Test("Houses: one unit each", () =>
{
    var a = U(0, 0, 36, 10); a.House = 0;
    var m = M(new FakeDice(), Village(), a, U(2, 0, 20, 10), U(1, 1, 170, 110));
    if (m.Check(new GiveOrder(0, 2, Order.Run, null, null, 0)) == null) throw new Exception("shared a house");
});
Test("Houses: storming, defenders first unless Down, winner takes it", () =>
{
    foreach (bool down in new[] { false, true })
    {
        var d = U(1, 1, 36, 10, 2); d.House = 0; d.Floor = 1; if (down) d.Order = Order.Down;
        var m = M(new FakeDice(down ? new[] { 1, 1, 4, 4 } : new[] { 4, 4 }), Village(), U(0, 0, 20, 10, 2), U(3, 0, 10, 60), d, U(4, 1, 170, 110));
        Ok(m.Apply(new GiveOrder(0, 0, Order.Run, null, 1)));
        Eq(down, m.Get(0).Alive, "attacker"); Eq(!down, d.Alive, "defender");
        if (down) { Eq<int?>(0, m.Get(0).House); Eq(0, m.Get(0).Floor); }
    }
});
Test("Houses: an ambush catches a unit leaving", () =>
{
    var a = U(0, 0, 36, 10); a.House = 0;
    var amb = U(1, 1, 80, 10, 1); amb.Order = Order.Ambush;
    var m = M(new FakeDice(1), Village(), a, amb);
    Ok(m.Apply(new GiveOrder(0, 0, Order.Run, new(55, 10))));
    Eq(Phase.ReactAmbush, m.Phase); Eq<int?>(null, a.House);
    Ok(m.Apply(new React(1, true))); Eq(new Vector2(55, 10), a.Pos);
});
Unit Tube(int id, int owner, float x, float y) => new() { Id = id, Owner = owner, Name = "Mortar", Kind = UnitKind.Mortar, Pos = new(x, y), Men = { Weapon.Mortar, Weapon.Pistol, Weapon.Pistol } };
Unit Sharp(int id, int owner, float x, float y) => new() { Id = id, Owner = owner, Name = "Sniper", Kind = UnitKind.Sniper, Pos = new(x, y), Men = { Weapon.SniperRifle, Weapon.Pistol } };
Test("Mortar: fires over a house if a friend can see, but not up close", () =>
{
    var tube = Tube(0, 0, 10, 10); var friend = U(2, 0, 50, 40);
    var m = M(new FakeDice(), Village(), tube, friend, U(1, 1, 60, 10), U(3, 1, 10, 30));
    Eq(true, m.CanTarget(tube, m.Get(1)), "spotted"); Eq(5, m.Preview(tube, m.Get(1), false).HitOn);
    Eq(false, m.CanTarget(tube, m.Get(3)), "20 m is too close");
    friend.Pos = new(25, 10);
    Eq(false, m.CanTarget(tube, m.Get(1)), "nobody sees it");
    if (m.Check(new GiveOrder(0, 0, Order.Ambush)) == null) throw new Exception("mortar ambushed");
    tube.Pos = new(36, 10); tube.House = 0;
    Eq(false, m.CanTarget(tube, m.Get(1)), "inside a house");
});
Test("Mortar: ignores walls, hits harder in houses, two pins", () =>
{
    // Lands on 4, blast 3, three wounds; no save behind the wall.
    var m = M(new FakeDice(4, 3, 4, 4, 4), Village(), Tube(0, 0, 100, 10), U(1, 1, 66, 10, 8));
    Eq(Cover.None, m.Preview(m.Get(0), m.Get(1), false).Cover);
    Ok(m.Apply(new GiveOrder(0, 0, Order.Fire, null, 1))); Ok(m.Apply(new React(1, false)));
    Eq(5, m.Get(1).Men.Count); Eq(2, m.Get(1).Pins);
    // Blast 1 becomes 3 hits indoors: two wounds, one saved on 5+.
    var d = U(1, 1, 36, 10, 8); d.House = 0;
    var h = M(new FakeDice(4, 1, 4, 4, 1, 5, 1), Village(), Tube(0, 0, 100, 10), d);
    Ok(h.Apply(new GiveOrder(0, 0, Order.Fire, null, 1))); Ok(h.Apply(new React(1, false)));
    Eq(7, d.Men.Count);
});
Test("Mortar: a miss does nothing, and small teams take at most three hits", () =>
{
    var m = M(new FakeDice(3), null, Tube(0, 0, 10, 10), U(1, 1, 60, 10));
    Ok(m.Apply(new GiveOrder(0, 0, Order.Fire, null, 1))); Ok(m.Apply(new React(1, false)));
    Eq(0, m.Get(1).Pins);
    var s = M(new FakeDice(4, 6, 1, 1, 1), null, Tube(0, 0, 10, 10), U(1, 1, 60, 10, 3));
    Ok(s.Apply(new GiveOrder(0, 0, Order.Fire, null, 1))); Ok(s.Apply(new React(1, false)));
});
Test("Sniper: ignores range and size, weakens cover, takes the best soldier", () =>
{
    var d = U(1, 1, 66, 10, 2); d.Men.Add(Weapon.Lmg); d.Men.Add(Weapon.Rifle);
    var m = M(new FakeDice(3, 3, 4), Village(), Sharp(0, 0, 160, 10), d);
    var p = m.Preview(m.Get(0), d, false);
    Eq(3, p.HitOn); Eq(3, p.DamageOn); Eq(Cover.None, m.Field.CoverFrom(new(160, 10), new(60, 10)));
    d.Pos = new(66, 10); Eq(5, m.Preview(m.Get(0), d, false).SaveOn, "wall counts as a hedge");
    Ok(m.Apply(new GiveOrder(0, 0, Order.Fire, null, 1))); Ok(m.Apply(new React(1, false)));
    Eq(3, d.Men.Count); Eq(false, d.Men.Contains(Weapon.Lmg), "machine gunner gone");
});
Test("2000 random full matches finish, stay valid and replay exactly", () =>
{
    int[] wins = new int[3]; int extra = 0, flags = 0, entered = 0, stormed = 0, bombs = 0, sniped = 0, asked = 0, ambush = 0, assaults = 0;
    for (int seed = 0; seed < 2000; seed++)
    {
        var r = new Random(seed); var m = Match.New(seed); var played = new List<Command>();
        while (m.Phase != Phase.Over)
        {
            if (played.Count > 500) throw new Exception("stuck, seed " + seed);
            var c = RandomCommand(m, r);
            if (m.Phase == Phase.ReactDown) asked++;
            if (c is GiveOrder { House: not null }) entered++;
            if (c is GiveOrder { Order: Order.Run, TargetId: int at } && m.Get(at).House != null) stormed++;
            if (m.Commander != null && c is GiveOrder) extra++;
            if (m.Phase == Phase.ReactAmbush) ambush++;
            if (c is GiveOrder { Order: Order.Run, TargetId: not null }) assaults++;
            Ok(m.Apply(c)); played.Add(c);
            foreach (var u in m.Units.Where(u => u.Alive))
                if (!m.Field.Inside(u.Pos) || u.Pins < 0 || (u.House is int i ? u.Pos != m.Field.Houses[i].Centre || m.Units.Any(x => x != u && x.Alive && x.House == i) : m.Field.Houses.Any(h => h.Contains(u.Pos)))) throw new Exception("bad state, seed " + seed);
        }
        wins[m.Winner ?? 2]++;
        bombs += m.Log.Count(e => e.Kind == EventKind.Blast); sniped += m.Log.Count(e => e.Text.StartsWith("The sniper"));
        flags += Enumerable.Range(0, 3).Count(i => m.HolderOf(i) != null);
        var again = Match.New(seed);
        foreach (var c in played) Ok(again.Apply(c));
        if (!again.Log.SequenceEqual(m.Log)) throw new Exception("replay differs, seed " + seed);
    }
    Console.WriteLine($"      Allies {wins[0]}, Germans {wins[1]}, draws {wins[2]}; down prompts {asked}, ambush prompts {ambush}, assaults {assaults}, extra orders {extra}, flags held at the end {flags}, houses entered {entered}, stormed {stormed}, bombs {bombs}, sniper kills {sniped}");
    if (bombs == 0 || sniped == 0 || entered == 0 || stormed == 0 || flags == 0 || extra == 0 || asked == 0 || ambush == 0 || assaults == 0) throw new Exception("some rules were never exercised");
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
    if (m.Commander != null && r.Next(4) == 0) return new EndCommand(p);
    var mine = m.Living(p).Where(m.CanOrder).ToList();
    foreach (var u in mine)
        for (int h = 0; h < m.Field.Houses.Count; h++)
        {
            var go = new GiveOrder(p, u.Id, Order.Run, null, null, h, r.Next(2));
            if (r.Next(2) == 0 && m.Check(go) == null) return go;
        }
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
