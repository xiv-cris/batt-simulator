using System.Numerics;
namespace Hedgerow.Rules;

public enum Order { None, Fire, Advance, Run, Ambush, Rally, Down }
public enum Quality { Inexperienced, Regular, Veteran }
public enum UnitKind { Squad, MachineGun, Officer }
public enum Cover { None, Soft, Hard }
public enum Phase { ChooseOrder, ChooseShot, ReactDown, ReactAmbush, KeepOrders, Over }

/// <summary>Priority: casualties are taken from the lowest priority first.
/// SetUp weapons cannot fire on an Advance.</summary>
public record Weapon(string Name, float Range, int Shots, int Pen, int Priority, bool SetUp = false)
{
    public static readonly Weapon Pistol = new("Pistol", 15, 1, 0, 0);
    public static readonly Weapon Rifle = new("Rifle", 60, 1, 0, 1);
    public static readonly Weapon Smg = new("Submachine gun", 25, 2, 0, 2);
    public static readonly Weapon Lmg = new("Light machine gun", 80, 5, 0, 3);
    public static readonly Weapon Mmg = new("Medium machine gun", 90, 7, 0, 4, SetUp: true);
}

public class Unit
{
    public int Id { get; init; }
    public int Owner { get; init; }
    public string Name { get; init; } = "";
    public UnitKind Kind { get; init; }
    public Quality Quality { get; init; } = Quality.Regular;
    /// <summary>One entry per living soldier.</summary>
    public List<Weapon> Men { get; init; } = new();
    public Vector2 Pos { get; set; }
    public Order Order { get; set; }
    public int Pins { get; set; }
    public bool Alive => Men.Count > 0;
    /// <summary>The weapons that can fire at this distance.</summary>
    public IEnumerable<Weapon> Firing(float distance, bool moved) => Men.Where(w => w.Range >= distance && !(moved && w.SetUp));
    /// <summary>Longest reach right now, which is shorter for a machine gun team that has advanced.</summary>
    public float MaxRange => Firing(0, Order == Order.Advance).Select(w => w.Range).DefaultIfEmpty(0).Max();
}

public record Area(float X, float Y, float W, float H)
{
    public bool Contains(Vector2 p) => p.X >= X && p.X <= X + W && p.Y >= Y && p.Y <= Y + H;
}

/// <summary>A hedge (soft cover) or stone wall (hard cover).</summary>
public record Barrier(Vector2 A, Vector2 B, Cover Cover);

/// <summary>A round hill: flat on top, with a smooth slope down to its outer radius.</summary>
public record Hill(Vector2 Centre, float TopRadius, float Radius, float Height);

/// <summary>Ground worth holding. A side takes it by being the only one there at the end of a turn.</summary>
public record Objective(string Name, Vector2 Pos);

public class Battlefield
{
    public float Width { get; init; } = 180;
    public float Height { get; init; } = 120;
    public List<Objective> Objectives { get; init; } = new();
    public List<Hill> Hills { get; init; } = new();
    public List<Area> Woods { get; init; } = new();
    public List<Area> Houses { get; init; } = new();
    public List<Area> Roads { get; init; } = new();
    public List<Barrier> Barriers { get; init; } = new();

    public bool Inside(Vector2 p) => p.X >= 0 && p.Y >= 0 && p.X <= Width && p.Y <= Height;
    public bool InWoods(Vector2 p) => Woods.Any(w => w.Contains(p));

    /// <summary>Ground height in metres.</summary>
    public float GroundAt(Vector2 p)
    {
        float best = 0;
        foreach (var h in Hills)
        {
            float t = Math.Clamp((h.Radius - Vector2.Distance(p, h.Centre)) / (h.Radius - h.TopRadius), 0, 1);
            best = MathF.Max(best, h.Height * t * t * (3 - 2 * t));
        }
        return best;
    }

    /// <summary>The part of segment a-b inside the area, as fractions of the segment.</summary>
    private static (float From, float To)? Span(Vector2 a, Vector2 b, Area r)
    {
        float t0 = 0, t1 = 1;
        var d = b - a;
        if (!Clip(-d.X, a.X - r.X) || !Clip(d.X, r.X + r.W - a.X) ||
            !Clip(-d.Y, a.Y - r.Y) || !Clip(d.Y, r.Y + r.H - a.Y)) return null;
        return (t0, t1);

        bool Clip(float p, float q)
        {
            if (p == 0) return q >= 0;
            float t = q / p;
            if (p < 0) { if (t > t1) return false; t0 = MathF.Max(t0, t); }
            else { if (t < t0) return false; t1 = MathF.Min(t1, t); }
            return true;
        }
    }

    /// <summary>Length of the part of segment a-b that lies inside the area.</summary>
    public static float LengthInside(Vector2 a, Vector2 b, Area r) =>
        Span(a, b, r) is var (t0, t1) ? (t1 - t0) * Vector2.Distance(a, b) : 0;

    public static bool Crosses(Vector2 a, Vector2 b, Vector2 c, Vector2 d)
    {
        static float Side(Vector2 p, Vector2 q, Vector2 r) => (q.X - p.X) * (r.Y - p.Y) - (q.Y - p.Y) * (r.X - p.X);
        return Side(a, b, c) * Side(a, b, d) <= 0 && Side(c, d, a) * Side(c, d, b) < 0;
    }

    public static float DistanceTo(Vector2 p, Barrier b)
    {
        var d = b.B - b.A;
        float t = Math.Clamp(Vector2.Dot(p - b.A, d) / d.LengthSquared(), 0, 1);
        return Vector2.Distance(p, b.A + d * t);
    }

    /// <summary>Houses always block movement, whatever the height.</summary>
    public bool HouseBlocks(Vector2 a, Vector2 b) => Houses.Any(h => h.Contains(b) || LengthInside(a, b, h) > 0);

    /// <summary>The height of a house's roof ridge.</summary>
    public float RoofOf(Area house) =>
        GroundAt(new(house.X + house.W / 2, house.Y + house.H / 2)) + Tuning.HouseHeight;

    /// <summary>Follows a straight line between the two units' eyes and checks what it passes through.</summary>
    public bool CanSee(Vector2 a, Vector2 b)
    {
        float za = GroundAt(a) + Tuning.EyeHeight, zb = GroundAt(b) + Tuning.EyeHeight;
        foreach (var h in Houses)
            if (Span(a, b, h) is var (t0, t1) && (t1 - t0) * Vector2.Distance(a, b) > 0.01f &&
                MathF.Min(za + (zb - za) * t0, za + (zb - za) * t1) < RoofOf(h)) return false;
        int steps = Math.Max(1, (int)MathF.Ceiling(Vector2.Distance(a, b)));
        float step = Vector2.Distance(a, b) / steps, trees = 0;
        for (int i = 0; i < steps; i++)
        {
            float t = (i + 0.5f) / steps, z = za + (zb - za) * t;
            var p = Vector2.Lerp(a, b, t);
            float ground = GroundAt(p);
            if (z < ground) return false;
            if (z < ground + Tuning.TreeHeight && InWoods(p)) trees += step;
        }
        return trees <= Tuning.WoodsSight + 0.01f;
    }

    /// <summary>Total metres climbed on the way. Going downhill is free.</summary>
    public float Climb(Vector2 a, Vector2 b)
    {
        if (Hills.Count == 0) return 0;
        int steps = Math.Max(1, (int)MathF.Ceiling(Vector2.Distance(a, b)));
        float total = 0, last = GroundAt(a);
        for (int i = 1; i <= steps; i++)
        {
            float next = GroundAt(Vector2.Lerp(a, b, i / (float)steps));
            total += MathF.Max(0, next - last);
            last = next;
        }
        return total;
    }

    /// <summary>The extra effort of woods and barriers on the way.</summary>
    public float ObstacleCost(Vector2 a, Vector2 b) =>
        Woods.Sum(w => LengthInside(a, b, w)) + Tuning.BarrierCost * Barriers.Count(x => Crosses(a, b, x.A, x.B));

    public float MoveCost(Vector2 a, Vector2 b) =>
        Vector2.Distance(a, b) + ObstacleCost(a, b) + Tuning.ClimbCost * Climb(a, b);

    public bool HighGround(Vector2 shooter, Vector2 target) =>
        GroundAt(shooter) - GroundAt(target) >= Tuning.HighGround;

    public Cover CoverFrom(Vector2 shooter, Vector2 target)
    {
        var best = InWoods(target) ? Cover.Soft : Cover.None;
        bool above = HighGround(shooter, target);
        foreach (var b in Barriers)
        {
            // Firing down over a wall or hedge makes it one step less useful.
            var cover = above ? b.Cover - 1 : b.Cover;
            if (cover > best && DistanceTo(target, b) <= Tuning.CoverReach && Crosses(shooter, target, b.A, b.B))
                best = cover;
        }
        return best;
    }
}

/// <summary>Every number worth adjusting while balancing. Distances are metres.</summary>
public static class Tuning
{
    public const int Turns = 6;
    public const float Advance = 15, Run = 30;
    public const float CloseRange = 15;
    /// <summary>Beyond this distance every shot is harder.</summary>
    public const float LongRange = 45;
    /// <summary>Units with this many soldiers or fewer are harder to hit.</summary>
    public const int SmallTarget = 3;
    public const float Contact = 5;
    public const float CoverReach = 6;
    public const float WoodsSight = 12;
    public const float BarrierCost = 5;
    public const float EyeHeight = 1.5f, HouseHeight = 7, TreeHeight = 9;
    public const float ClimbCost = 1;
    /// <summary>How much higher a shooter must be to weaken wall and hedge cover.</summary>
    public const float HighGround = 4;
    /// <summary>How much higher a defender must be to strike first.</summary>
    public const float UphillAssault = 3;
    public const float ObjectiveRadius = 8;
    /// <summary>Points per objective at the end of each turn, and per enemy unit destroyed.</summary>
    public const int HoldPoints = 1, KillPoints = 1;
    public const float OfficerRadius = 20;
    public const int OfficerBonus = 2;
    /// <summary>How many nearby units an officer may order straight after acting.</summary>
    public const int ExtraOrders = 1;
    public static int Morale(Quality q) => 8 + (int)q;
    public static int DamageOn(Quality q) => 3 + (int)q;
}

public interface IDice { int D6(); int Draw(int count); }

public class SeededDice : IDice
{
    private readonly Random _r;
    public SeededDice(int seed) => _r = new Random(seed);
    public int D6() => _r.Next(1, 7);
    public int Draw(int count) => _r.Next(count);
}

public abstract record Command(int Player);
public record GiveOrder(int Player, int UnitId, Order Order, Vector2? Destination = null, int? TargetId = null) : Command(Player);
/// <summary>The shot after an Advance. No target means hold fire.</summary>
public record Shoot(int Player, int? TargetId) : Command(Player);
public record React(int Player, bool Yes) : Command(Player);
/// <summary>Declines the officer's remaining extra orders.</summary>
public record EndCommand(int Player) : Command(Player);
public record KeepOrders(int Player, IReadOnlyList<int> UnitIds) : Command(Player);

public enum EventKind { Info, Shot, Destroyed }
public record GameEvent(EventKind Kind, string Text, Vector2 From = default, Vector2 To = default);
