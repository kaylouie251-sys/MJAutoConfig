// IMGUI window (wrapped by ClickThroughBlocker): scan section, preview tables and buttons.
using System.Collections.Generic;
using System.Globalization;
using ClickThroughFix;
using UnityEngine;

namespace MJAutoConfig
{
    internal sealed class ConfigWindow
    {
        private static readonly CultureInfo Ci = CultureInfo.InvariantCulture;
        private readonly MJAutoConfigAddon _addon;
        private readonly int _id = "MJAutoConfigWindow".GetHashCode();
        private Rect _rect = new Rect(220, 100, 820, 640);
        private Vector2 _scroll;
        private string _touchdownText;
        private GUIStyle _red;

        public ConfigWindow(MJAutoConfigAddon addon)
        {
            _addon = addon;
            _touchdownText = addon.TouchdownSpeed.ToString("0.0##", Ci);
        }

        public void Draw()
        {
            _rect = ClickThruBlocker.GUILayoutWindow(_id, _rect, DrawContents, "MJ AutoConfig - MechJeb " + MechJebAdapter.TargetVersion);
        }

        private void DrawContents(int id)
        {
            if (_red == null) { _red = new GUIStyle(GUI.skin.label); _red.normal.textColor = new Color(1f, 0.45f, 0.4f); }
            MechJebAdapter a = _addon.Adapter;

            GUILayout.Label(_addon.Scanning ? "Scanning..." : _addon.Status);
            foreach (string n in a.CoreMissing) Missing(n);

            _scroll = GUILayout.BeginScrollView(_scroll, GUILayout.Width(800), GUILayout.Height(540));
            DrawScan(_addon.Scan, a);

            // ---- Ascent
            GUILayout.Space(8);
            GUILayout.Label("== Ascent (Primer Vector Guidance): one continuous burn into your MechJeb target orbit ==");
            GUILayout.Label("1. Type periapsis, apoapsis and inclination in MechJeb Ascent Guidance.  2. With the lock on, the ascent is set up automatically " +
                            "(Apply Ascent also fixes an unreachable inclination or an empty periapsis).  3. Engage the autopilot yourself.");
            foreach (string n in a.AscentMissing) Missing(n);
            if (a.PvgValue < 0 && a.AscentMissing.Count == 0) Missing("AscentType.PVG");
            bool lockOn = GUILayout.Toggle(_addon.LockEnabled, " Lock these settings while PVG is selected (puts them back about once a second)");
            if (lockOn != _addon.LockEnabled) { _addon.LockEnabled = lockOn; MJAutoConfigAddon.Log("Ascent lock " + (lockOn ? "ON" : "OFF")); }
            if (_addon.LockEnabled)
            {
                GUILayout.Label("Locked: " + string.Join(", ", AscentRules.LockedModeSettings) +
                                (_addon.LockHoldsPlan ? ", " + string.Join(", ", AscentRules.LockedPlanSettings) : "  (stage plan not held: scan on the launch pad)") +
                                ". Your Pe / Ap / inclination stay editable.");
                if (_addon.LockMessage.Length > 0) GUILayout.Label("Lock: " + _addon.LockMessage);
            }
            if (_addon.TargetSummary != null) GUILayout.Label(_addon.TargetSummary);
            foreach (string w in _addon.TargetWarnings) GUILayout.Label("! " + w, _red);
            if (_addon.OtherAscentTypeSelected)
                GUILayout.Label("PVG is not selected in MechJeb's Ascent Guidance: ascent settings are left alone.");
            else DrawRows(_addon.AscentRows);
            if (_addon.AscentEngaged) GUILayout.Label("Ascent autopilot is running: Apply Ascent disabled.", _red);
            bool canAscent = a.AscentOk && _addon.AscentRows != null && !_addon.AscentEngaged && _addon.ScanMatchesActiveVessel && !_addon.Scanning;
            GUI.enabled = canAscent;
            if (GUILayout.Button("Apply Ascent", GUILayout.Width(160))) _addon.ApplyAscent();
            GUI.enabled = true;

            // ---- Landing
            GUILayout.Space(8);
            GUILayout.Label("== Landing ==");
            foreach (string n in a.LandingMissing) Missing(n);
            GUILayout.BeginHorizontal();
            GUILayout.Label("Touchdown speed constant (m/s):", GUILayout.Width(220));
            string t = GUILayout.TextField(_touchdownText, GUILayout.Width(60));
            if (t != _touchdownText)
            {
                _touchdownText = t;
                if (double.TryParse(t, NumberStyles.Float, Ci, out double v) && v > 0 && v < 100) _addon.SetTouchdownSpeed(v);
            }
            GUILayout.EndHorizontal();
            DrawRows(_addon.LandingRows);
            if (_addon.LandingEngaged) GUILayout.Label("Landing autopilot is running: Apply Landing disabled.", _red);
            bool canLanding = a.LandingOk && _addon.LandingRows != null && !_addon.LandingEngaged && _addon.ScanMatchesActiveVessel && !_addon.Scanning;
            GUI.enabled = canLanding;
            if (GUILayout.Button("Apply Landing", GUILayout.Width(160))) _addon.ApplyLanding();
            GUI.enabled = true;
            GUILayout.EndScrollView();

            GUILayout.BeginHorizontal();
            GUI.enabled = !_addon.Scanning;
            if (GUILayout.Button("Rescan", GUILayout.Width(120))) _addon.BeginScan();
            GUI.enabled = true;
            GUILayout.FlexibleSpace();
            if (GUILayout.Button("Close", GUILayout.Width(80))) _addon.Close();
            GUILayout.EndHorizontal();
            GUI.DragWindow();
        }

        private void Missing(string name) => GUILayout.Label("MechJeb " + MechJebAdapter.TargetVersion + " field not found: " + name, _red);

        private void DrawScan(ScanResult s, MechJebAdapter a)
        {
            GUILayout.Label("== Scan ==");
            if (s == null) { GUILayout.Label("No scan yet."); return; }
            GUILayout.Label($"Vessel: {s.VesselName}   Body: {s.BodyName} (g {s.BodyGeeASL.ToString("0.00", Ci)}, atmosphere {(s.BodyHasAtmosphere ? (s.BodyAtmosphereDepth / 1000).ToString("0", Ci) + " km" : "none")})");
            GUILayout.Label($"Total mass: {s.TotalMass.ToString("0.###", Ci)} t   Launch latitude: {s.LaunchLatitude.ToString("0.###", Ci)} deg{(s.Landed ? "" : " (vessel not landed: current latitude)")}");
            GUILayout.Label($"Fairings: {(s.HasFairings ? "yes" : "no")}   Liftoff TWR: {AscentRules.LiftoffTwr(s).ToString("0.00", Ci)}   MechJeb stage stats: {(s.StageStatsAvailable ? "yes" : "NOT available")}   (MechJeb file version {a.MechJebFileVersion})");
            foreach (string n in a.StatsMissing) Missing(n);

            string[] head = { "Stage", "Wet t", "Dry t", "dV vac", "dV atm", "TWR vac", "TWR atm", "Engine", "Solid", "Chute", "RealChute", "Gear", "Fairing" };
            float[] w = { 45, 70, 70, 65, 65, 60, 60, 55, 45, 45, 70, 40, 55 };
            Row(head, w);
            foreach (StageInfo st in s.Stages)
                Row(new[]
                {
                    st.Stage.ToString(Ci), st.WetMass.ToString("0.###", Ci), st.DryMass.ToString("0.###", Ci),
                    st.DeltaVVac.ToString("0", Ci), st.DeltaVAtmo.ToString("0", Ci), st.TwrVac.ToString("0.00", Ci), st.TwrAtmo.ToString("0.00", Ci),
                    YN(st.HasEngine), YN(st.SolidOnly), YN(st.HasChute), YN(st.HasRealChute), YN(st.HasGear), YN(st.HasFairing)
                }, w);
        }

        private static string YN(bool b) => b ? "yes" : "";

        private static void Row(string[] cells, float[] widths)
        {
            GUILayout.BeginHorizontal();
            for (int i = 0; i < cells.Length; i++) GUILayout.Label(cells[i], GUILayout.Width(widths[i]));
            GUILayout.EndHorizontal();
        }

        private static readonly float[] RowWidths = { 170, 110, 110, 380 };

        private static void DrawRows(List<SettingRow> rows)
        {
            if (rows == null) { GUILayout.Label("No preview (MechJeb module not available or no scan)."); return; }
            Row(new[] { "setting", "current MechJeb value", "proposed value", "reason" }, RowWidths);
            Color prev = GUI.contentColor;
            foreach (SettingRow r in rows)
            {
                GUI.contentColor = r.Changed ? prev : Color.gray; // unchanged rows greyed out
                Row(new[] { r.Name, SettingRow.Format(r.Current), SettingRow.Format(r.Proposed), r.Reason }, RowWidths);
            }
            GUI.contentColor = prev;
        }
    }
}
