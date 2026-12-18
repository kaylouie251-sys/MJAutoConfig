// Rule-based proposals for MechJebModuleAscentSettings (PVG). Pure functions, no KSP types.
//
// Goal: one continuous burn from the pad into the orbit typed into MechJeb (DesiredOrbitAltitude /
// DesiredApoapsis), cutting the engines as soon as that orbit is reached, with a pitch program that hands over to guidance smoothly.
//
// How MechJeb 2.15.4 PVG flies (read from its IL with tools/MJDump, il_pvg_autopilot.txt):
//   * vertical ascent until PitchStartVelocity, then the nose tilts at PitchRate deg/s;
//   * when that tilt crosses the surface velocity vector it follows prograde (zero-lift gravity turn);
//   * hand-over to PVG guidance (CheckForGuidanceTransition), checked every frame of the pitch program
//     and of the gravity turn:
//       smooth:  as soon as the program / prograde pitch <= the pitch guidance wants (and guidance is stable);
//       forced:  otherwise once past max-Q and dynamic pressure < DynamicPressureTrigger. The attitude then
//                jumps straight to guidance's pitch: the visible "snap" (e.g. 80 -> 60 deg at ~27 km).
//   A forced hand-over means the climb was too steep, so the pitch table below is tuned to bring the
//   rocket down to guidance's pitch before the air thins out (see the table).
//   * every stage before LastStage burns to depletion; the OptimizeStage burn is cut short when the
//     target orbit is reached. So LastStage / OptimizeStage must be the launcher's insertion stage,
//     not a spacecraft stage further down the stack.
//   * engine-off gaps: PVG only inserts a coast when CoastStageFlag is on (MechJebModulePVGGlueBall.SetTarget;
//     FixedCoast / CoastBeforeFlag / MinCoast / MaxCoast are ignored otherwise); with SkipCircularization off
//     the ascent ends with a separate circularization burn (DriveCircularizationBurn); with _autostage off
//     nothing is staged and the engines stop at burnout; with StagingTriggerFlag on PVG waits for a stage
//     before taking over, lengthening the unguided gravity turn.
//   MechJeb's own autostage delays (pre 0 s, post 0.5 s, StagingController ctor) are left as they are.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace MJAutoConfig
{
    public static class AscentRules
    {
        // ---- Insertion stage (LastStage = OptimizeStage) ------------------------------------
        // Walk the stages in firing order adding vacuum delta-v. The insertion stage is the first one
        // at which the total covers   v_periapsis(target orbit) + losses,
        // losses = AtmosphereLossFraction (or AirlessLossFraction) * circular speed at the target periapsis.
        // Earth (Sol/RSS), 160 km circular: 7.81 km/s + 1.56 km/s = 9.37 km/s.
        // If the whole vessel is short of that, the last stage with an engine is used and the reason says so.
        public const double AtmosphereLossFraction = 0.20;
        public const double AirlessLossFraction = 0.10;

        // ---- Pitch program (liftoff TWR -> PitchStartVelocity, PitchRate) -------------------
        //   liftoff TWR     PitchStartVelocity [m/s]   PitchRate [deg/s]
        //   < 1.00          no change (cannot lift off: check the vessel)
        //   1.00 - 1.20      60                         0.40
        //   1.20 - 1.40      50                         0.50   (= MechJeb's own PVG/RO defaults, read from ApplyRODefaults IL)
        //   1.40 - 1.70      45                         0.60
        //   >= 1.70          40                         0.70
        // Centred on MechJeb's real-scale defaults. A higher-TWR rocket gains speed faster, so it needs a
        // faster tilt to end up at the same pitch for the same speed. The values are set exactly (not a cap):
        // a gentler program (e.g. 100 m/s / 0.2 deg/s) left a Titan II at 80 deg when guidance wanted 60,
        // and MechJeb's forced hand-over snapped it down at ~27 km. Too steep is the failure that snaps;
        // too shallow is handed over smoothly at the crossing, and PVG then raises the nose gradually.
        public static readonly double[] PitchTwrBreaks = { 1.00, 1.20, 1.40, 1.70 };
        public static readonly double[] PitchStartVelocities = { 60, 50, 45, 40 };
        public static readonly double[] PitchRates = { 0.40, 0.50, 0.60, 0.70 };

        // ---- Default orbit altitude (only used when DesiredOrbitAltitude is 0) ---------------
        // Atmosphere: top of atmosphere + 60 km, rounded up to 10 km (Earth in Sol/RSS: 140 km -> 200 km).
        // No atmosphere: 50 km.
        public const double OrbitMarginAboveAtmosphere = 60000.0;
        public const double AirlessOrbitAltitude = 50000.0;

        public static double LiftoffTwr(ScanResult scan)
        {
            StageInfo s = LiftoffStage(scan);
            if (s == null) return 0;
            return s.TwrAtmo > 0 ? s.TwrAtmo : s.TwrVac;
        }

        /// <summary>First stage to fire that has an engine and delta-v.</summary>
        public static StageInfo LiftoffStage(ScanResult scan) =>
            scan.Stages.Where(IsPropulsive).OrderByDescending(s => s.Stage).FirstOrDefault();

        private static bool IsPropulsive(StageInfo s) => s.HasEngine && s.DeltaVVac > 0;

        /// <summary>Delta-v (m/s) needed from the pad to the target orbit, or 0 if the body data is missing.</summary>
        public static double RequiredAscentDeltaV(ScanResult scan, double periapsisAlt, double apoapsisAlt)
        {
            if (scan.BodyRadius <= 0 || scan.BodyGravParameter <= 0 || periapsisAlt <= 0) return 0;
            double rp = scan.BodyRadius + periapsisAlt;
            double ra = Math.Max(rp, scan.BodyRadius + apoapsisAlt);
            double vCirc = Math.Sqrt(scan.BodyGravParameter / rp);
            double vPeri = Math.Sqrt(scan.BodyGravParameter * (2.0 / rp - 2.0 / (rp + ra)));
            return vPeri + (scan.BodyHasAtmosphere ? AtmosphereLossFraction : AirlessLossFraction) * vCirc;
        }

        // ---- Ascent lock --------------------------------------------------------------------
        // While the lock is on and PVG is selected, MJAutoConfig keeps the ascent a single burn by writing
        // these settings back whenever they differ from the proposal (settings only; nothing is engaged).
        //   Mode settings: always held.
        //   Plan settings: held only when the plan comes from a scan made on the ground, because their
        //     stage numbers and delta-v are only right from the pad.
        //   Never held: DesiredOrbitAltitude, DesiredApoapsis, DesiredInclination (your orbit inputs).
        public static readonly string[] LockedModeSettings =
            { "CoastStageFlag", "SkipCircularization", "_autostage", "StagingTriggerFlag" };
        public static readonly string[] LockedPlanSettings =
            { "LastStage", "OptimizeStageFlag", "OptimizeStageInternal", "UnguidedStagesFlag", "UnguidedStagesInternal", "PitchStartVelocity", "PitchRate", "LimitQaEnabled" };

        /// <summary>Rows the lock must write back now (they differ from the proposal and are lockable).</summary>
        public static List<SettingRow> RowsToLock(IEnumerable<SettingRow> rows, bool planFromPad) =>
            rows.Where(r => r.Changed && (LockedModeSettings.Contains(r.Name) || (planFromPad && LockedPlanSettings.Contains(r.Name)))).ToList();

        /// <summary>Toggles are put back at once; typed number fields only once they have stopped changing,
        /// so the lock never fights someone typing into MechJeb.</summary>
        public static bool LockImmediately(SettingRow r) => r.Current is bool;

        /// <summary>Target periapsis used by the rules: the user's value, or the default when it is 0.</summary>
        public static double TargetPeriapsis(ScanResult scan, AscentCurrent cur) =>
            cur.DesiredOrbitAltitude > 0 ? cur.DesiredOrbitAltitude
            : scan.BodyHasAtmosphere ? Math.Ceiling((scan.BodyAtmosphereDepth + OrbitMarginAboveAtmosphere) / 10000.0) * 10000.0
            : AirlessOrbitAltitude;

        /// <summary>One-line summary of the target orbit typed into MechJeb and the delta-v needed for it.</summary>
        public static string TargetSummary(ScanResult scan, AscentCurrent cur)
        {
            CultureInfo ci = CultureInfo.InvariantCulture;
            double pe = TargetPeriapsis(scan, cur);
            double ap = Math.Max(pe, cur.DesiredApoapsis);
            double need = RequiredAscentDeltaV(scan, pe, cur.DesiredApoapsis);
            double total = scan.Stages.Where(IsPropulsive).Sum(s => s.DeltaVVac);
            return $"Target orbit: Pe {(pe / 1000).ToString("0.#", ci)} km x Ap {(ap / 1000).ToString("0.#", ci)} km, " +
                   $"inclination {cur.DesiredInclination.ToString("0.###", ci)} deg. Needs ~{need.ToString("0", ci)} m/s; " +
                   $"vessel has {total.ToString("0", ci)} m/s (vacuum).";
        }

        /// <summary>Problems with the target orbit typed into MechJeb. Empty when it looks flyable.</summary>
        public static List<string> CheckTarget(ScanResult scan, AscentCurrent cur)
        {
            CultureInfo ci = CultureInfo.InvariantCulture;
            var w = new List<string>();
            double pe = TargetPeriapsis(scan, cur);
            if (cur.DesiredOrbitAltitude <= 0)
                w.Add($"Periapsis is 0 in MechJeb: the proposal uses {(pe / 1000).ToString("0", ci)} km. Type your own periapsis before applying.");
            if (scan.BodyHasAtmosphere && pe < scan.BodyAtmosphereDepth)
                w.Add($"Periapsis {(pe / 1000).ToString("0.#", ci)} km is inside {scan.BodyName}'s atmosphere (top {(scan.BodyAtmosphereDepth / 1000).ToString("0", ci)} km): the orbit will decay.");
            if (cur.DesiredApoapsis > 0 && cur.DesiredApoapsis < pe)
                w.Add($"Apoapsis {(cur.DesiredApoapsis / 1000).ToString("0.#", ci)} km is below periapsis {(pe / 1000).ToString("0.#", ci)} km: check the inputs.");
            double lat = Math.Abs(scan.LaunchLatitude), inc = Math.Abs(cur.DesiredInclination);
            if (inc < lat - 1e-9 || inc > 180 - lat + 1e-9)
                w.Add($"Inclination {cur.DesiredInclination.ToString("0.###", ci)} deg can't be reached from latitude {lat.ToString("0.###", ci)} deg: the nearest reachable value is proposed.");
            if (scan.StageStatsAvailable)
            {
                double need = RequiredAscentDeltaV(scan, pe, cur.DesiredApoapsis);
                double total = scan.Stages.Where(IsPropulsive).Sum(s => s.DeltaVVac);
                if (need > 0 && total < need)
                    w.Add($"Vessel has {total.ToString("0", ci)} m/s but ~{need.ToString("0", ci)} m/s is needed: it will probably not reach this orbit.");
            }
            if (!scan.Landed)
                w.Add("Vessel is not on the ground: scan on the launch pad for correct stage numbers.");
            return w;
        }

        /// <summary>Proposed PVG settings, or null when PVG is not the ascent type selected in MechJeb.</summary>
        public static List<SettingRow> Evaluate(ScanResult scan, AscentCurrent cur, int pvgValue)
        {
            // 1. The ascent type is the user's choice: never changed, and nothing is proposed for other types
            if (cur.AscentTypeInteger != pvgValue) return null;

            var rows = new List<SettingRow>();
            CultureInfo ci = CultureInfo.InvariantCulture;

            // 2. Inclination must be reachable from the launch latitude: |lat| <= |inc| <= 180 - |lat|
            double lat = Math.Abs(scan.LaunchLatitude);
            double inc = cur.DesiredInclination;
            double absInc = Math.Abs(inc);
            if (absInc >= lat - 1e-9 && absInc <= 180 - lat + 1e-9)
                rows.Add(RuleUtil.Keep("DesiredInclination", inc, $"current value is reachable from latitude {lat.ToString("0.###", ci)}"));
            else
            {
                double sign = inc < 0 ? -1 : 1;
                double proposed = absInc < lat ? Math.Ceiling(lat * 1000) / 1000 : Math.Floor((180 - lat) * 1000) / 1000;
                rows.Add(new SettingRow("DesiredInclination", inc, sign * proposed,
                    $"|inclination| must be >= launch latitude {lat.ToString("0.###", ci)} deg"));
            }

            // 3. Orbit altitude only when unset (needed before the insertion stage rule)
            double periapsis = TargetPeriapsis(scan, cur);
            if (cur.DesiredOrbitAltitude > 0)
                rows.Add(RuleUtil.Keep("DesiredOrbitAltitude", cur.DesiredOrbitAltitude, "your target periapsis"));
            else
            {
                string why = scan.BodyHasAtmosphere
                    ? $"was 0: top of {scan.BodyName} atmosphere + {OrbitMarginAboveAtmosphere / 1000:0} km"
                    : $"was 0: {scan.BodyName} has no atmosphere, default {AirlessOrbitAltitude / 1000:0} km";
                rows.Add(new SettingRow("DesiredOrbitAltitude", cur.DesiredOrbitAltitude, periapsis, why));
            }

            // 4. Insertion stage: LastStage (autostaging stops there) and OptimizeStage (cut off at the target orbit)
            List<StageInfo> propulsive = scan.Stages.Where(IsPropulsive).OrderByDescending(s => s.Stage).ToList();
            int lastStage = cur.LastStage;
            if (!scan.StageStatsAvailable || propulsive.Count == 0)
            {
                rows.Add(RuleUtil.Keep("LastStage", cur.LastStage, "no MechJeb stage stats with engines and delta-v"));
                rows.Add(RuleUtil.Keep("OptimizeStageFlag", cur.OptimizeStageFlag, "no MechJeb stage stats"));
                rows.Add(RuleUtil.Keep("OptimizeStageInternal", cur.OptimizeStageInternal, "no MechJeb stage stats"));
            }
            else
            {
                double need = RequiredAscentDeltaV(scan, periapsis, cur.DesiredApoapsis);
                double sum = 0;
                StageInfo insertion = null;
                foreach (StageInfo s in propulsive)
                {
                    sum += s.DeltaVVac;
                    if (need > 0 && sum >= need) { insertion = s; break; }
                }
                string why;
                if (insertion != null)
                    why = $"stage {insertion.Stage} reaches the orbit: {sum.ToString("0", ci)} of {need.ToString("0", ci)} m/s needed";
                else
                {
                    insertion = propulsive.Last();
                    why = need > 0
                        ? $"WARNING: whole vessel has {sum.ToString("0", ci)} m/s, {need.ToString("0", ci)} m/s needed; using last engine stage {insertion.Stage}"
                        : $"no body data: using last engine stage {insertion.Stage}";
                }
                lastStage = insertion.Stage;
                rows.Add(new SettingRow("LastStage", cur.LastStage, lastStage, why));
                rows.Add(new SettingRow("OptimizeStageFlag", cur.OptimizeStageFlag, true, $"cut stage {lastStage} off once the orbit is reached"));
                rows.Add(new SettingRow("OptimizeStageInternal", cur.OptimizeStageInternal, lastStage, $"cut stage {lastStage} off once the orbit is reached"));
            }

            // 5. Solid-only stages up to the insertion stage fly unguided
            List<int> solid = propulsive.Where(s => s.SolidOnly && s.Stage >= lastStage).Select(s => s.Stage)
                .OrderByDescending(s => s).ToList();
            if (solid.Count > 0)
            {
                rows.Add(new SettingRow("UnguidedStagesFlag", cur.UnguidedStagesFlag, true, "vessel has solid-only stages"));
                rows.Add(new SettingRow("UnguidedStagesInternal", cur.UnguidedStages, solid,
                    "solid-only stages: " + string.Join(",", solid)));
            }
            else
            {
                rows.Add(RuleUtil.Keep("UnguidedStagesFlag", cur.UnguidedStagesFlag, "no solid-only stages: keep user value"));
                rows.Add(RuleUtil.Keep("UnguidedStagesInternal", cur.UnguidedStages, "no solid-only stages: keep user value"));
            }

            // 6. One continuous burn: no coast, no separate circularization burn, stage automatically
            rows.Add(new SettingRow("CoastStageFlag", cur.CoastStageFlag, false, "single continuous burn into the target orbit"));
            rows.Add(RuleUtil.Keep("CoastStageInternal", cur.CoastStageInternal, "unused while coasting is off"));
            rows.Add(new SettingRow("SkipCircularization", cur.SkipCircularization, true, "no separate circularization burn after the ascent"));
            rows.Add(new SettingRow("_autostage", cur.Autostage, true, "stage automatically so the burn carries on through every stage"));
            rows.Add(new SettingRow("StagingTriggerFlag", cur.StagingTriggerFlag, false, "PVG takes over after max-Q instead of waiting for a stage"));

            // 7. Pitch program from liftoff TWR (table above)
            double twr = LiftoffTwr(scan);
            int bucket = -1;
            for (int i = 0; i < PitchTwrBreaks.Length; i++) if (twr >= PitchTwrBreaks[i]) bucket = i;
            if (!scan.StageStatsAvailable || bucket < 0)
            {
                string why = !scan.StageStatsAvailable ? "no MechJeb stage stats" : $"liftoff TWR {twr.ToString("0.00", ci)} < 1: check the vessel";
                rows.Add(RuleUtil.Keep("PitchStartVelocity", cur.PitchStartVelocity, why));
                rows.Add(RuleUtil.Keep("PitchRate", cur.PitchRate, why));
            }
            else
            {
                double tStart = PitchStartVelocities[bucket], tRate = PitchRates[bucket];
                string row = $"liftoff TWR {twr.ToString("0.00", ci)}: tilt {tRate.ToString("0.00", ci)} deg/s from {tStart.ToString("0", ci)} m/s, " +
                             "so guidance takes over smoothly instead of snapping the nose down";
                rows.Add(new SettingRow("PitchStartVelocity", cur.PitchStartVelocity, tStart, row));
                rows.Add(new SettingRow("PitchRate", cur.PitchRate, tRate, row));
            }

            // 8. Limit Q-alpha when fairings are present
            if (scan.HasFairings)
                rows.Add(new SettingRow("LimitQaEnabled", cur.LimitQaEnabled, true, "fairings present: limit aerodynamic load (Q-alpha)"));
            else
                rows.Add(RuleUtil.Keep("LimitQaEnabled", cur.LimitQaEnabled, "no fairings: keep user value"));

            return rows;
        }
    }
}
