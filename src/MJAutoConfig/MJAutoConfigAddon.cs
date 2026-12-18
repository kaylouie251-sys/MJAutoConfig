// Plugin entry: toolbar button, scan workflow, the Apply actions and the ascent lock.
// The ascent lock (on by default) scans the active vessel automatically and, about once a second,
// writes back any locked ascent setting that differs from the one-burn PVG proposal. Ascent settings are
// only touched while PVG is the ascent type selected in MechJeb; the type itself is never changed.
// It only writes setting values; it never engages, starts or arms an autopilot.
using System;
using System.Collections.Generic;
using System.Linq;
using KSP.UI.Screens;
using ToolbarControl_NS;
using UnityEngine;

namespace MJAutoConfig
{
    [KSPAddon(KSPAddon.Startup.MainMenu, true)]
    public class MJAutoConfigToolbarRegistration : MonoBehaviour
    {
        private void Start() => ToolbarControl.RegisterMod(MJAutoConfigAddon.ModNamespace, "MJ AutoConfig", false, true, false);
    }

    [KSPAddon(KSPAddon.Startup.Flight, false)]
    public class MJAutoConfigAddon : MonoBehaviour
    {
        public const string ModNamespace = "MJAutoConfig";
        private const float StatsTimeoutSeconds = 5f;

        public static void Log(string msg) => Debug.Log("[MJAutoConfig] " + msg);

        internal MechJebAdapter Adapter { get; private set; }
        internal ScanResult Scan { get; private set; }
        internal List<SettingRow> AscentRows { get; private set; }
        internal List<SettingRow> LandingRows { get; private set; }
        internal bool AscentEngaged { get; private set; }
        internal bool LandingEngaged { get; private set; }
        internal string Status { get; private set; } = "";
        internal bool OtherAscentTypeSelected { get; private set; }
        internal string TargetSummary { get; private set; }
        internal List<string> TargetWarnings { get; private set; } = new List<string>();
        internal double TouchdownSpeed = LandingRules.DefaultTouchdownSpeed;
        internal bool Scanning => _pendingUntil >= 0;

        // Ascent lock
        internal bool LockEnabled = true;
        internal string LockMessage { get; private set; } = "";
        internal bool LockHoldsPlan => Scan != null && Scan.Landed && Scan.StageStatsAvailable;
        private const float SettleSeconds = 3f;          // typed number fields: wait until they stop changing
        private const float AutoScanRetrySeconds = 5f;
        private const float PadRescanSeconds = 10f;
        private float _nextAutoScan, _nextPadRescan;
        private readonly Dictionary<string, object> _lockSeen = new Dictionary<string, object>();
        private readonly Dictionary<string, float> _lockSince = new Dictionary<string, float>();

        private ToolbarControl _toolbar;
        private ConfigWindow _window;
        private bool _visible;
        private float _pendingUntil = -1;
        private Guid _scannedVesselId;
        private LandingCurrent _landingCurrent;

        private void Start()
        {
            Adapter = new MechJebAdapter();
            if (!Adapter.CoreOk) Log("MechJeb not usable: " + string.Join(", ", Adapter.CoreMissing.ToArray()));
            _window = new ConfigWindow(this);
            _toolbar = gameObject.AddComponent<ToolbarControl>();
            // Opening the window only scans if there is no scan of this vessel yet, so a pad scan (and the
            // plan the lock holds from it) survives opening the window during the ascent.
            _toolbar.AddToAllToolbars(() => { _visible = true; if (!ScanMatchesActiveVessel && !Scanning) BeginScan(); }, () => _visible = false,
                ApplicationLauncher.AppScenes.FLIGHT, ModNamespace, "MJAutoConfigButton",
                "MJAutoConfig/Icons/MJAutoConfig_38", "MJAutoConfig/Icons/MJAutoConfig_24", "MJ AutoConfig");
        }

        private void OnDestroy()
        {
            if (_toolbar == null) return;
            _toolbar.OnDestroy();
            Destroy(_toolbar);
        }

        internal void Close() { _visible = false; _toolbar?.SetFalse(false); }

        private void OnGUI() { if (_visible) _window.Draw(); }

        private const float RefreshSeconds = 1f;
        private float _nextRefresh;

        private void Update()
        {
            try
            {
                if (Scanning) { PollScan(); return; }
                if (!_visible && !LockEnabled) return;
                Vessel v = FlightGlobals.ActiveVessel;
                if (v == null || !Adapter.CoreOk) return;
                float now = Time.realtimeSinceStartup;

                // Scan automatically: new scene, vessel switch, a pad scan made before MechJeb's stats were ready,
                // and every PadRescanSeconds while waiting on the pad (autopilot not engaged), so the plan always
                // matches the rocket as it stands.
                bool needScan = !ScanMatchesActiveVessel || (!Scan.StageStatsAvailable && v.LandedOrSplashed)
                                || (Scan.Landed && v.LandedOrSplashed && !AscentEngaged && now >= _nextPadRescan);
                if (needScan)
                {
                    if (now >= _nextAutoScan) { _nextAutoScan = now + AutoScanRetrySeconds; BeginScan(); }
                    return;
                }

                // About once a second: re-read MechJeb (so the preview follows what is typed into it), then lock.
                if (now < _nextRefresh) return;
                _nextRefresh = now + RefreshSeconds;
                object core = Adapter.GetCore(v);
                Evaluate(core);
                if (LockEnabled) EnforceLock(core, now);
            }
            catch (Exception e) { _pendingUntil = -1; Status = "Error: " + e.Message; Log("update failed: " + e); }
        }

        // Writes back locked ascent settings that differ from the proposal. Settings only, never engages anything.
        private void EnforceLock(object core, float now)
        {
            if (core == null || AscentRows == null || !Adapter.AscentOk) return;
            var due = new List<SettingRow>();
            foreach (SettingRow r in AscentRules.RowsToLock(AscentRows, LockHoldsPlan))
            {
                if (!_lockSeen.TryGetValue(r.Name, out object seen) || !SettingRow.ValuesEqual(seen, r.Current))
                {
                    _lockSeen[r.Name] = r.Current;
                    _lockSince[r.Name] = now;
                }
                if (AscentRules.LockImmediately(r) || now - _lockSince[r.Name] >= SettleSeconds) due.Add(r);
            }
            if (due.Count == 0) return;
            Adapter.ApplyAscent(core, due, "Lock");
            LockMessage = $"{DateTime.Now:HH:mm:ss} put back: " + string.Join(", ", due.Select(r => r.Name).ToArray());
            foreach (SettingRow r in due) { _lockSeen.Remove(r.Name); _lockSince.Remove(r.Name); }
            Evaluate(core);
        }

        /// <summary>True if the scan still belongs to the active vessel (Apply is refused otherwise).</summary>
        internal bool ScanMatchesActiveVessel =>
            Scan != null && FlightGlobals.ActiveVessel != null && FlightGlobals.ActiveVessel.id == _scannedVesselId;

        internal void BeginScan()
        {
            Vessel v = FlightGlobals.ActiveVessel;
            if (v == null) { Status = "No active vessel."; return; }
            object core = Adapter.GetCore(v);
            if (core == null) { Status = Adapter.CoreOk ? "No MechJeb on this vessel." : "MechJeb not available."; }
            Adapter.RequestStageStats(core);
            _pendingUntil = Time.realtimeSinceStartup + StatsTimeoutSeconds;
            Status = "Waiting for MechJeb stage stats...";
        }

        private void PollScan()
        {
            Vessel v = FlightGlobals.ActiveVessel;
            if (v == null) { _pendingUntil = -1; Status = "No active vessel."; return; }
            object core = Adapter.GetCore(v);
            Dictionary<int, StageStat> vac = Adapter.ReadStageStats(core, true, v.mainBody.GeeASL);
            bool timedOut = Time.realtimeSinceStartup > _pendingUntil;
            // Right after a scene load (revert, launch) MechJeb can still hold stage stats of the vessel as it was
            // before, e.g. the upper stage left in orbit. Only accept stats whose start mass matches this vessel.
            bool statsMatch = StatsMatchVessel(vac, v);
            if (!statsMatch && !timedOut) { Adapter.RequestStageStats(core); return; }

            _pendingUntil = -1;
            _nextPadRescan = Time.realtimeSinceStartup + PadRescanSeconds;
            if (!statsMatch && vac.Count > 0)
            {
                Log($"stage stats ignored: they start at {vac.Values.Max(s => s.StartMass):0.###} t, vessel is {v.GetTotalMass():0.###} t");
                vac = new Dictionary<int, StageStat>();
            }
            Dictionary<int, StageStat> atmo = statsMatch ? Adapter.ReadStageStats(core, false, v.mainBody.GeeASL) : new Dictionary<int, StageStat>();
            Scan = VesselScanner.Scan(v, vac, atmo);
            if (_scannedVesselId != v.id) { _lockSeen.Clear(); _lockSince.Clear(); }
            _scannedVesselId = v.id;
            Evaluate(core);
            Status = core == null ? "No MechJeb on this vessel: scan only."
                : Scan.StageStatsAvailable ? "Scan complete." : "Scan complete, but MechJeb stage stats were not available.";
        }

        /// <summary>True if MechJeb's heaviest stage start mass is within 5 % of the vessel's mass
        /// (with or without launch clamps, whichever is closer).</summary>
        private static bool StatsMatchVessel(Dictionary<int, StageStat> vac, Vessel v)
        {
            if (vac.Count == 0) return false;
            double statMass = vac.Values.Max(s => s.StartMass), withClamps = v.GetTotalMass();
            double noClamps = v.parts.Where(p => p.FindModuleImplementing<LaunchClamp>() == null)
                                     .Sum(p => (double)(p.mass + p.GetResourceMass()));
            bool Near(double m) => m > 0 && Math.Abs(statMass - m) <= 0.05 * m;
            return Near(withClamps) || Near(noClamps);
        }

        private void Evaluate(object core)
        {
            AscentCurrent asc = Adapter.ReadAscent(core);
            _landingCurrent = Adapter.ReadLanding(core);
            AscentRows = asc != null && Scan != null ? AscentRules.Evaluate(Scan, asc, Adapter.PvgValue) : null;
            OtherAscentTypeSelected = asc != null && asc.AscentTypeInteger != Adapter.PvgValue;
            TargetSummary = AscentRows != null ? AscentRules.TargetSummary(Scan, asc) : null;
            TargetWarnings = AscentRows != null ? AscentRules.CheckTarget(Scan, asc) : new List<string>();
            LandingRows = _landingCurrent != null && Scan != null ? LandingRules.Evaluate(Scan, _landingCurrent, TouchdownSpeed) : null;
            AscentEngaged = Adapter.AscentAutopilotEngaged(core);
            LandingEngaged = Adapter.LandingAutopilotEngaged(core);
        }

        internal void SetTouchdownSpeed(double value)
        {
            TouchdownSpeed = value;
            if (_landingCurrent != null && Scan != null) LandingRows = LandingRules.Evaluate(Scan, _landingCurrent, TouchdownSpeed);
        }

        internal void ApplyAscent() => ApplyGroup(true);
        internal void ApplyLanding() => ApplyGroup(false);

        // Writes setting values only. Never enables, engages or arms an autopilot.
        private void ApplyGroup(bool ascent)
        {
            try
            {
                if (!ScanMatchesActiveVessel) { Status = "Active vessel changed: Rescan first."; return; }
                object core = Adapter.GetCore(FlightGlobals.ActiveVessel);
                if (core == null) { Status = "MechJeb not found on the active vessel."; return; }
                Evaluate(core); // refresh current values and engaged state right before writing
                if (ascent ? AscentEngaged : LandingEngaged) { Status = "Autopilot is running: not applied."; return; }
                List<SettingRow> rows = ascent ? AscentRows : LandingRows;
                if (rows == null) { Status = "Nothing to apply."; return; }
                string group = ascent ? "Ascent" : "Landing";
                Log($"Apply {group} on '{FlightGlobals.ActiveVessel.vesselName}' (MechJeb {Adapter.MechJebFileVersion})");
                int n = ascent ? Adapter.ApplyAscent(core, rows) : Adapter.ApplyLanding(core, rows);
                Log($"Apply {group}: {n} setting(s) changed");
                Evaluate(core);
                Status = $"{group}: {n} setting(s) written. See KSP.log [MJAutoConfig].";
            }
            catch (Exception e) { Status = "Apply failed: " + e.Message; Log("apply failed: " + e); }
        }
    }
}
