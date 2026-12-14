// Rule-based proposals for MechJebModuleLandingAutopilot. Pure functions, no KSP types.
//
// Stage limits mirror MechJeb 2.15.4's own checks (read from its IL with tools/MJDump):
//   DeployLandingGears():  deploys gear on parts where Math.Max(part.inverseStage, 0) >= LimitGearsStage
//   DeployParachutes():    deploys ModuleParachute where part.inverseStage >= LimitChutesStage
//                          (it iterates VesselState.parachutes, a List<ModuleParachute>; RealChute's
//                           RealChuteModule derives from PartModule, so MechJeb never deploys it)
// The proposed limit is the lowest stage that still includes every such part on the vessel.
using System.Collections.Generic;
using System.Linq;

namespace MJAutoConfig
{
    public static class LandingRules
    {
        public const double DefaultTouchdownSpeed = 2.0; // m/s

        public static List<SettingRow> Evaluate(ScanResult scan, LandingCurrent cur, double touchdownSpeed)
        {
            var rows = new List<SettingRow>();

            // Parachutes
            if (scan.StockChuteStages.Count > 0)
            {
                int limit = scan.StockChuteStages.Min();
                rows.Add(new SettingRow("DeployChutes", cur.DeployChutes, true, $"{scan.StockChuteStages.Count} stock parachute(s)"));
                rows.Add(new SettingRow("LimitChutesStage", cur.LimitChutesStage, limit, $"lowest parachute stage is {limit}"));
            }
            else if (scan.RealChuteStages.Count > 0)
            {
                rows.Add(new SettingRow("DeployChutes", cur.DeployChutes, false,
                    "only RealChute parachutes: MechJeb 2.15.4 deploys stock ModuleParachute only"));
                rows.Add(RuleUtil.Keep("LimitChutesStage", cur.LimitChutesStage, "no stock parachutes"));
            }
            else
            {
                rows.Add(new SettingRow("DeployChutes", cur.DeployChutes, false, "no parachutes"));
                rows.Add(RuleUtil.Keep("LimitChutesStage", cur.LimitChutesStage, "no parachutes"));
            }

            // Landing gear / legs
            if (scan.GearStages.Count > 0)
            {
                int limit = scan.GearStages.Select(s => s < 0 ? 0 : s).Min();
                rows.Add(new SettingRow("DeployGears", cur.DeployGears, true, $"{scan.GearStages.Count} deployable gear/leg part(s)"));
                rows.Add(new SettingRow("LimitGearsStage", cur.LimitGearsStage, limit, $"lowest gear stage is {limit}"));
            }
            else
            {
                rows.Add(new SettingRow("DeployGears", cur.DeployGears, false, "no deployable landing gear"));
                rows.Add(RuleUtil.Keep("LimitGearsStage", cur.LimitGearsStage, "no deployable landing gear"));
            }

            rows.Add(new SettingRow("TouchdownSpeed", cur.TouchdownSpeed, touchdownSpeed, "touchdown speed constant from this window"));
            return rows;
        }
    }
}
