// Shared with Corion-Setup-5/src/Ui (same file, namespace changed). Keep both in step.
namespace Corion.Shell;

/// <summary>Key poses for every caveman scene. Scenes hold each drawing a few ticks (drawn on twos), never tween smoothly.</summary>
public static class CavePoses
{
    public static CavePose Stand(CaveTool tool = CaveTool.Club) => new CavePose
    {
        Tool = tool, BackArm = -8, BackElbow = 12, FrontArm = 18, FrontElbow = 70, ToolAngle = 95, // club resting on the shoulder
        BackLeg = -7, BackKnee = -3, FrontLeg = 7, FrontKnee = -3,
    };

    /// <summary>Four-drawing run cycle (contact, down, pass, up) carrying a tool forward.</summary>
    public static CavePose[] Run(CaveTool tool, double toolAngle = 100)
    {
        CavePose P(double lean, double drop, double bl, double bk, double fl, double fk, double ba, double be, double fa, double fe) => new CavePose
        {
            Tool = tool, ToolAngle = toolAngle, Lean = lean, HipDrop = drop, Head = -4,
            BackLeg = bl, BackKnee = bk, FrontLeg = fl, FrontKnee = fk, BackArm = ba, BackElbow = be, FrontArm = fa, FrontElbow = fe,
        };
        return new[]
        {
            P(14, 1, -38, -30, 38, -8, 40, 50, -20, 80),
            P(16, 4, -20, -75, 22, -26, 22, 60, -2, 75),
            P(14, 0, 8, -95, -14, -12, -10, 70, 20, 70),
            P(12, -3, 30, -40, -36, -48, -35, 55, 35, 65),
        };
    }

    public static CavePose Cheer() => new CavePose
    {
        Tool = CaveTool.Club, ToolAngle = 10, Lean = -4, Head = -14,
        BackArm = -160, BackElbow = 15, FrontArm = 165, FrontElbow = -10,
        BackLeg = -14, BackKnee = -6, FrontLeg = 14, FrontKnee = -6,
    };

    public static CavePose CheerCrouch() => new CavePose
    {
        Tool = CaveTool.Club, ToolAngle = 10, Lean = 10, HipDrop = 8, Head = 4,
        BackArm = -60, BackElbow = 40, FrontArm = 60, FrontElbow = 40,
        BackLeg = -30, BackKnee = -50, FrontLeg = 35, FrontKnee = -55,
    };

    /// <summary>Kneeling on the back knee, front foot planted, both hands low (striking stones / fixing).</summary>
    public static CavePose Kneel(double frontArm, double frontElbow, CaveTool tool = CaveTool.Stone) => new CavePose
    {
        Tool = tool, Lean = 18, Head = 18, HipDrop = 17,
        BackLeg = -10, BackKnee = -100, FrontLeg = 70, FrontKnee = -75,
        BackArm = 40, BackElbow = 40, FrontArm = frontArm, FrontElbow = frontElbow,
    };

    /// <summary>Failed: sits slumped, head hanging, one hand on his head.</summary>
    public static CavePose Slump() => new CavePose
    {
        Tool = CaveTool.None, Lean = 30, Head = 42, HipDrop = 20,
        BackLeg = 88, BackKnee = -86, FrontLeg = 92, FrontKnee = -92,
        BackArm = 40, BackElbow = 45, FrontArm = 48, FrontElbow = 40,
    };

    /// <summary>Waving goodbye (two drawings: hand left, hand right).</summary>
    public static CavePose Wave(bool right) => new CavePose
    {
        Tool = CaveTool.Club, ToolInBackHand = true, ToolAngle = -10, Head = -6,
        BackArm = -8, BackElbow = 10,
        FrontArm = 150, FrontElbow = right ? 30 : -15,
        BackLeg = -6, BackKnee = -3, FrontLeg = 8, FrontKnee = -3,
    };

    /// <summary>Carrying a slab overhead (updater: brings the new stone).</summary>
    public static CavePose[] Carry()
    {
        CavePose P(double bl, double bk, double fl, double fk, double drop) => new CavePose
        {
            Tool = CaveTool.Slab, Lean = 4, Head = -10, HipDrop = drop,
            BackArm = 118, BackElbow = 48, FrontArm = 125, FrontElbow = 45, // forward then up, so the face stays clear
            BackLeg = bl, BackKnee = bk, FrontLeg = fl, FrontKnee = fk,
        };
        return new[] { P(-24, -10, 26, -6, 1), P(-10, -45, 12, -10, 2), P(14, -20, -16, -12, 0), P(26, -8, -22, -30, 1) };
    }

    /// <summary>Looking out: spear upright in the back hand, the other shading the brow (updater while it checks). Two drawings.</summary>
    public static CavePose Look(bool up) => new CavePose
    {
        Tool = CaveTool.Spear, ToolInBackHand = true, ToolAngle = 193, Lean = up ? 2 : 5, Head = up ? -8 : 2,
        BackArm = -24, BackElbow = 9,
        FrontArm = up ? 98 : 92, FrontElbow = 108,
        BackLeg = -10, BackKnee = -3, FrontLeg = 12, FrontKnee = -3,
    };

    /// <summary>Reading the slab held in front (update notes), and pointing at it.</summary>
    public static CavePose Read(bool pointing) => new CavePose
    {
        Tool = CaveTool.Slab, ToolInBackHand = true, Head = 14, Lean = 4,
        BackArm = 70, BackElbow = 60,
        FrontArm = pointing ? 80 : 20, FrontElbow = pointing ? 25 : 70, ToolAngle = 0,
        BackLeg = -6, BackKnee = -3, FrontLeg = 7, FrontKnee = -3,
    };

    /// <summary>Painting on the rock with a brush, arm up (intro). Three drawings of the stroke.</summary>
    public static CavePose Paint(int stroke) => new CavePose
    {
        Tool = CaveTool.Brush, Lean = 4, Head = -12,
        BackArm = 20, BackElbow = 40,
        FrontArm = 100 + stroke * 18, FrontElbow = 20 - stroke * 10, ToolAngle = -10,
        BackLeg = -10, BackKnee = -3, FrontLeg = 14, FrontKnee = -3,
    };

    /// <summary>Holding a torch up (intro, walking into the dark cave).</summary>
    public static CavePose[] TorchWalk()
    {
        CavePose P(double bl, double bk, double fl, double fk, double drop) => new CavePose
        {
            Tool = CaveTool.Torch, Lean = 4, Head = -4, HipDrop = drop, ToolAngle = 0,
            BackArm = -14, BackElbow = 20, FrontArm = 120, FrontElbow = 40,
            BackLeg = bl, BackKnee = bk, FrontLeg = fl, FrontKnee = fk,
        };
        return new[] { P(-24, -8, 24, -4, 1), P(-8, -40, 10, -8, 2), P(14, -18, -14, -10, 0), P(24, -6, -20, -28, 1) };
    }

    /// <summary>Running away from the mammoth: arms flung up, no tool.</summary>
    public static CavePose[] Flee()
    {
        var run = Run(CaveTool.None);
        var arms = new[] { (150.0, 20.0, 170.0, -10.0), (140, 30, 160, 0), (155, 10, 175, -20), (145, 25, 165, -5) };
        for (var i = 0; i < run.Length; i++) { run[i].BackArm = arms[i].Item1; run[i].BackElbow = arms[i].Item2; run[i].FrontArm = arms[i].Item3; run[i].FrontElbow = arms[i].Item4; run[i].Head = -14; }
        return run;
    }

    /// <summary>Kneeling, striking flint: raise, strike, recoil. Stones are drawn by the scene at the hands.</summary>
    public static CavePose[] Strike() => new[] { Kneel(150, 10, CaveTool.None), Kneel(70, 40, CaveTool.None), Kneel(110, 20, CaveTool.None) };

    /// <summary>Failed repair, standing: sad, wind up, throw, follow through.</summary>
    public static CavePose Sad() => new CavePose { Tool = CaveTool.None, Head = 30, Lean = 8, BackArm = 4, BackElbow = 6, FrontArm = 6, FrontElbow = 8, BackLeg = -5, BackKnee = -3, FrontLeg = 6, FrontKnee = -3 };
    public static CavePose Windup() => new CavePose { Tool = CaveTool.None, Head = -6, Lean = -10, BackArm = 20, BackElbow = 30, FrontArm = -120, FrontElbow = -30, BackLeg = -14, BackKnee = -6, FrontLeg = 18, FrontKnee = -4 };
    public static CavePose Throw() => new CavePose { Tool = CaveTool.None, Head = -10, Lean = 16, BackArm = -30, BackElbow = 30, FrontArm = 140, FrontElbow = 10, BackLeg = -26, BackKnee = -10, FrontLeg = 20, FrontKnee = -8 };
    public static CavePose Follow() => new CavePose { Tool = CaveTool.None, Head = 4, Lean = 22, BackArm = -20, BackElbow = 30, FrontArm = 60, FrontElbow = 20, BackLeg = -26, BackKnee = -20, FrontLeg = 16, FrontKnee = -10 };
}
