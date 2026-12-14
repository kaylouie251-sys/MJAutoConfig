// The ONLY place that touches MechJeb. Everything goes through cached reflection and is null-checked.
// Every type / member name below was confirmed against MechJeb2 2.15.4 (file version 2.15.4.0) with
// tools/MJDump (see tools/MJDump/dump_mj2.txt, dump_mjlib.txt, il_*.txt).
//
// This adapter only READS values, WRITES setting fields, and calls MechJebModuleStageStats.RequestUpdate()
// (which only fetches fuel-flow results / starts the stats simulation). It never enables, engages or arms
// any MechJeb module or autopilot.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Reflection;

namespace MJAutoConfig
{
    /// <summary>MechJeb fuel-flow result for one KSP stage (segments of the same stage are merged).</summary>
    internal sealed class StageStat
    {
        public int Stage;
        public double DeltaV, StartMass, EndMass, Thrust, StartTwr;
    }

    internal sealed class MechJebAdapter
    {
        public const string TargetVersion = "2.15.4";
        private const BindingFlags Inst = BindingFlags.Public | BindingFlags.Instance;
        private const BindingFlags Stat = BindingFlags.Public | BindingFlags.Static;

        public static readonly string[] AscentFieldNames =
        {
            "AscentTypeInteger", "DesiredInclination", "UnguidedStagesFlag", "UnguidedStagesInternal", "LastStage",
            "OptimizeStageFlag", "OptimizeStageInternal", "CoastStageFlag", "CoastStageInternal", "PitchStartVelocity",
            "PitchRate", "LimitQaEnabled", "DesiredOrbitAltitude", "SkipCircularization", "_autostage", "StagingTriggerFlag",
            "DesiredApoapsis" // read only: target orbit for the insertion-stage rule
        };
        public static readonly string[] LandingFieldNames =
        {
            "DeployChutes", "LimitChutesStage", "DeployGears", "LimitGearsStage", "TouchdownSpeed"
        };

        // Names of anything not found. The UI prints "MechJeb 2.15.4 field not found: <name>" for each.
        public readonly List<string> CoreMissing = new List<string>();
        public readonly List<string> AscentMissing = new List<string>();
        public readonly List<string> LandingMissing = new List<string>();
        public readonly List<string> StatsMissing = new List<string>();
        public string MechJebFileVersion = "?";
        public int PvgValue = -1;
        public string LastError;

        private MethodInfo _getMasterMechJeb;   // static MuMech.VesselExtensions.GetMasterMechJeb(Vessel)
        private MethodInfo _getComputerModule;  // MuMech.MechJebCore.GetComputerModule(string)
        private PropertyInfo _coreAscent;       // MuMech.MechJebCore.Ascent { get }
        private PropertyInfo _moduleEnabled;    // MuMech.ComputerModule.Enabled { get }

        private Type _edDoubleMult, _edInt, _edIntList;
        private PropertyInfo _edDoubleMultVal, _edIntVal, _edIntListText;
        private FieldInfo _edIntListVal;

        private readonly Dictionary<string, FieldInfo> _ascentFields = new Dictionary<string, FieldInfo>();
        private readonly Dictionary<string, FieldInfo> _landingFields = new Dictionary<string, FieldInfo>();

        private MethodInfo _requestUpdate;      // MuMech.MechJebModuleStageStats.RequestUpdate()
        private FieldInfo _vacStats, _atmoStats; // List<FuelStats>
        private FieldInfo _fsStage, _fsDeltaV, _fsStartMass, _fsEndMass, _fsThrust;
        private MethodInfo _fsStartTwr;         // FuelStats.StartTWR(double geeASL)

        public MechJebAdapter()
        {
            try { Resolve(); }
            catch (Exception e) { CoreMissing.Add("adapter init (" + e.GetType().Name + ": " + e.Message + ")"); }
        }

        public bool CoreOk => CoreMissing.Count == 0;
        public bool AscentOk => CoreOk && AscentMissing.Count == 0 && PvgValue >= 0;
        public bool LandingOk => CoreOk && LandingMissing.Count == 0;
        public bool StatsOk => CoreOk && StatsMissing.Count == 0;

        // ------------------------------------------------------------------ resolution
        private static Assembly FindAssembly(string name)
        {
            foreach (AssemblyLoader.LoadedAssembly la in AssemblyLoader.loadedAssemblies)
                if (la != null && la.assembly != null && la.assembly.GetName().Name == name) return la.assembly;
            return AppDomain.CurrentDomain.GetAssemblies().FirstOrDefault(a => a.GetName().Name == name);
        }

        private static Type T(Assembly asm, string fullName, List<string> missing)
        {
            Type t = asm?.GetType(fullName, false);
            if (t == null) missing.Add(fullName);
            return t;
        }

        private static MethodInfo M(Type t, string name, BindingFlags flags, Type[] args, List<string> missing)
        {
            MethodInfo m = t?.GetMethod(name, flags, null, args, null);
            if (m == null) missing.Add((t?.Name ?? "?") + "." + name);
            return m;
        }

        private static PropertyInfo P(Type t, string name, List<string> missing)
        {
            PropertyInfo p = t?.GetProperty(name, Inst);
            if (p == null) missing.Add((t?.Name ?? "?") + "." + name);
            return p;
        }

        private static FieldInfo F(Type t, string name, List<string> missing)
        {
            FieldInfo f = t?.GetField(name, Inst);
            if (f == null) missing.Add((t?.Name ?? "?") + "." + name);
            return f;
        }

        private void Resolve()
        {
            Assembly mj = FindAssembly("MechJeb2");
            if (mj == null) { CoreMissing.Add("MechJeb2 assembly"); return; }
            try { MechJebFileVersion = FileVersionInfo.GetVersionInfo(mj.Location).FileVersion ?? "?"; } catch { }
            Assembly lib = FindAssembly("MechJebLib");
            if (lib == null) StatsMissing.Add("MechJebLib assembly");

            Type core = T(mj, "MuMech.MechJebCore", CoreMissing);
            Type ext = T(mj, "MuMech.VesselExtensions", CoreMissing);
            Type cm = T(mj, "MuMech.ComputerModule", CoreMissing);
            _getMasterMechJeb = M(ext, "GetMasterMechJeb", Stat, new[] { typeof(Vessel) }, CoreMissing);
            _getComputerModule = M(core, "GetComputerModule", Inst, new[] { typeof(string) }, CoreMissing);
            _coreAscent = P(core, "Ascent", CoreMissing);
            _moduleEnabled = P(cm, "Enabled", CoreMissing);

            _edDoubleMult = T(mj, "MuMech.EditableDoubleMult", CoreMissing); // EditableDouble derives from it
            _edInt = T(mj, "MuMech.EditableInt", CoreMissing);
            _edIntList = T(mj, "MuMech.EditableIntList", CoreMissing);
            _edDoubleMultVal = P(_edDoubleMult, "Val", CoreMissing);
            _edIntVal = P(_edInt, "Val", CoreMissing);
            _edIntListText = P(_edIntList, "Text", CoreMissing);
            _edIntListVal = F(_edIntList, "Val", CoreMissing);

            Type ascentType = T(mj, "MuMech.AscentType", AscentMissing);
            if (ascentType != null && ascentType.IsEnum && Enum.GetNames(ascentType).Contains("PVG"))
                PvgValue = Convert.ToInt32(Enum.Parse(ascentType, "PVG"), CultureInfo.InvariantCulture);
            else if (ascentType != null) AscentMissing.Add("AscentType.PVG");

            Type asc = T(mj, "MuMech.MechJebModuleAscentSettings", AscentMissing);
            foreach (string n in AscentFieldNames) AddField(asc, n, _ascentFields, AscentMissing);
            Type land = T(mj, "MuMech.MechJebModuleLandingAutopilot", LandingMissing);
            foreach (string n in LandingFieldNames) AddField(land, n, _landingFields, LandingMissing);

            Type stats = T(mj, "MuMech.MechJebModuleStageStats", StatsMissing);
            _requestUpdate = M(stats, "RequestUpdate", Inst, Type.EmptyTypes, StatsMissing);
            _vacStats = F(stats, "VacStats", StatsMissing);
            _atmoStats = F(stats, "AtmoStats", StatsMissing);
            Type fs = T(lib, "MechJebLib.FuelFlowSimulation.FuelStats", StatsMissing);
            _fsStage = F(fs, "KSPStage", StatsMissing);
            _fsDeltaV = F(fs, "DeltaV", StatsMissing);
            _fsStartMass = F(fs, "StartMass", StatsMissing);
            _fsEndMass = F(fs, "EndMass", StatsMissing);
            _fsThrust = F(fs, "Thrust", StatsMissing);
            _fsStartTwr = M(fs, "StartTWR", Inst, new[] { typeof(double) }, StatsMissing);
        }

        private void AddField(Type t, string name, Dictionary<string, FieldInfo> dict, List<string> missing)
        {
            FieldInfo f = F(t, name, missing);
            if (f == null) return;
            Type ft = f.FieldType;
            bool supported = ft == typeof(bool) || ft == typeof(int) ||
                             (_edDoubleMult != null && _edDoubleMult.IsAssignableFrom(ft)) ||
                             (_edInt != null && _edInt.IsAssignableFrom(ft)) ||
                             (_edIntList != null && _edIntList.IsAssignableFrom(ft));
            if (supported) dict[name] = f;
            else missing.Add(name + " (unexpected type " + ft.Name + ")");
        }

        // ------------------------------------------------------------------ lookup
        /// <summary>MechJebCore of the vessel, or null.</summary>
        public object GetCore(Vessel v)
        {
            if (v == null || _getMasterMechJeb == null) return null;
            try { return _getMasterMechJeb.Invoke(null, new object[] { v }); }
            catch (Exception e) { LastError = "GetMasterMechJeb: " + Inner(e).Message; return null; }
        }

        private object GetModule(object core, string typeName)
        {
            if (core == null || _getComputerModule == null) return null;
            try { return _getComputerModule.Invoke(core, new object[] { typeName }); }
            catch (Exception e) { LastError = "GetComputerModule(" + typeName + "): " + Inner(e).Message; return null; }
        }

        private bool IsEnabled(object module)
        {
            if (module == null || _moduleEnabled == null) return false;
            try { return _moduleEnabled.GetValue(module, null) is bool b && b; } catch { return false; }
        }

        /// <summary>True while MechJeb's ascent autopilot is running (read-only check).</summary>
        public bool AscentAutopilotEngaged(object core)
        {
            if (core == null || _coreAscent == null) return false;
            try { return IsEnabled(_coreAscent.GetValue(core, null)); } catch { return false; }
        }

        /// <summary>True while MechJeb's landing autopilot is running (read-only check).</summary>
        public bool LandingAutopilotEngaged(object core) => IsEnabled(GetModule(core, "MechJebModuleLandingAutopilot"));

        // ------------------------------------------------------------------ stage stats
        /// <summary>Asks MechJeb's stage stats module for fresh results. Does not engage anything.</summary>
        public void RequestStageStats(object core)
        {
            if (!StatsOk) return;
            object m = GetModule(core, "MechJebModuleStageStats");
            if (m == null) return;
            try { _requestUpdate.Invoke(m, null); }
            catch (Exception e) { LastError = "StageStats.RequestUpdate: " + Inner(e).Message; }
        }

        public Dictionary<int, StageStat> ReadStageStats(object core, bool vacuum, double geeASL)
        {
            var result = new Dictionary<int, StageStat>();
            if (!StatsOk) return result;
            object m = GetModule(core, "MechJebModuleStageStats");
            if (m == null) return result;
            try
            {
                if (!((vacuum ? _vacStats : _atmoStats).GetValue(m) is System.Collections.IList list)) return result;
                var args = new object[] { geeASL };
                foreach (object seg in list)
                {
                    if (seg == null) continue;
                    int stage = (int)_fsStage.GetValue(seg);
                    double dv = (double)_fsDeltaV.GetValue(seg);
                    double start = (double)_fsStartMass.GetValue(seg);
                    double end = (double)_fsEndMass.GetValue(seg);
                    double thrust = (double)_fsThrust.GetValue(seg);
                    double twr = (double)_fsStartTwr.Invoke(seg, args);
                    if (!result.TryGetValue(stage, out StageStat s))
                    {
                        result[stage] = new StageStat { Stage = stage, DeltaV = dv, StartMass = start, EndMass = end, Thrust = thrust, StartTwr = twr };
                        continue;
                    }
                    // several segments in one KSP stage: sum dV, keep earliest start and latest end
                    s.DeltaV += dv;
                    if (start > s.StartMass) { s.StartMass = start; s.StartTwr = twr; }
                    if (end < s.EndMass) s.EndMass = end;
                    if (thrust > s.Thrust) s.Thrust = thrust;
                }
            }
            catch (Exception e) { LastError = "StageStats read: " + Inner(e).Message; result.Clear(); }
            return result;
        }

        // ------------------------------------------------------------------ read settings
        private object ReadValue(object module, FieldInfo f)
        {
            object raw = f.GetValue(module);
            if (f.FieldType == typeof(bool) || f.FieldType == typeof(int)) return raw;
            if (raw == null) return null;
            if (_edDoubleMult.IsInstanceOfType(raw)) return Convert.ToDouble(_edDoubleMultVal.GetValue(raw, null), CultureInfo.InvariantCulture);
            if (_edInt.IsInstanceOfType(raw)) return Convert.ToInt32(_edIntVal.GetValue(raw, null), CultureInfo.InvariantCulture);
            if (_edIntList.IsInstanceOfType(raw) && _edIntListVal.GetValue(raw) is IEnumerable<int> l) return new List<int>(l);
            return null;
        }

        private Dictionary<string, object> ReadAll(object module, Dictionary<string, FieldInfo> fields)
        {
            var d = new Dictionary<string, object>();
            foreach (KeyValuePair<string, FieldInfo> kv in fields) d[kv.Key] = ReadValue(module, kv.Value);
            return d;
        }

        private static TV Get<TV>(Dictionary<string, object> d, string key, TV fallback) =>
            d.TryGetValue(key, out object o) && o is TV v ? v : fallback;

        public AscentCurrent ReadAscent(object core)
        {
            if (!AscentOk) return null;
            object m = GetModule(core, "MechJebModuleAscentSettings");
            if (m == null) return null;
            try
            {
                Dictionary<string, object> d = ReadAll(m, _ascentFields);
                return new AscentCurrent
                {
                    AscentTypeInteger = Get(d, "AscentTypeInteger", 0),
                    DesiredInclination = Get(d, "DesiredInclination", 0.0),
                    UnguidedStagesFlag = Get(d, "UnguidedStagesFlag", false),
                    UnguidedStages = Get(d, "UnguidedStagesInternal", new List<int>()),
                    LastStage = Get(d, "LastStage", 0),
                    OptimizeStageFlag = Get(d, "OptimizeStageFlag", false),
                    OptimizeStageInternal = Get(d, "OptimizeStageInternal", -1),
                    CoastStageFlag = Get(d, "CoastStageFlag", false),
                    CoastStageInternal = Get(d, "CoastStageInternal", 0),
                    SkipCircularization = Get(d, "SkipCircularization", false),
                    Autostage = Get(d, "_autostage", false),
                    StagingTriggerFlag = Get(d, "StagingTriggerFlag", false),
                    PitchStartVelocity = Get(d, "PitchStartVelocity", 0.0),
                    PitchRate = Get(d, "PitchRate", 0.0),
                    LimitQaEnabled = Get(d, "LimitQaEnabled", false),
                    DesiredOrbitAltitude = Get(d, "DesiredOrbitAltitude", 0.0),
                    DesiredApoapsis = Get(d, "DesiredApoapsis", 0.0),
                };
            }
            catch (Exception e) { LastError = "read AscentSettings: " + Inner(e).Message; return null; }
        }

        public LandingCurrent ReadLanding(object core)
        {
            if (!LandingOk) return null;
            object m = GetModule(core, "MechJebModuleLandingAutopilot");
            if (m == null) return null;
            try
            {
                Dictionary<string, object> d = ReadAll(m, _landingFields);
                return new LandingCurrent
                {
                    DeployChutes = Get(d, "DeployChutes", false),
                    LimitChutesStage = Get(d, "LimitChutesStage", 0),
                    DeployGears = Get(d, "DeployGears", false),
                    LimitGearsStage = Get(d, "LimitGearsStage", 0),
                    TouchdownSpeed = Get(d, "TouchdownSpeed", 0.0),
                };
            }
            catch (Exception e) { LastError = "read LandingAutopilot: " + Inner(e).Message; return null; }
        }

        // ------------------------------------------------------------------ write settings
        public int ApplyAscent(object core, IEnumerable<SettingRow> rows, string group = "Ascent") =>
            AscentOk ? Apply(GetModule(core, "MechJebModuleAscentSettings"), group, _ascentFields, rows) : 0;

        public int ApplyLanding(object core, IEnumerable<SettingRow> rows) =>
            LandingOk ? Apply(GetModule(core, "MechJebModuleLandingAutopilot"), "Landing", _landingFields, rows) : 0;

        /// <summary>Writes the proposed value of each changed row. Only setting values; nothing is engaged.</summary>
        private int Apply(object module, string group, Dictionary<string, FieldInfo> fields, IEnumerable<SettingRow> rows)
        {
            if (module == null) { MJAutoConfigAddon.Log($"{group}: MechJeb module not found, nothing applied"); return 0; }
            int count = 0;
            foreach (SettingRow row in rows)
            {
                if (!row.Changed) continue;
                if (!fields.TryGetValue(row.Name, out FieldInfo f)) { MJAutoConfigAddon.Log($"{group}: {row.Name} skipped (field not found)"); continue; }
                try
                {
                    object before = ReadValue(module, f);
                    WriteValue(module, f, row.Proposed);
                    object after = ReadValue(module, f);
                    bool ok = SettingRow.ValuesEqual(after, row.Proposed);
                    MJAutoConfigAddon.Log($"{group}: {row.Name} {SettingRow.Format(before)} -> {SettingRow.Format(after)}" +
                                          (ok ? "" : $" (WARNING: wanted {SettingRow.Format(row.Proposed)})") + $" | {row.Reason}");
                    if (ok) count++;
                }
                catch (Exception e) { MJAutoConfigAddon.Log($"{group}: {row.Name} write failed: {Inner(e).Message}"); }
            }
            return count;
        }

        private void WriteValue(object module, FieldInfo f, object value)
        {
            if (f.FieldType == typeof(bool)) { f.SetValue(module, Convert.ToBoolean(value, CultureInfo.InvariantCulture)); return; }
            if (f.FieldType == typeof(int)) { f.SetValue(module, Convert.ToInt32(value, CultureInfo.InvariantCulture)); return; }
            object raw = f.GetValue(module);
            if (raw == null) throw new InvalidOperationException(f.Name + " is null");
            if (_edDoubleMult.IsInstanceOfType(raw)) _edDoubleMultVal.SetValue(raw, Convert.ToDouble(value, CultureInfo.InvariantCulture), null);
            else if (_edInt.IsInstanceOfType(raw)) _edIntVal.SetValue(raw, Convert.ToInt32(value, CultureInfo.InvariantCulture), null);
            else if (_edIntList.IsInstanceOfType(raw) && value is List<int> l)
                // EditableIntList.Text setter clears Val and re-parses "a,b,c" (confirmed in IL)
                _edIntListText.SetValue(raw, string.Join(",", l.Select(i => i.ToString(CultureInfo.InvariantCulture)).ToArray()), null);
            else throw new InvalidOperationException("unsupported type for " + f.Name);
        }

        private static Exception Inner(Exception e) => e is TargetInvocationException t && t.InnerException != null ? t.InnerException : e;
    }
}
