using System.Numerics;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using ZOpenStorm.App;
using ZOpenStorm.App.Scene;

namespace ZOpenStorm.Tests;

[TestClass]
public sealed class SceneMotionTests
{
    [TestMethod]
    public void EachLampIntegratesOnlyFutureTimeAtTheNewSpeed()
    {
        LampClock side = default, rings = default, rear = default;
        side.Advance(40, 50);
        rings.Advance(40, 50);
        rear.Advance(40, 25);
        side.Advance(0, 51);
        Assert.AreEqual(30f, side.Phase, .00001f);
        side.Advance(.1, 51);
        rings.Advance(.1, 50);
        Assert.AreEqual(30.0762f, side.Phase, .00001f);
        Assert.AreEqual(30.075f, rings.Phase, .00001f);
        Assert.AreEqual(18f, rear.Phase, .00001f);
    }

    [TestMethod]
    public void CameraLeadsLayersAndSettlesBeforeTheBoard()
    {
        var move = new SceneMove(Shot.Rest(View.Home), View.Home, View.Performance);
        var prep = move.At(MotionTiming.Stagger);
        Assert.AreNotEqual(Shot.Rest(View.Home).Pose, prep.Pose);
        Assert.AreEqual(Vector4.Zero, prep.Layers);
        var opening = move.At(2 * MotionTiming.Stagger).Layers;
        Assert.IsTrue(opening.X > 0 && opening.Y == 0 && opening.Z == 0 && opening.W == 0);
        var settling = move.At(MotionTiming.Camera);
        Assert.AreEqual(move.End.Pose, settling.Pose);
        Assert.AreEqual(Vector4.Zero, settling.Velocity);
        Assert.AreNotEqual(move.End.Layers.Z, settling.Layers.Z);
        Assert.AreEqual(move.End, move.At(MotionTiming.Disassembly));
    }

    [TestMethod]
    public void RetargetPreservesVelocityAndEndsAtTheLastRequest()
    {
        var opening = new SceneMove(Shot.Rest(View.Home), View.Home, View.Performance);
        var current = opening.At(MotionTiming.Page);
        var closing = new SceneMove(current, View.Performance, View.Side);
        Assert.AreEqual(current, closing.At(0));
        var derivative = (closing.At(.1f).Pose - current.Pose) / .1f;
        Assert.IsTrue(Vector4.Distance(current.Velocity, derivative) < .0001f);
        Assert.IsTrue(closing.At(1).Playhead > current.Playhead);
        var final = new SceneMove(closing.At(MotionTiming.Stagger / 2), View.Side, View.Rings);
        Assert.AreEqual(Shot.Rest(View.Rings), final.At(MotionTiming.Disassembly));
    }

    [TestMethod]
    public void AShortReturnTakesLessTimeThanAFullViewChange()
    {
        var turn = new SceneMove(Shot.Rest(View.Rings), View.Rings, View.Side);
        var reverse = new SceneMove(turn.At(MotionTiming.Stagger), View.Side, View.Rings);
        Assert.AreEqual(reverse.End, reverse.At(MotionTiming.Feedback));
        Assert.AreNotEqual(turn.End, turn.At(MotionTiming.Feedback));
    }
}
