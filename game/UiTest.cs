using System;
using System.Linq;
using System.Threading.Tasks;
using Godot;
using Hedgerow.Rules;
using V = System.Numerics.Vector2;
namespace Hedgerow;

/// <summary>Debug builds only: plays a battle with real mouse events. Run with: -- --uitest FOLDER</summary>
public partial class UiTest : Node
{
    public Main Game = null!;
    public string Dir = "";
    private int _shots;

    public override async void _Ready()
    {
        try { await Play(); GetTree().Quit(0); }
        catch (Exception e) { GD.PrintErr("UITEST FAILED " + e); GetTree().Quit(1); }
    }

    private async Task Frames(int n) { for (int i = 0; i < n; i++) await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame); }

    private async Task Click(Vector2 at)
    {
        var p = GetViewport().GetFinalTransform() * at;
        Input.ParseInputEvent(new InputEventMouseMotion { Position = p, GlobalPosition = p });
        await Frames(2);
        foreach (bool down in new[] { true, false })
        {
            Input.ParseInputEvent(new InputEventMouseButton { Position = p, GlobalPosition = p, ButtonIndex = MouseButton.Left, Pressed = down });
            await Frames(2);
        }
    }

    private Task Press(string start)
    {
        var b = Game.VisibleButtons.First(x => ((Button)x).Text.StartsWith(start));
        return Click(b.GetGlobalRect().GetCenter());
    }

    private async Task Snap(string name)
    {
        await Frames(40);
        await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
        GetViewport().GetTexture().GetImage().SavePng($"{Dir}/{++_shots:00}_{name}.png");
    }

    private async Task Hover(Vector2 at)
    {
        var p = GetViewport().GetFinalTransform() * at;
        Input.ParseInputEvent(new InputEventMouseMotion { Position = p, GlobalPosition = p });
        await Frames(2);
    }

    private readonly System.Collections.Generic.HashSet<string> _seen = new();
    private async Task SnapOnce(string name) { if (_seen.Add(name)) await Snap(name); }

    private async Task Settle()
    {
        // Units glide to their new place; wait so clicks land on them.
        for (int i = 0; i < 20000 && Game.Gliding; i++) await Frames(1);
        await Frames(3);
    }

    private async Task Tap(Key key, float seconds)
    {
        foreach (bool down in new[] { true, false })
        {
            Input.ParseInputEvent(new InputEventKey { Keycode = key, PhysicalKeycode = key, Pressed = down });
            await ToSignal(GetTree().CreateTimer(seconds), SceneTreeTimer.SignalName.Timeout);
        }
    }

    private async Task Play()
    {
        await Frames(10);
        var r = new Random(3);
        var done = new System.Collections.Generic.HashSet<string>();
        for (int battle = 0; battle < 4; battle++)
        {
            Game.NewGame(7 + battle);
            await SnapOnce("start");
            if (battle == 0)
            {
                await Tap(Key.E, 0.4f); await Tap(Key.W, 0.2f); await Snap("rotated");
                await Tap(Key.T, 0.05f); await Snap("above");
                await Tap(Key.Home, 0.05f);
            }
            // Only animations run faster; clicks and rules are unaffected.
            Engine.TimeScale = 6;
            for (int step = 0; Game.Match.Phase != Phase.Over; step++)
            {
                if (step > 600) throw new Exception("battle did not finish");
                await Settle();
                var m = Game.Match;
                if (Enumerable.Range(0, m.Field.Objectives.Count).Any(i => m.HolderOf(i) != null)) { done.Add("Capture"); await SnapOnce("captured"); }
                int before = m.Log.Count;
                var phase = m.Phase;
                if (phase is Phase.ReactDown or Phase.ReactAmbush)
                {
                    await SnapOnce(phase.ToString()); done.Add(phase.ToString());
                    await Press(phase == Phase.ReactDown ? (r.Next(2) == 0 ? "Go Down" : "Stay up") : "Fire");
                    continue;
                }
                if (phase == Phase.KeepOrders)
                {
                    var box = Game.VisibleButtons.OfType<CheckBox>().First();
                    var kept = m.Keepable(m.Decider).First();
                    int turn = m.Turn;
                    await Click(box.GetGlobalRect().Position + new Vector2(12, box.Size.Y / 2));
                    if (!box.ButtonPressed) throw new Exception("test click missed the tick box (was the window touched?)");
                    await SnapOnce("keep");
                    await Press("Continue");
                    if (m.Turn > turn && kept.Order == Order.None) throw new Exception($"a kept order was lost: {m.Label(kept)}, turn {turn} to {m.Turn}\n" + string.Join("\n", m.Log.TakeLast(8).Select(e => e.Text)));
                    done.Add("Keep");
                    continue;
                }
                if (phase == Phase.ChooseShot)
                    await Click(Game.CounterOf(m.Living(1 - m.Decider).First(e => m.CanTarget(m.Active!, e))));
                else await GiveOne(m, r, done);
                if (m.Log.Count == before && m.Phase == phase) await Snap("stuck");
                if (m.Log.Count == before && m.Phase == phase) throw new Exception($"click had no effect at step {step} in {phase}: {Game.Describe}");
            }
            await SnapOnce("over");
            await Press("New battle");
            if (Game.Match.Turn != 1 || Game.Match.Phase != Phase.ChooseOrder) throw new Exception("new battle did not start");
        }
        GD.Print("Used by mouse: " + string.Join(", ", done.Order()));
        foreach (var need in new[] { "Fire", "Advance", "Run", "Ambush", "Rally", "Down", "Assault", "Keep", "ReactDown", "ReactAmbush", "Extra", "Declined", "Capture", "Enter", "Stairs", "Leave", "Mortar", "Sniper" })
            if (!done.Contains(need)) throw new Exception("never used: " + need);
        GD.Print("UITEST PASSED");
    }

    private async Task GiveOne(Match m, Random r, System.Collections.Generic.HashSet<string> done)
    {
        int p = m.Decider;
        if (m.Commander != null)
        {
            await SnapOnce("extra");
            if (done.Contains("Extra") && r.Next(4) == 0) { await Press("No extra order"); done.Add("Declined"); return; }
            done.Add("Extra");
        }
        var mine = m.Living(p).Where(m.CanOrder).ToList();
        var foes = m.Living(1 - p).ToList();
        var pair = (from a in mine from b in foes where m.Check(new GiveOrder(p, a.Id, Order.Run, null, b.Id)) == null select (a, b)).FirstOrDefault();
        var indoors = done.Contains("Stairs") && done.Contains("Leave") ? null : mine.FirstOrDefault(x => x.House != null && x.Pins == 0);
        var u = pair.a ?? indoors ?? mine[r.Next(mine.Count)];
        await Click(Game.CounterOf(u));
        if (pair.a != null)
        {
            await Press("Run"); await Hover(Game.CounterOf(pair.b)); await SnapOnce("assault");
            await Click(Game.CounterOf(pair.b)); done.Add("Assault");
            return;
        }
        if (u.Pins > 1 || (u.Pins > 0 && !done.Contains("Rally"))) { await Press("Rally"); done.Add("Rally"); return; }
        int roll = r.Next(10);
        if (roll == 0) { await Press("Down"); done.Add("Down"); return; }
        if (roll == 1 && u.Kind != UnitKind.Mortar) { await Press("Ambush"); done.Add("Ambush"); return; }
        var target = foes.FirstOrDefault(e => m.CanTarget(u, e));
        if (target != null && roll < 6 && (u != indoors || !done.Contains("Mortar")))
        {
            await Press("Fire"); await Hover(Game.CounterOf(target)); await SnapOnce("aim"); if (u.Kind is UnitKind.Mortar or UnitKind.Sniper) { await SnapOnce("aim_" + u.Kind); done.Add(u.Kind.ToString()); } if (u.House != null) await SnapOnce("aim_from_house");
            await Click(Game.CounterOf(target)); done.Add("Fire"); if (u.Kind == UnitKind.Mortar && m.Phase == Phase.ReactDown) await Press("Stay up"); if (u.Kind == UnitKind.Mortar) await SnapOnce("bomb");
            return;
        }
        bool goOut = u == indoors && done.Contains("Stairs");
        // Go into a house, or use the stairs of the one it is in.
        for (int h = 0; h < m.Field.Houses.Count && !goOut; h++)
        {
            var go = new GiveOrder(p, u.Id, Order.Run, null, null, h, u.House == h ? 1 - u.Floor : r.Next(2));
            var at = Game.RoofOnScreen(h);
            if (u.House == h && done.Contains("Stairs") && r.Next(2) == 0) continue;
            if (m.Check(go) != null || Game.HouseUnder(at) != h || (Game.UnitAt(at) is { } there && there != u)) continue;
            bool stairs = u.House == h;
            await Press("Run");
            if (!Game.VisibleButtons.Any(b => ((Button)b).Text.StartsWith(go.Floor > 0 ? "Houses: go up" : "Houses: ground"))) await Press("Houses:");
            await Hover(at); await SnapOnce("enter");
            await Click(at);
            // An ambush may stop it at the door first.
            if (m.Phase != Phase.ReactAmbush && u.Order == Order.Run && u.Alive && (u.House != h || u.Floor != go.Floor))
                throw new Exception($"did not enter house {h} floor {go.Floor}: {m.Phase}, house {u.House}, floor {u.Floor}\n" + string.Join("\n", m.Log.TakeLast(6).Select(e => e.Text)));
            done.Add(stairs ? "Stairs" : "Enter");
            return;
        }
        bool leaving = u.House != null;
        var order = r.Next(2) == 0 ? Order.Run : Order.Advance;
        float reach = order == Order.Run ? 29 : 14; // shortened below if the goal is nearer
        if (r.Next(3) == 0) foes = foes.Where(e => e.House != null).DefaultIfEmpty(foes[0]).ToList();
        var foe = foes.OrderBy(e => V.Distance(e.Pos, u.Pos)).First();
        // Half the time head for the nearest flag this side does not hold.
        var flag = Enumerable.Range(0, m.Field.Objectives.Count).Where(i => m.HolderOf(i) != p).Select(i => m.Field.Objectives[i].Pos)
            .OrderBy(o => V.Distance(o, u.Pos)).Cast<V?>().FirstOrDefault();
        var goal = flag is V f && V.Distance(f, u.Pos) > 5 && r.Next(4) != 0 ? f : foe.Pos;
        for (int i = 0; i < 80; i++)
        {
            float a = MathF.Atan2(goal.Y - u.Pos.Y, goal.X - u.Pos.X) + (float)(r.NextDouble() - 0.5) * i / 15f;
            var to = u.Pos + MathF.Min(reach, V.Distance(goal, u.Pos)) * (1 - i / 100f) * new V(MathF.Cos(a), MathF.Sin(a));
            if (m.Check(new GiveOrder(p, u.Id, order, to)) != null || m.Field.Houses.Any(h => h.Contains(to))) continue;
            var at = Game.ToScreen(to);
            // Skip spots hidden behind a hill or under a counter, as a player would.
            if (Game.UnitAt(at) != null || Game.GroundUnder(at) is not V g || V.Distance(g, to) > 0.5f || m.Check(new GiveOrder(p, u.Id, order, g)) != null) continue;
            await Press(order.ToString()); await Hover(at); await SnapOnce("move");
            await Click(at); done.Add(order.ToString()); if (leaving) done.Add("Leave");
            return;
        }
        var rest = u.Kind == UnitKind.Mortar ? "Down" : "Ambush";
        await Press(rest); done.Add(rest);
    }
}
