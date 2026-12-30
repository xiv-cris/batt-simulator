using System.Numerics;
namespace Hedgerow.Rules;

public static class Scenario
{
    /// <summary>Everything is mirrored through the centre, so neither side has better ground.</summary>
    public static (Battlefield, List<Unit>) Crossroads()
    {
        var f = new Battlefield();
        void Both(List<Area> list, Area a) { list.Add(a); list.Add(new(180 - a.X - a.W, 120 - a.Y - a.H, a.W, a.H)); }
        void Line(float x1, float y1, float x2, float y2, Cover c)
        {
            f.Barriers.Add(new(new(x1, y1), new(x2, y2), c));
            f.Barriers.Add(new(new(180 - x1, 120 - y1), new(180 - x2, 120 - y2), c));
        }
        f.Hills.Add(new(new(68, 92), 10, 25, 8));
        f.Hills.Add(new(new(112, 28), 10, 25, 8));
        f.Objectives.Add(new("Crossroads", new(90, 60)));
        f.Objectives.Add(new("West Hill", new(68, 92)));
        f.Objectives.Add(new("East Hill", new(112, 28)));
        f.Roads.Add(new(0, 57, 180, 6));
        f.Roads.Add(new(87, 0, 6, 120));
        Both(f.Woods, new(48, 8, 24, 24));
        Both(f.Houses, new(70, 43, 12, 10));
        Line(60, 69, 84, 69, Cover.Hard);
        Line(36, 40, 36, 55, Cover.Soft);
        Line(36, 65, 36, 82, Cover.Soft);
        Line(78, 12, 78, 36, Cover.Soft);
        Line(64, 92, 64, 114, Cover.Soft);

        var units = new List<Unit>();
        for (int p = 0; p < 2; p++)
        {
            Vector2 At(float x, float y) => p == 0 ? new(x, y) : new(180 - x, 120 - y);
            void Add(string name, UnitKind kind, Vector2 pos, params Weapon[] men) =>
                units.Add(new Unit { Id = units.Count, Owner = p, Name = name, Kind = kind, Pos = pos, Men = men.ToList() });
            Weapon[] squad = { Weapon.Rifle, Weapon.Rifle, Weapon.Rifle, Weapon.Rifle, Weapon.Rifle, Weapon.Rifle, Weapon.Smg, Weapon.Lmg };
            Add("1st Squad", UnitKind.Squad, At(18, 34), squad);
            Add("2nd Squad", UnitKind.Squad, At(18, 86), squad);
            Add("MG Team", UnitKind.MachineGun, At(24, 60), Weapon.Mmg, Weapon.Pistol, Weapon.Pistol);
            Add("Lieutenant", UnitKind.Officer, At(12, 60), Weapon.Smg, Weapon.Rifle);
            Add("Mortar Team", UnitKind.Mortar, At(10, 76), Weapon.Mortar, Weapon.Pistol, Weapon.Pistol);
            Add("Sniper Team", UnitKind.Sniper, At(26, 46), Weapon.SniperRifle, Weapon.Pistol);
        }
        return (f, units);
    }
}
