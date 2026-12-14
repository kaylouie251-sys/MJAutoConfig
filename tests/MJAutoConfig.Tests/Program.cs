// Unit tests for AscentRules and LandingRules (pure functions, no KSP types).
// Run: dotnet run --project tests/MJAutoConfig.Tests -c Release   (exit code 0 = all passed)
using System;
using System.Collections.Generic;
using System.Linq;
using MJAutoConfig;

internal static class Program
{
    private const int Pvg = 1; // MuMech.AscentType.PVG = 1 in MechJeb 2.15.4 (tools/MJDump/dump_mj2.txt)
    private const double EarthRadius = 6371000, EarthMu = 3.986004418e14; // Sol / RSS Earth
    private static int _pass, _fail;

    private static int Main()
    {
        ThreeStageLiquidWithSolidBooster();
        TitanIIGemini();
        LanderWithChutesAndGear();
        CraftWithNeitherChutesNorGear();
        EdgeCases();
        AscentLock();
        Console.WriteLine();
        Console.WriteLine($"RESULT: {_pass} passed, {_fail} failed");
        return _fail == 0 ? 0 : 1;
    }

    // ------------------------------------------------------------------ helpers
    private static void Check(string label, object expected, object actual)
    {
        if (SettingRow.ValuesEqual(expected, actual)) { _pass++; Console.WriteLine($"  PASS {label} = {SettingRow.Format(actual)}"); }
        else { _fail++; Console.WriteLine($"  FAIL {label}: expected {SettingRow.Format(expected)}, got {SettingRow.Format(actual)}"); }
    }

    private static SettingRow Row(List<SettingRow> rows, string name) => rows.Single(r => r.Name == name);

    private static void Expect(List<SettingRow> rows, string name, object proposed, bool changed)
    {
        SettingRow r = Row(rows, name);
        Check(name + ".proposed", proposed, r.Proposed);
        Check(name + ".changed", changed, r.Changed);
    }

    private static StageInfo Engine(int stage, double dvVac, double twrVac, double twrAtmo, bool solid = false) =>
        new StageInfo { Stage = stage, HasEngine = true, SolidOnly = solid, DeltaVVac = dvVac, DeltaVAtmo = dvVac * 0.9, TwrVac = twrVac, TwrAtmo = twrAtmo };

    private static ScanResult Earth(double lat) => new ScanResult
    {
        BodyName = "Earth", BodyGeeASL = 1.0, BodyHasAtmosphere = true, BodyAtmosphereDepth = 140000,
        BodyRadius = EarthRadius, BodyGravParameter = EarthMu,
        LaunchLatitude = lat, Landed = true, StageStatsAvailable = true,
    };

    private static AscentCurrent DefaultAscent() => new AscentCurrent
    {
        AscentTypeInteger = 0, DesiredInclination = 0, UnguidedStagesFlag = false, UnguidedStages = new List<int>(),
        LastStage = 0, OptimizeStageFlag = false, OptimizeStageInternal = -1, CoastStageFlag = false, CoastStageInternal = 0,
        PitchStartVelocity = 50, PitchRate = 0.5, LimitQaEnabled = false, DesiredOrbitAltitude = 0, DesiredApoapsis = 0,
    };

    // ------------------------------------------------------------------ case 1
    private static void ThreeStageLiquidWithSolidBooster()
    {
        Console.WriteLine("CASE 1: 3-stage liquid rocket with a solid booster stage (Earth, lat 28.6081, fairings)");
        ScanResult s = Earth(28.6081);
        s.HasFairings = true;
        s.Stages.Add(Engine(4, 1500, 1.80, 1.60, solid: true)); // solid boosters at liftoff
        s.Stages.Add(Engine(3, 3500, 1.30, 1.10));               // liquid stage 1
        s.Stages.Add(Engine(2, 3000, 0.90, 0.10));               // liquid stage 2
        s.Stages.Add(Engine(1, 2500, 0.60, 0.05));               // liquid stage 3 (upper)
        s.Stages.Add(new StageInfo { Stage = 0, HasChute = true }); // payload chute, no engine
        s.StockChuteStages.Add(0);

        // 200 km circular needs 7788 + 1558 = 9346 m/s: 1500+3500+3000 = 8000 < 9346, +2500 -> stage 1
        Check("required dV ~9346", true, Math.Abs(AscentRules.RequiredAscentDeltaV(s, 200000, 0) - 9346) < 5);
        List<SettingRow> a = AscentRules.Evaluate(s, DefaultAscent(), Pvg);
        Expect(a, "AscentTypeInteger", 1, true);
        Expect(a, "DesiredInclination", 28.609, true);
        Expect(a, "DesiredOrbitAltitude", 200000.0, true); // 140 km + 60 km
        Expect(a, "LastStage", 1, true);
        Expect(a, "OptimizeStageFlag", true, true);
        Expect(a, "OptimizeStageInternal", 1, true);
        Expect(a, "UnguidedStagesFlag", true, true);
        Expect(a, "UnguidedStagesInternal", new List<int> { 4 }, true);
        Expect(a, "CoastStageFlag", false, false);      // one burn, never a coast
        Expect(a, "SkipCircularization", true, true);   // no separate circularization burn
        Expect(a, "_autostage", true, true);            // keep staging so the burn never stops
        Expect(a, "StagingTriggerFlag", false, false);
        Expect(a, "PitchStartVelocity", 45.0, true);    // liftoff TWR 1.60 -> row 1.40..1.70
        Expect(a, "PitchRate", 0.60, true);
        Expect(a, "LimitQaEnabled", true, true);

        // user values that are already valid are kept
        AscentCurrent cur = DefaultAscent();
        cur.DesiredInclination = 51.6; cur.DesiredOrbitAltitude = 300000;
        List<SettingRow> a2 = AscentRules.Evaluate(s, cur, Pvg);
        Expect(a2, "DesiredInclination", 51.6, false);
        Expect(a2, "DesiredOrbitAltitude", 300000.0, false);
        cur.DesiredInclination = -40; // southbound, still reachable
        Expect(AscentRules.Evaluate(s, cur, Pvg), "DesiredInclination", -40.0, false);

        List<SettingRow> l = LandingRules.Evaluate(s, new LandingCurrent { TouchdownSpeed = 0.5 }, LandingRules.DefaultTouchdownSpeed);
        Expect(l, "DeployChutes", true, true);
        Expect(l, "LimitChutesStage", 0, false);
        Expect(l, "DeployGears", false, false);
        Expect(l, "TouchdownSpeed", 2.0, true);
    }

    // ------------------------------------------------------------------ case 1b: the failed flight
    private static void TitanIIGemini()
    {
        Console.WriteLine("CASE 1b: Titan II GLV + Gemini (failed flight: LastStage 3 / coast 4 / optimize 3 were wrong)");
        ScanResult s = Earth(28.4);
        s.Stages.Add(Engine(8, 50, 1.20, 1.07));   // first-stage ignition on the clamps
        s.Stages.Add(Engine(7, 3800, 1.30, 1.15)); // Titan first stage
        s.Stages.Add(Engine(6, 6686, 0.90, 0.30)); // Titan second stage (insertion)
        s.Stages.Add(Engine(4, 1406, 0.55, 0.20)); // Gemini adapter module (spacecraft)
        s.Stages.Add(Engine(3, 561, 0.80, 0.30));  // Gemini retro module (spacecraft)

        AscentCurrent cur = DefaultAscent(); // values from mechjeb_settings_type_Titan II GLV + Gemini Late (1966).cfg
        cur.AscentTypeInteger = 1; cur.DesiredInclination = 28.508; cur.DesiredOrbitAltitude = 160000; cur.DesiredApoapsis = 165000;
        cur.LastStage = 3; cur.CoastStageFlag = true; cur.CoastStageInternal = 4; cur.OptimizeStageFlag = true; cur.OptimizeStageInternal = 3;
        cur.PitchStartVelocity = 60; cur.PitchRate = 0.1; cur.LimitQaEnabled = true;
        cur.SkipCircularization = true; cur.Autostage = true; cur.StagingTriggerFlag = false;

        Check("Titan target has no warnings", 0, AscentRules.CheckTarget(s, cur).Count);
        Console.WriteLine("  " + AscentRules.TargetSummary(s, cur));
        List<SettingRow> a = AscentRules.Evaluate(s, cur, Pvg);
        Expect(a, "SkipCircularization", true, false);
        Expect(a, "_autostage", true, false);
        Expect(a, "StagingTriggerFlag", false, false);
        Expect(a, "LastStage", 6, true);                 // 50 + 3800 + 6686 >= ~9376 m/s
        Expect(a, "OptimizeStageFlag", true, false);
        Expect(a, "OptimizeStageInternal", 6, true);     // Titan stage 2 is cut off at the target orbit
        Expect(a, "CoastStageFlag", false, true);        // single burn
        Expect(a, "PitchStartVelocity", 60.0, false);    // liftoff TWR 1.07 -> row 1.00..1.20
        Expect(a, "PitchRate", 0.4, true);               // 0.1 kept the nose too high: forced hand-over snap
        Expect(a, "DesiredInclination", 28.508, false);
        Expect(a, "DesiredOrbitAltitude", 160000.0, false);

        // the in-game snap (80 -> 60 deg at ~27 km) came from 100 m/s / 0.2 deg/s: both are replaced
        cur.PitchStartVelocity = 100; cur.PitchRate = 0.2;
        List<SettingRow> a2 = AscentRules.Evaluate(s, cur, Pvg);
        Expect(a2, "PitchStartVelocity", 60.0, true);
        Expect(a2, "PitchRate", 0.4, true);
    }

    // ------------------------------------------------------------------ case 2
    private static void LanderWithChutesAndGear()
    {
        Console.WriteLine("CASE 2: lander with chutes and gear (Mars-like body, no fairings)");
        ScanResult s = new ScanResult
        {
            BodyName = "Mars", BodyGeeASL = 0.38, BodyHasAtmosphere = true, BodyAtmosphereDepth = 125000,
            BodyRadius = 3389500, BodyGravParameter = 4.282837e13,
            LaunchLatitude = -4.5, Landed = true, StageStatsAvailable = true,
        };
        s.Stages.Add(Engine(3, 1800, 3.0, 2.8)); // ascent stage burning from the surface
        s.Stages.Add(Engine(2, 2600, 2.5, 2.4)); // second burn
        s.Stages.Add(new StageInfo { Stage = 1, HasChute = true });
        s.Stages.Add(new StageInfo { Stage = 0, HasGear = true });
        s.StockChuteStages.AddRange(new[] { 3, 1 });
        s.RealChuteStages.Add(1);
        s.GearStages.AddRange(new[] { 2, -1, 2 }); // unstaged gear can report -1; MechJeb clamps with Math.Max(stage, 0)

        var cur = new LandingCurrent { DeployChutes = false, LimitChutesStage = 0, DeployGears = false, LimitGearsStage = 0, TouchdownSpeed = 0.5 };
        List<SettingRow> l = LandingRules.Evaluate(s, cur, 1.5);
        Expect(l, "DeployChutes", true, true);
        Expect(l, "LimitChutesStage", 1, true);
        Expect(l, "DeployGears", true, true);
        Expect(l, "LimitGearsStage", 0, false);
        Expect(l, "TouchdownSpeed", 1.5, true);

        AscentCurrent ac = DefaultAscent();
        ac.UnguidedStagesFlag = true; ac.UnguidedStages = new List<int> { 5 };
        List<SettingRow> a = AscentRules.Evaluate(s, ac, Pvg);
        Expect(a, "LastStage", 2, true);                               // 1800 < ~4.1 km/s, 1800+2600 >= it
        Expect(a, "UnguidedStagesFlag", true, false);                  // no solids: user value kept
        Expect(a, "UnguidedStagesInternal", new List<int> { 5 }, false);
        Expect(a, "CoastStageFlag", false, false);
        Expect(a, "PitchStartVelocity", 40.0, true);                   // liftoff TWR 2.8 -> row >= 1.70
        Expect(a, "PitchRate", 0.7, true);
        Expect(a, "LimitQaEnabled", false, false);
        Expect(a, "DesiredInclination", 4.5, true);                    // |lat| 4.5 > 0
    }

    // ------------------------------------------------------------------ case 3
    private static void CraftWithNeitherChutesNorGear()
    {
        Console.WriteLine("CASE 3: craft with neither chutes nor gear");
        ScanResult s = Earth(0);
        s.Stages.Add(Engine(0, 9500, 1.4, 1.2));
        var cur = new LandingCurrent { DeployChutes = true, LimitChutesStage = 3, DeployGears = true, LimitGearsStage = 2, TouchdownSpeed = 2.0 };
        List<SettingRow> l = LandingRules.Evaluate(s, cur, LandingRules.DefaultTouchdownSpeed);
        Expect(l, "DeployChutes", false, true);
        Expect(l, "LimitChutesStage", 3, false);
        Expect(l, "DeployGears", false, true);
        Expect(l, "LimitGearsStage", 2, false);
        Expect(l, "TouchdownSpeed", 2.0, false);

        AscentCurrent ac = DefaultAscent();
        ac.AscentTypeInteger = 1; ac.CoastStageFlag = true; ac.CoastStageInternal = 3; ac.DesiredOrbitAltitude = 250000;
        List<SettingRow> a = AscentRules.Evaluate(s, ac, Pvg);
        Expect(a, "AscentTypeInteger", 1, false);
        Expect(a, "DesiredInclination", 0.0, false);  // equator: 0 is valid
        Expect(a, "LastStage", 0, false);
        Expect(a, "CoastStageFlag", false, true);     // single burn
        Expect(a, "CoastStageInternal", 3, false);
        Expect(a, "PitchStartVelocity", 50.0, false); // liftoff TWR 1.2 -> row 1.20..1.40 = MechJeb RO default
        Expect(a, "PitchRate", 0.5, false);
    }

    // ------------------------------------------------------------------ ascent lock
    private static void AscentLock()
    {
        Console.WriteLine("LOCK: someone switches MechJeb to Classic, turns coast on and speeds up the pitch");
        ScanResult s = Earth(28.4);
        s.Stages.Add(Engine(7, 3800, 1.30, 1.15));
        s.Stages.Add(Engine(6, 6686, 0.90, 0.30));
        s.Stages.Add(Engine(4, 1406, 0.55, 0.20));
        AscentCurrent cur = DefaultAscent();
        cur.AscentTypeInteger = 0; cur.CoastStageFlag = true; cur.SkipCircularization = false; cur.Autostage = false;
        cur.StagingTriggerFlag = true; cur.LastStage = 4; cur.PitchStartVelocity = 30; cur.PitchRate = 1.5;
        cur.DesiredInclination = 10; cur.DesiredOrbitAltitude = 0; // orbit inputs: never locked
        List<SettingRow> rows = AscentRules.Evaluate(s, cur, Pvg);

        List<string> pad = AscentRules.RowsToLock(rows, planFromPad: true).Select(r => r.Name).ToList();
        foreach (string n in new[] { "AscentTypeInteger", "CoastStageFlag", "SkipCircularization", "_autostage", "StagingTriggerFlag",
                                     "LastStage", "OptimizeStageFlag", "OptimizeStageInternal", "PitchStartVelocity", "PitchRate" })
            Check("pad lock holds " + n, true, pad.Contains(n));
        Check("lock never touches DesiredInclination", false, pad.Contains("DesiredInclination"));
        Check("lock never touches DesiredOrbitAltitude", false, pad.Contains("DesiredOrbitAltitude"));

        List<string> air = AscentRules.RowsToLock(rows, planFromPad: false).Select(r => r.Name).ToList();
        Check("in-flight scan: only mode settings", true, air.All(n => AscentRules.LockedModeSettings.Contains(n)) && air.Count == 5);

        Check("toggle reverted at once", true, AscentRules.LockImmediately(Row(rows, "CoastStageFlag")));
        Check("ascent type reverted at once", true, AscentRules.LockImmediately(Row(rows, "AscentTypeInteger")));
        Check("typed pitch waits to settle", false, AscentRules.LockImmediately(Row(rows, "PitchRate")));

        // once everything matches, the lock has nothing to do
        AscentCurrent good = DefaultAscent();
        good.AscentTypeInteger = 1; good.SkipCircularization = true; good.Autostage = true; good.DesiredOrbitAltitude = 200000;
        good.DesiredInclination = 28.5; good.LastStage = 6; good.OptimizeStageFlag = true; good.OptimizeStageInternal = 6;
        good.PitchStartVelocity = 60; good.PitchRate = 0.4;
        Check("settled vessel: nothing to lock", 0, AscentRules.RowsToLock(AscentRules.Evaluate(s, good, Pvg), true).Count);
    }

    // ------------------------------------------------------------------ edge cases
    private static void EdgeCases()
    {
        Console.WriteLine("EDGE: RealChute-only, missing stage stats, liftoff TWR < 1, airless body, not enough dV");
        ScanResult rc = Earth(10);
        rc.RealChuteStages.Add(0);
        Expect(LandingRules.Evaluate(rc, new LandingCurrent { DeployChutes = true }, 2.0), "DeployChutes", false, true);

        ScanResult noStats = Earth(10);
        noStats.StageStatsAvailable = false;
        List<SettingRow> a = AscentRules.Evaluate(noStats, DefaultAscent(), Pvg);
        Expect(a, "LastStage", 0, false);
        Expect(a, "OptimizeStageInternal", -1, false);
        Expect(a, "PitchRate", 0.5, false);

        ScanResult heavy = Earth(10);
        heavy.Stages.Add(Engine(1, 4000, 1.0, 0.9));
        Expect(AscentRules.Evaluate(heavy, DefaultAscent(), Pvg), "PitchStartVelocity", 50.0, false);

        ScanResult moon = new ScanResult { BodyName = "Moon", BodyHasAtmosphere = false, StageStatsAvailable = true, BodyRadius = 1737400, BodyGravParameter = 4.9048695e12 };
        moon.Stages.Add(Engine(1, 1000, 2.0, 2.0));
        moon.Stages.Add(Engine(0, 2000, 2.0, 2.0));
        List<SettingRow> m = AscentRules.Evaluate(moon, DefaultAscent(), Pvg);
        Expect(m, "DesiredOrbitAltitude", 50000.0, true);
        Expect(m, "LastStage", 0, false);                // 1000 < ~1.82 km/s, 3000 >= it

        ScanResult weak = Earth(0);
        weak.Stages.Add(Engine(2, 4000, 1.3, 1.2));
        weak.Stages.Add(Engine(1, 3000, 0.8, 0.2));
        SettingRow w = Row(AscentRules.Evaluate(weak, DefaultAscent(), Pvg), "LastStage");
        Check("short-of-dV LastStage", 1, w.Proposed);
        Check("short-of-dV warns", true, w.Reason.StartsWith("WARNING"));
        AscentCurrent wc = DefaultAscent(); wc.DesiredOrbitAltitude = 200000;
        Check("short-of-dV target warning", true, AscentRules.CheckTarget(weak, wc).Any(x => x.Contains("probably not reach")));

        Console.WriteLine("TARGET CHECKS: bad inputs typed into MechJeb");
        ScanResult ok = Earth(28.5);
        ok.Stages.Add(Engine(1, 10000, 1.3, 1.2));
        AscentCurrent t = DefaultAscent(); t.DesiredInclination = 28.6; t.DesiredOrbitAltitude = 100000; t.DesiredApoapsis = 90000;
        List<string> tw = AscentRules.CheckTarget(ok, t);
        Check("Pe inside atmosphere warned", true, tw.Any(x => x.Contains("inside Earth's atmosphere")));
        Check("Ap below Pe warned", true, tw.Any(x => x.Contains("below periapsis")));
        t.DesiredOrbitAltitude = 0; t.DesiredApoapsis = 0; t.DesiredInclination = 10;
        tw = AscentRules.CheckTarget(ok, t);
        Check("Pe 0 warned", true, tw.Any(x => x.Contains("Periapsis is 0")));
        Check("unreachable inclination warned", true, tw.Any(x => x.Contains("can't be reached")));
        ok.Landed = false;
        Check("not landed warned", true, AscentRules.CheckTarget(ok, t).Any(x => x.Contains("launch pad")));
    }
}
