// Reads the active vessel (KSP API) and MechJeb's stage stats into a pure ScanResult.
using System.Collections.Generic;
using System.Linq;
using ModuleWheels;

namespace MJAutoConfig
{
    internal static class VesselScanner
    {
        // Matched by module class name so no hard reference to these mods is needed.
        private const string RealChuteModuleName = "RealChuteModule";                         // RealChute.RealChuteModule
        private static readonly string[] FairingModuleNames =
        {
            "ModuleProceduralFairing",        // stock
            "ModuleSimpleAdjustableFairing",  // SimpleAdjustableFairings.ModuleSimpleAdjustableFairing
        };

        private struct EngineInfo { public int Ignite, Drop; public bool Solid; }

        public static ScanResult Scan(Vessel v, Dictionary<int, StageStat> vac, Dictionary<int, StageStat> atmo)
        {
            CelestialBody body = v.mainBody;
            var r = new ScanResult
            {
                VesselName = v.vesselName,
                BodyName = body.bodyName,
                BodyGeeASL = body.GeeASL,
                BodyHasAtmosphere = body.atmosphere,
                BodyAtmosphereDepth = body.atmosphere ? body.atmosphereDepth : 0,
                BodyRadius = body.Radius,
                BodyGravParameter = body.gravParameter,
                TotalMass = v.GetTotalMass(),
                LaunchLatitude = v.latitude,
                Landed = v.situation == Vessel.Situations.PRELAUNCH || v.situation == Vessel.Situations.LANDED,
                StageStatsAvailable = vac != null && vac.Count > 0,
            };

            var engines = new List<EngineInfo>();
            var fairingStages = new List<int>();
            foreach (Part p in v.parts)
            {
                List<ModuleEngines> eng = p.FindModulesImplementing<ModuleEngines>();
                if (eng.Count > 0)
                    engines.Add(new EngineInfo { Ignite = p.inverseStage, Drop = DecoupleStage(p), Solid = eng.All(IsSolid) });

                if (p.FindModuleImplementing<ModuleParachute>() != null) r.StockChuteStages.Add(p.inverseStage);
                if (p.FindModuleImplementing<ModuleWheelDeployment>() != null) r.GearStages.Add(p.inverseStage);
                foreach (PartModule m in p.Modules)
                {
                    if (m == null) continue;
                    string n = m.GetType().Name;
                    if (n == RealChuteModuleName) { r.RealChuteStages.Add(p.inverseStage); break; }
                    if (FairingModuleNames.Contains(n)) { fairingStages.Add(p.inverseStage); break; }
                }
            }
            r.HasFairings = fairingStages.Count > 0;

            int maxStage = new[] { v.currentStage }
                .Concat(v.parts.Select(p => p.inverseStage))
                .Concat(vac?.Keys ?? Enumerable.Empty<int>())
                .Max();

            for (int s = maxStage; s >= 0; s--)
            {
                List<EngineInfo> burning = engines.Where(e => e.Ignite >= s && e.Drop < s).ToList();
                StageStat sv = null, sa = null;
                vac?.TryGetValue(s, out sv);
                atmo?.TryGetValue(s, out sa);
                var info = new StageInfo
                {
                    Stage = s,
                    WetMass = sv?.StartMass ?? 0,
                    DryMass = sv?.EndMass ?? 0,
                    DeltaVVac = sv?.DeltaV ?? 0,
                    DeltaVAtmo = sa?.DeltaV ?? 0,
                    TwrVac = sv?.StartTwr ?? 0,
                    TwrAtmo = sa?.StartTwr ?? 0,
                    HasEngine = r.StageStatsAvailable ? (sv != null && sv.Thrust > 0) : burning.Count > 0,
                    SolidOnly = burning.Count > 0 && burning.All(e => e.Solid),
                    HasChute = r.StockChuteStages.Contains(s),
                    HasRealChute = r.RealChuteStages.Contains(s),
                    HasGear = r.GearStages.Contains(s),
                    HasFairing = fairingStages.Contains(s),
                };
                bool interesting = sv != null || sa != null || info.HasEngine || info.HasChute || info.HasRealChute || info.HasGear || info.HasFairing;
                if (interesting) r.Stages.Add(info);
            }
            return r;
        }

        // Solid motor: burns only SolidFuel, or its throttle is locked (how KSP marks SRBs).
        private static bool IsSolid(ModuleEngines e) =>
            e.throttleLocked || (e.propellants.Count > 0 && e.propellants.All(pr => pr.name == "SolidFuel"));

        // Stage at which the part is dropped: inverseStage of the first decoupler found walking up the
        // part tree towards the root. -1 if it is never dropped. Assumes the root is at the top of the
        // stack (normally the command pod / probe core).
        private static int DecoupleStage(Part p)
        {
            for (Part q = p.parent; q != null; q = q.parent)
                if (q.FindModuleImplementing<ModuleDecouplerBase>() != null) return q.inverseStage;
            return -1;
        }
    }
}
