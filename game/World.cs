using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using Hedgerow.Rules;
using V = System.Numerics.Vector2;
namespace Hedgerow;

/// <summary>The 3D table: ground, scenery and soldiers. One Godot unit is one metre.</summary>
public partial class World : Node3D
{
    private static readonly Color[] Uniform = { new("5f7a45"), new("5d6670") };
    private Battlefield _field = null!;
    private readonly List<StandardMaterial3D> _flags = new();
    private Image _paint = null!;
    private ImageTexture _ground = null!;
    private readonly Dictionary<int, Node3D> _squads = new();
    private readonly Dictionary<int, V> _at = new();
    private readonly Dictionary<int, float> _lift = new();
    private readonly List<(StandardMaterial3D Walls, Node3D Roof)> _houses = new();

    public Vector3 On(V p, float above = 0) => new(p.X, _field.GroundAt(p) + above, p.Y);
    /// <summary>Where the unit is drawn, which trails its true position while it walks.</summary>
    public V Shown(Unit u) => _at[u.Id];
    /// <summary>A point above the unit as drawn, counting the floor it stands on.</summary>
    public Vector3 Over(Unit u, float above) => On(_at[u.Id], above + _lift[u.Id]);

    public void Build(Match m)
    {
        foreach (var c in GetChildren()) { RemoveChild(c); c.QueueFree(); }
        _squads.Clear(); _at.Clear(); _lift.Clear(); _flags.Clear(); _houses.Clear();
        _field = m.Field;
        AddChild(new DirectionalLight3D { RotationDegrees = new(-48, -35, 0), ShadowEnabled = true, LightEnergy = 0.7f, DirectionalShadowMaxDistance = 400 });
        AddChild(new WorldEnvironment
        {
            Environment = new Godot.Environment
            {
                BackgroundMode = Godot.Environment.BGMode.Color, BackgroundColor = new("23291f"),
                AmbientLightSource = Godot.Environment.AmbientSource.Color, AmbientLightColor = Colors.White, AmbientLightEnergy = 0.3f
            }
        });
        BuildGround();
        foreach (var h in _field.Houses) BuildHouse(h);
        foreach (var w in _field.Woods) BuildWoods(w);
        foreach (var b in _field.Barriers) BuildBarrier(b);
        foreach (var o in _field.Objectives)
        {
            var cloth = Mat("e8e4d8");
            _flags.Add(cloth);
            Add(new CylinderMesh { TopRadius = 0.2f, BottomRadius = 0.2f, Height = 10 }, Mat("4a3a28"), On(o.Pos, 5));
            Add(new BoxMesh { Size = new(4.5f, 2.8f, 0.2f) }, cloth, On(o.Pos, 8.5f) + new Vector3(2.3f, 0, 0));
        }
        foreach (var u in m.Units) { _at[u.Id] = u.Pos; _lift[u.Id] = 0; }
    }

    private static StandardMaterial3D Mat(string color) => new() { AlbedoColor = new(color), Roughness = 1 };

    private void Add(Mesh mesh, Material mat, Vector3 at, float yaw = 0, float tilt = 0) =>
        AddChild(new MeshInstance3D { Mesh = mesh, MaterialOverride = mat, Position = at, Rotation = new(0, yaw, tilt) });

    private void BuildGround()
    {
        int w = (int)_field.Width, h = (int)_field.Height;
        var st = new SurfaceTool();
        st.Begin(Mesh.PrimitiveType.Triangles);
        for (int y = 0; y <= h; y++)
            for (int x = 0; x <= w; x++)
            {
                float G(float dx, float dy) => _field.GroundAt(new(x + dx, y + dy));
                st.SetNormal(new Vector3(G(-1, 0) - G(1, 0), 2, G(0, -1) - G(0, 1)).Normalized());
                st.SetUV(new(x / (float)w, y / (float)h));
                st.AddVertex(new(x, G(0, 0), y));
            }
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                int i = y * (w + 1) + x;
                foreach (int k in new[] { i, i + 1, i + w + 1, i + 1, i + w + 2, i + w + 1 }) st.AddIndex(k);
            }
        _paint = Image.CreateEmpty(w * 2, h * 2, false, Image.Format.Rgb8);
        _ground = ImageTexture.CreateFromImage(_paint);
        var mat = new StandardMaterial3D { AlbedoTexture = _ground, Roughness = 1, CullMode = BaseMaterial3D.CullModeEnum.Disabled };
        Add(st.Commit(), mat, Vector3.Zero);
        Add(new BoxMesh { Size = new(w + 4, 4, h + 4) }, Mat("4a3a28"), new(w / 2f, -2.1f, h / 2f));
        Paint(null, null);
    }

    /// <summary>Colours the ground. With a viewer, ground it cannot see or reach with fire is darkened.</summary>
    public void Paint(Match? m, Unit? viewer)
    {
        const int cell = 2;
        int w = (int)_field.Width, h = (int)_field.Height;
        bool[,]? seen = null;
        if (m != null && viewer != null)
        {
            seen = new bool[w / cell, h / cell];
            for (int y = 0; y < h / cell; y++)
                for (int x = 0; x < w / cell; x++)
                {
                    var p = new V((x + 0.5f) * cell, (y + 0.5f) * cell);
                    seen[x, y] = m.CanReach(viewer, new Spot(p));
                }
        }
        Color grass = new("829656"), top = new("b3b36c"), road = new("b8a47c"), wood = new("56703d");
        for (int y = 0; y < h * 2; y++)
            for (int x = 0; x < w * 2; x++)
            {
                var p = new V((x + 0.5f) / 2, (y + 0.5f) / 2);
                float g = _field.GroundAt(p);
                var c = _field.Roads.Any(r => r.Contains(p)) ? road : _field.InWoods(p) ? wood : grass.Lerp(top, g / 10);
                // Contour lines every 2 m make height readable from above.
                if ((int)(g / 2) != (int)(_field.GroundAt(p + new V(0.5f, 0)) / 2) || (int)(g / 2) != (int)(_field.GroundAt(p + new V(0, 0.5f)) / 2)) c = c.Darkened(0.3f);
                if (seen != null && !seen[x / 2 / cell, y / 2 / cell]) c = c.Darkened(0.5f);
                _paint.SetPixel(x, y, c);
            }
        _ground.Update(_paint);
    }

    private void BuildHouse(Area a)
    {
        const float roof = 2.5f;
        float ridge = _field.RoofOf(a), wall = Tuning.HouseHeight - roof, ground = ridge - Tuning.HouseHeight;
        var centre = new Vector3(a.X + a.W / 2, 0, a.Y + a.H / 2);
        var walls = Mat("c9b48f");
        Add(new BoxMesh { Size = new(a.W, wall + 2, a.H) }, walls, centre with { Y = ground + wall / 2 - 1 });
        // Two rows of windows, so the two floors can be told apart.
        for (int floor = 0; floor < 2; floor++)
            for (float x = -0.3f; x < 0.4f; x += 0.3f)
                Add(new BoxMesh { Size = new(1.6f, 1.4f, a.H + 0.2f) }, Mat("3a3f45"), centre + new Vector3(a.W * x, ground + 1.8f + floor * (Tuning.FloorHeight - 0.6f), 0));
        var top = new MeshInstance3D
        {
            Mesh = new PrismMesh { Size = new(a.H + 1, roof, a.W + 1) }, MaterialOverride = Mat("94503c"),
            Position = centre with { Y = ridge - roof / 2 }, Rotation = new(0, MathF.PI / 2, 0)
        };
        AddChild(top);
        _houses.Add((walls, top));
    }

    /// <summary>The house a camera ray meets before it meets the ground, if any.</summary>
    public int? HouseHit(Vector3 from, Vector3 dir)
    {
        (int House, float Dist)? best = null;
        for (int i = 0; i < _field.Houses.Count; i++)
        {
            var a = _field.Houses[i];
            float ground = _field.GroundAt(a.Centre);
            // Slab test: the ray is inside the box between the last entry and the first exit.
            Vector3 lo = new(a.X, ground, a.Y), hi = lo + new Vector3(a.W, Tuning.HouseHeight - 1, a.H);
            float near = 0, far = 1000;
            for (int k = 0; k < 3; k++)
            {
                float d0 = (lo[k] - from[k]) / dir[k], d1 = (hi[k] - from[k]) / dir[k];
                near = MathF.Max(near, MathF.Min(d0, d1));
                far = MathF.Min(far, MathF.Max(d0, d1));
            }
            if (near <= far && (best == null || near < best.Value.Dist)) best = (i, near);
        }
        if (best == null) return null;
        return Hit(from, dir) is V p && from.DistanceTo(On(p)) < best.Value.Dist ? null : best.Value.House;
    }

    private void BuildWoods(Area a)
    {
        var trunk = new CylinderMesh { TopRadius = 0.3f, BottomRadius = 0.4f, Height = 3 };
        var crown = new CylinderMesh { TopRadius = 0, BottomRadius = 2.2f, Height = 7, RadialSegments = 10 };
        Material bark = Mat("5a432c"), leaf = Mat("3f6135"), leaf2 = Mat("4c7040");
        int n = 0;
        for (float x = 3; x < a.W; x += 6)
            for (float y = 3; y < a.H; y += 6)
            {
                // A fixed scatter, so the woods look natural but never change.
                var p = new V(a.X + x + MathF.Sin(++n * 2.4f), a.Y + y + MathF.Cos(n * 1.7f));
                Add(trunk, bark, On(p, 1.5f));
                Add(crown, n % 2 == 0 ? leaf : leaf2, On(p, Tuning.TreeHeight - 3.5f));
            }
    }

    private void BuildBarrier(Barrier b)
    {
        bool wall = b.Cover == Cover.Hard;
        var d = b.B - b.A;
        int n = (int)MathF.Ceiling(d.Length() / 1.5f);
        var mesh = new BoxMesh { Size = new(d.Length() / n + 0.15f, wall ? 2.2f : 2.6f, wall ? 0.9f : 1.6f) };
        var mat = Mat(wall ? "c9c6ba" : "2f5230");
        for (int i = 0; i < n; i++)
        {
            float rise = _field.GroundAt(b.A + d * ((i + 1f) / n)) - _field.GroundAt(b.A + d * (i / (float)n));
            Add(mesh, mat, On(b.A + d * ((i + 0.5f) / n), 0.8f), -MathF.Atan2(d.Y, d.X), MathF.Atan2(rise, d.Length() / n));
        }
    }

    public void Animate(Match m, float delta)
    {
        for (int i = 0; i < _houses.Count; i++)
        {
            // An occupied house loses its roof and turns see-through, so the soldiers inside can be seen.
            bool used = m.Units.Any(u => u.Alive && u.House == i);
            _houses[i].Roof.Visible = !used;
            _houses[i].Walls.Transparency = used ? BaseMaterial3D.TransparencyEnum.Alpha : BaseMaterial3D.TransparencyEnum.Disabled;
            _houses[i].Walls.AlbedoColor = new Color("c9b48f") with { A = used ? 0.35f : 1 };
        }
        for (int i = 0; i < _flags.Count; i++)
            _flags[i].AlbedoColor = m.HolderOf(i) is int side ? Main.FlagColor[side] : new Color("e8e4d8");
        foreach (var u in m.Units)
        {
            _at[u.Id] = V.Lerp(_at[u.Id], u.Pos, 1 - MathF.Exp(-6 * delta));
            _lift[u.Id] = Mathf.Lerp(_lift[u.Id], u.House != null ? u.Floor * Tuning.FloorHeight : 0, 1 - MathF.Exp(-6 * delta));
            if (!_squads.TryGetValue(u.Id, out var squad) || squad.GetChildCount() != u.Men.Count)
            {
                squad?.QueueFree();
                AddChild(squad = _squads[u.Id] = new Node3D());
                for (int i = 0; i < u.Men.Count; i++)
                {
                    var man = new Node3D();
                    // Figures are bigger than life, like tabletop miniatures, so they can be seen.
                    man.AddChild(new MeshInstance3D { Mesh = new CapsuleMesh { Radius = 0.5f, Height = 2.4f }, MaterialOverride = Mat(Uniform[u.Owner].ToHtml(false)), Position = new(0, 1.2f, 0) });
                    man.AddChild(new MeshInstance3D { Mesh = new SphereMesh { Radius = 0.5f, Height = 0.8f }, MaterialOverride = Mat(u.Owner == 0 ? "3d5030" : "383e46"), Position = new(0, 2.5f, 0) });
                    if (i == 0 && u.Kind == UnitKind.Mortar)
                        man.AddChild(new MeshInstance3D { Mesh = new CylinderMesh { TopRadius = 0.35f, BottomRadius = 0.35f, Height = 3 }, MaterialOverride = Mat("2c2f2c"), Position = new(1.1f, 1.3f, 0), Rotation = new(0, 0, -0.5f) });
                    squad.AddChild(man);
                }
            }
            for (int i = 0; i < squad.GetChildCount(); i++)
            {
                var man = (Node3D)squad.GetChild(i);
                float r = i == 0 ? 0 : 2.3f, turn = i * MathF.Tau / Math.Max(1, squad.GetChildCount() - 1);
                man.Position = On(_at[u.Id] + r * new V(MathF.Cos(turn), MathF.Sin(turn)), _lift[u.Id]);
                man.Rotation = u.Order == Order.Down ? new(0, turn, MathF.PI / 2) : Vector3.Zero;
                if (u.Order == Order.Down) man.Position += new Vector3(0, 0.5f, 0);
            }
        }
    }

    /// <summary>The ground point a camera ray lands on, or null if it misses the table.</summary>
    public V? Hit(Vector3 from, Vector3 dir)
    {
        bool Under(float t) { var q = from + dir * t; return q.Y <= _field.GroundAt(new(q.X, q.Z)); }
        for (float t = 0; t < 700; t += 1)
        {
            if (!Under(t)) continue;
            float lo = Math.Max(0, t - 1), hi = t;
            for (int i = 0; i < 14; i++) { float mid = (lo + hi) / 2; if (Under(mid)) hi = mid; else lo = mid; }
            var p = from + dir * hi;
            var f = new V(p.X, p.Z);
            return _field.Inside(f) ? f : null;
        }
        return null;
    }
}
