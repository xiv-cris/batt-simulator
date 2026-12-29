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

    private async Task Play()
    {
        await Frames(10);
        Game.NewGame(7);
        var r = new Random(3);
        bool aimed = false, reacted = false, kept = false, middle = false;
        await Snap("start");
        for (int step = 0; Game.Match.Phase != Phase.Over; step++)
        {
            if (step > 600) throw new Exception("battle did not finish");
            var m = Game.Match;
            int before = m.Log.Count;
            var phase = m.Phase;
            if (phase is Phase.ReactDown or Phase.ReactAmbush)
            {
                if (!reacted) { reacted = true; await Snap("reaction"); }
                await Press(phase == Phase.ReactDown ? (r.Next(2) == 0 ? "Go Down" : "Stay up") : "Fire");
            }
            else if (phase == Phase.KeepOrders)
            {
                if (!kept) { kept = true; await Snap("keep"); }
                await Press("Continue");
            }
            else if (phase == Phase.ChooseShot)
                await Click(Main.ToScreen(m.Living(1 - m.Decider).First(e => m.CanTarget(m.Active!, e)).Pos));
            else
            {
                if (m.Turn == 4 && !middle) { middle = true; await Snap("turn4"); }
                var mine = m.Living(m.Decider).Where(u => u.Order == Order.None).ToList();
                var u = mine[r.Next(mine.Count)];
                await Click(Main.ToScreen(u.Pos));
                var target = m.Living(1 - m.Decider).FirstOrDefault(e => m.CanTarget(u, e));
                if (target != null)
                {
                    await Press("Fire");
                    if (!aimed)
                    {
                        aimed = true;
                        var p = GetViewport().GetFinalTransform() * Main.ToScreen(target.Pos);
                        Input.ParseInputEvent(new InputEventMouseMotion { Position = p, GlobalPosition = p });
                        await Snap("aim");
                    }
                    await Click(Main.ToScreen(target.Pos));
                }
                else
                {
                    var foe = m.Living(1 - m.Decider).OrderBy(e => V.Distance(e.Pos, u.Pos)).First();
                    V? to = null;
                    for (int i = 0; i < 60 && to == null; i++)
                    {
                        float a = MathF.Atan2(foe.Pos.Y - u.Pos.Y, foe.Pos.X - u.Pos.X) + (float)(r.NextDouble() - 0.5) * i / 15f;
                        var p = u.Pos + (14 - i * 0.15f) * new V(MathF.Cos(a), MathF.Sin(a));
                        if (m.Check(new GiveOrder(m.Decider, u.Id, Order.Advance, p)) == null) to = p;
                    }
                    if (to is V dest) { await Press("Advance"); await Click(Main.ToScreen(dest)); }
                    else await Press("Ambush");
                }
            }
            if (m.Log.Count == before && m.Phase == phase && phase != Phase.KeepOrders && phase != Phase.ReactDown && phase != Phase.ReactAmbush)
                throw new Exception($"click had no effect at step {step} in {phase}");
        }
        await Snap("over");
        await Press("New battle");
        if (Game.Match.Turn != 1 || Game.Match.Phase != Phase.ChooseOrder) throw new Exception("new battle did not start");
        GD.Print("UITEST PASSED");
    }
}
