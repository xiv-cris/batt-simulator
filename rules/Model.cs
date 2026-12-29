using System.Numerics;
namespace Hedgerow.Rules;

public enum Order { None, Fire, Advance, Run, Ambush, Rally, Down }
public enum Quality { Inexperienced, Regular, Veteran }
public enum UnitKind { Squad, MachineGun, Officer }
public enum Cover { None, Soft, Hard }
public enum Phase { ChooseOrder, ChooseShot, ReactDown, ReactAmbush, KeepOrders, Over }

/// <summary>Priority: casualties are taken from the lowest priority first.</summary>
public record Weapon(string Name, float Range, int Shots, int Pen, int Priority)
{
    public static readonly Weapon Pistol = new("Pistol", 15, 1, 0, 0);
    public static readonly Weapon Rifle = new("Rifle", 60, 1, 0, 1);
    public static readonly Weapon Smg = new("Submachine gun", 25, 2, 0, 2);
    public static readonly Weapon Lmg = new("Light machine gun", 80, 5, 0, 3);
    public static readonly Weapon Mmg = new("Medium machine gun", 90, 7, 0, 4);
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
    public float MaxRange => Men.Count == 0 ? 0 : Men.Max(w => w.Range);
}

public record Area(float X, float Y, float W, float H)
{
    public bool Contains(Vector2 p) => p.X >= X && p.X <= X + W && p.Y >= Y && p.Y <= Y + H;
}

/// <summary>A hedge (soft cover) or stone wall (hard cover).</summary>
public record Barrier(Vector2 A, Vector2 B, Cover Cover);

public class Battlefield
{
    public float Width { get; init; } = 180;
    public float Height { get; init; } = 120;
    public List<Area> Woods { get; init; } = new();
    public List<Area> Houses { get; init; } = new();
    public List<Area> Roads { get; init; } = new();
    public List<Barrier> Barriers { get; init; } = new();

    public bool Inside(Vector2 p) => p.X >= 0 && p.Y >= 0 && p.X <= Width && p.Y <= Height;
    public bool InWoods(Vector2 p) => Woods.Any(w => w.Contains(p));

    /// <summary>Length of the part of segment a-b that lies inside the area.</summary>
    public static float LengthInside(Vector2 a, Vector2 b, Area r)
    {
        float t0 = 0, t1 = 1;
        var d = b - a;
        if (!Clip(-d.X, a.X - r.X) || !Clip(d.X, r.X + r.W - a.X) ||
            !Clip(-d.Y, a.Y - r.Y) || !Clip(d.Y, r.Y + r.H - a.Y)) return 0;
        return (t1 - t0) * d.Length();

        bool Clip(float p, float q)
        {
            if (p == 0) return q >= 0;
            float t = q / p;
            if (p < 0) { if (t > t1) return false; t0 = MathF.Max(t0, t); }
            else { if (t < t0) return false; t1 = MathF.Min(t1, t); }
            return true;
        }
    }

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

    public bool HouseBlocks(Vector2 a, Vector2 b) => Houses.Any(h => LengthInside(a, b, h) > 0.01f);

    public bool CanSee(Vector2 a, Vector2 b) =>
        !HouseBlocks(a, b) && Woods.Sum(w => LengthInside(a, b, w)) <= Tuning.WoodsSight;

    /// <summary>Distance plus the extra effort of woods and barriers.</summary>
    public float MoveCost(Vector2 a, Vector2 b) =>
        Vector2.Distance(a, b) + Woods.Sum(w => LengthInside(a, b, w)) +
        Tuning.BarrierCost * Barriers.Count(x => Crosses(a, b, x.A, x.B));

    public Cover CoverFrom(Vector2 shooter, Vector2 target)
    {
        var best = InWoods(target) ? Cover.Soft : Cover.None;
        foreach (var b in Barriers)
            if (b.Cover > best && DistanceTo(target, b) <= Tuning.CoverReach && Crosses(shooter, target, b.A, b.B))
                best = b.Cover;
        return best;
    }
}

/// <summary>Every number worth adjusting while balancing. Distances are metres.</summary>
public static class Tuning
{
    public const int Turns = 6;
    public const float Advance = 15, Run = 30;
    public const float CloseRange = 15;
    public const float Contact = 5;
    public const float CoverReach = 6;
    public const float WoodsSight = 12;
    public const float BarrierCost = 5;
    public const float OfficerRadius = 20;
    public const int OfficerBonus = 2;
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
public record KeepOrders(int Player, IReadOnlyList<int> UnitIds) : Command(Player);

public enum EventKind { Info, Shot, Destroyed }
public record GameEvent(EventKind Kind, string Text, Vector2 From = default, Vector2 To = default);
