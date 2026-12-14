// Pure data types shared by the scanner, the rules and the UI.
// No KSP / Unity / MechJeb types here, so the rules can be unit tested outside the game.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace MJAutoConfig
{
    /// <summary>One KSP stage (KSP numbering: the highest number fires first).</summary>
    public sealed class StageInfo
    {
        public int Stage;
        public double WetMass;     // t, vessel mass at stage start (MechJeb FuelStats.StartMass, vacuum sim)
        public double DryMass;     // t, vessel mass at stage burnout (MechJeb FuelStats.EndMass, vacuum sim)
        public double DeltaVVac;   // m/s
        public double DeltaVAtmo;  // m/s, at current altitude conditions
        public double TwrVac;      // start-of-stage TWR on the current body
        public double TwrAtmo;     // start-of-stage TWR on the current body, atmospheric sim
        public bool HasEngine;     // an engine is burning during this stage
        public bool SolidOnly;     // every engine burning during this stage is a solid motor
        public bool HasChute;      // stock ModuleParachute activated in this stage
        public bool HasRealChute;  // RealChute module activated in this stage
        public bool HasGear;       // deployable landing gear / legs in this stage
        public bool HasFairing;    // fairing in this stage
    }

    public sealed class ScanResult
    {
        public string VesselName = "";
        public string BodyName = "";
        public double BodyGeeASL;            // in g0
        public bool BodyHasAtmosphere;
        public double BodyAtmosphereDepth;   // m
        public double BodyRadius;            // m
        public double BodyGravParameter;     // m^3/s^2
        public double TotalMass;             // t
        public double LaunchLatitude;        // deg, vessel latitude at scan time
        public bool Landed;                  // PRELAUNCH or LANDED when scanned
        public bool StageStatsAvailable;     // MechJeb fuel flow results were read
        public bool HasFairings;
        public List<StageInfo> Stages = new List<StageInfo>(); // ordered by Stage, highest (first to fire) first

        // Raw part.inverseStage values, one entry per part, used by the landing rules.
        public List<int> StockChuteStages = new List<int>();
        public List<int> RealChuteStages = new List<int>();
        public List<int> GearStages = new List<int>();
    }

    /// <summary>Current MechJebModuleAscentSettings values as read through the adapter.</summary>
    public sealed class AscentCurrent
    {
        public int AscentTypeInteger;
        public double DesiredInclination;
        public bool UnguidedStagesFlag;
        public List<int> UnguidedStages = new List<int>();
        public int LastStage;
        public bool OptimizeStageFlag;
        public int OptimizeStageInternal;
        public bool CoastStageFlag;
        public int CoastStageInternal;
        public bool SkipCircularization;
        public bool Autostage;            // MechJeb field "_autostage"
        public bool StagingTriggerFlag;
        public double PitchStartVelocity;
        public double PitchRate;
        public bool LimitQaEnabled;
        public double DesiredOrbitAltitude; // m, target periapsis
        public double DesiredApoapsis;      // m, read only (0 or below periapsis = circular)
    }

    /// <summary>Current MechJebModuleLandingAutopilot values as read through the adapter.</summary>
    public sealed class LandingCurrent
    {
        public bool DeployChutes;
        public int LimitChutesStage;
        public bool DeployGears;
        public int LimitGearsStage;
        public double TouchdownSpeed;
    }

    /// <summary>One preview row: setting | current | proposed | reason. Name is the exact MechJeb field name.</summary>
    public sealed class SettingRow
    {
        public string Name;
        public object Current;
        public object Proposed;
        public string Reason;

        public SettingRow(string name, object current, object proposed, string reason)
        {
            Name = name; Current = current; Proposed = proposed; Reason = reason;
        }

        public bool Changed => !ValuesEqual(Current, Proposed);

        public static bool ValuesEqual(object a, object b)
        {
            if (a is double da && b is double db) return Math.Abs(da - db) < 1e-6;
            if (a is List<int> la && b is List<int> lb) return la.SequenceEqual(lb);
            return Equals(a, b);
        }

        public static string Format(object v)
        {
            switch (v)
            {
                case null: return "-";
                case double d: return d.ToString("0.###", CultureInfo.InvariantCulture);
                case bool b: return b ? "true" : "false";
                case List<int> l: return l.Count == 0 ? "(none)" : string.Join(",", l);
                default: return Convert.ToString(v, CultureInfo.InvariantCulture);
            }
        }
    }

    internal static class RuleUtil
    {
        public static SettingRow Keep(string name, object current, string reason) => new SettingRow(name, current, current, reason);
    }
}
