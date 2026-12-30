using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using System.IO;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using HarmonyLib;
using UnityEngine;

[assembly: AssemblyVersion("1.0.7.0")]
[assembly: AssemblyFileVersion("1.0.7.0")]
[assembly: AssemblyInformationalVersion("1.0.7")]

namespace DroneCoverage
{
    [BepInPlugin(Guid, "BUG_DroneCoverage", "1.0.7")]
    public class Plugin : BaseUnityPlugin
    {
        public const string Guid = "bug.dsp.dronecoverage";
        static GameData appliedFor;
        static int appliedPlanetId;
        static float nextTick, nextCfgCheck;
        ConfigEntry<bool> reset;
        DateTime cfgTime;
        Harmony harmony;

        void Awake()
        {
            Coverage.Log = Logger;
            var language = Config.Bind("General", "Language", Language.English, "Language of the upgrades' texts: English, Chinese or Turkish.");
            Lang.Current = language.Value;
            language.SettingChanged += (_, __) => { Lang.Current = language.Value; Coverage.Retitle(); };
            reset = Config.Bind("Reset", "ResetResearch", false,
                "Set to true to reset the Drone Coverage upgrades of the running (or next loaded) game to stage 0, so they can be researched again. Spent cubes are not refunded. Turns itself back off.");
            Coverage.MechaEnergy = Config.Bind("Energy", "MechaDroneEnergy", 1f, new ConfigDescription(
                "How much of the game's energy cost the mecha's drones pay for flying and repairing: 1 = the game's own cost, 0.5 = half, 0 = free. Battlefield analysis bases are not affected.",
                new AcceptableValueRange<float>(0f, 1f)));
            Coverage.SyncEnergyScale();
            Coverage.MechaEnergy.SettingChanged += (_, __) => Coverage.SyncEnergyScale();
            cfgTime = CfgTime();
            harmony = new Harmony(Guid);
            harmony.PatchAll(typeof(Coverage));
        }

        void OnDestroy()
        {
            harmony?.UnpatchSelf();
            harmony = null;
            appliedFor = null;
        }

        DateTime CfgTime()
        {
            try { return File.GetLastWriteTimeUtc(Config.ConfigFilePath); } catch { return default; }
        }

        void Update()
        {
            if (!GameMain.isRunning || GameMain.data == null || DSPGame.IsMenuDemo || GameMain.isLoading)
            {
                if (!GameMain.isRunning || GameMain.data == null) appliedFor = null;
                return;
            }
            // Every second also catches other mods (Multifunction's build area field) and newly built battle bases.
            // Planet changes apply at once so gas giant coverage updates on arrival and departure.
            int planetId = GameMain.localPlanet?.id ?? 0;
            float now = Time.unscaledTime;
            if (!Coverage.Dirty && appliedFor == GameMain.data && appliedPlanetId == planetId && now < nextTick) return;
            nextTick = now + 1f;
            if (now >= nextCfgCheck)
            {
                nextCfgCheck = now + 2f;
                var t = CfgTime();
                if (t != cfgTime)  // edited in the mod manager while the game runs
                {
                    cfgTime = t;
                    Config.Reload();
                    Coverage.SyncEnergyScale();
                }
            }
            if (reset.Value && GameMain.history != null)
            {
                Coverage.ResetResearch(GameMain.history);
                reset.Value = false;  // saves the file
                cfgTime = CfgTime();
            }
            Coverage.Dirty = false;
            appliedFor = GameMain.data;
            appliedPlanetId = planetId;
            Coverage.Apply();
        }
    }

    // Ten upgrade stages on the upgrade page; each widens the area the construction and repair drones of the
    // mecha and of battlefield analysis bases cover. Stage 10 covers the whole planet.
    // Whatever range is set when the mod first sees it (vanilla 80 m, or another mod's value) is the base it scales;
    // saves always get that base back, so removing the mod leaves the game's own ranges.
    public static class Coverage
    {
        public const int MaxStage = 10, Base = 9350;  // tech ids Base+1.. (DeliveryItemChain uses 9311-9336)
        public const float Step = 0.25f, PlanetWide = 10000f, GasPlanetWide = 50000f;  // stage 9 = x3.25; gas giants get an extra-high planet-wide limit

        const string Name = "Drone Coverage";
        const string Desc = "Widens the area the construction and repair drones of the mecha and of battlefield analysis bases cover, by 25% of the original range per stage. Stage 10 lets them work across the whole planet.";
        const string Conclusion = "Construction and repair drones cover a wider area.";
        const string LastName = "Drone Coverage: Planet-wide";
        const string LastConclusion = "Construction and repair drones now cover the whole planet.";

        internal static ManualLogSource Log;
        public static TechProto[] Tiers;  // null until the tech table is built
        public static volatile bool Dirty;  // labs unlock on worker threads; ranges are applied on the main thread

        public static float Range(float baseRange, int stage) => Range(baseRange, stage, null);

        public static float Range(float baseRange, int stage, PlanetData planet)
        {
            if (baseRange <= 0f || stage <= 0) return baseRange;
            bool isGas = planet != null && planet.type == EPlanetType.Gas;
            float radius = planet != null ? planet.realRadius : 0f;
            if (stage >= MaxStage)
            {
                float wide = Math.Max(isGas ? GasPlanetWide : PlanetWide, radius * 4f + 2000f);
                return Math.Max(baseRange, wide);
            }
            float range = baseRange * (1f + Step * stage);
            if (isGas) range *= Math.Max(4f, radius / 200f);
            return Math.Max(baseRange, range);
        }

        // Blue cubes first, one more cube kind every two stages, all six on the last stage (as DeliveryItemChain).
        public static int Cubes(int stage) => stage >= MaxStage ? 6 : stage == MaxStage - 1 ? 5 : (stage + 1) / 2;

        public static List<int[]> TierRanges()
        {
            var tiers = new List<int[]>();
            for (int s = 1; s <= MaxStage; s++)
            {
                if (tiers.Count > 0 && Cubes(tiers[tiers.Count - 1][0]) == Cubes(s)) tiers[tiers.Count - 1][1] = s;
                else tiers.Add(new[] { s, s });
            }
            return tiers;
        }

        public static int Done(Func<int, TechState?> state)
        {
            int done = 0;
            if (Tiers == null) return done;
            foreach (var p in Tiers)
            {
                var s = state(p.ID);
                if (s == null) continue;
                if (s.Value.unlocked) done = Math.Max(done, p.MaxLevel);
                else if (s.Value.curLevel > p.Level) done = Math.Max(done, s.Value.curLevel - 1);  // a fresh tier sits at its first level
            }
            return done;
        }

        public static int Stage
        {
            get
            {
                var states = GameMain.history?.techStates;
                return Done(id => states != null && states.TryGetValue(id, out var s) ? s : (TechState?)null);
            }
        }

        // Base (first seen or set by someone else) and the value we last wrote, per mecha / construction module.
        public class Scaled { public float Base = -1f, Set = -1f; }
        static readonly ConditionalWeakTable<object, Scaled> scaled = new ConditionalWeakTable<object, Scaled>();

        public static float Raise(object owner, float current, int stage) => Raise(owner, current, stage, null);

        public static float Raise(object owner, float current, int stage, PlanetData planet)
        {
            var s = scaled.GetOrCreateValue(owner);
            if (s.Set < 0f || current != s.Set) s.Base = current;  // first sight, or changed outside this mod
            s.Set = Range(s.Base, stage, planet);
            return s.Set;
        }

        // The base to write into a save, when the live value is ours.
        public static bool SavedBase(object owner, float current, out float value)
        {
            value = current;
            if (!scaled.TryGetValue(owner, out var s) || s.Set < 0f || current != s.Set || s.Base == current) return false;
            value = s.Base;
            return true;
        }

        // Back to unresearched, as the game creates tech states for a new game; the ranges follow on the next Apply.
        public static void ResetResearch(GameHistoryData history)
        {
            if (Tiers == null || Tiers.Length == 0) { Log?.LogWarning("Reset skipped: upgrade techs are not registered"); return; }
            int before = Stage;
            for (int i = history.techQueue.Length - 1; i >= 0; i--)
            {
                int id = history.techQueue[i];
                if (id > Base && id <= Base + Tiers.Length) history.RemoveTechInQueue(i);
            }
            foreach (var p in Tiers)
                history.techStates[p.ID] = new TechState(false, p.Level, p.MaxLevel, 0L, p.GetHashNeeded(p.Level), 0);
            Dirty = true;
            Log?.LogInfo("Drone Coverage research reset: stage " + before + " -> " + Stage);
        }

        public static void Apply()
        {
            int stage = Stage;
            var player = GameMain.mainPlayer;
            var mecha = player?.mecha;
            if (mecha != null)
            {
                PlanetData localPlanet = player.planetData ?? player.factory?.planet;
                float want = Raise(mecha, mecha.buildArea, stage, localPlanet);
                if (want != mecha.buildArea)
                {
                    mecha.buildArea = want;
                    if (mecha.constructionModule != null) mecha.constructionModule.prebuildDistribution = null;  // sized by range on first use
                    mecha.buildLastSearchAstroId = 0;  // the drones search again at once with the new range
                    mecha.repairLastSearchAstroId = 0;
                    mecha.autoReconstructLastSearchAstroId = 0;
                }
            }

            var data = GameMain.data;
            if (data?.factories == null) return;
            for (int f = 0; f < data.factoryCount; f++)
            {
                var factory = data.factories[f];
                var cs = factory?.constructionSystem;
                var pool = cs?.constructionModules;
                if (pool?.buffer == null) continue;
                for (int i = 1; i < pool.cursor; i++)
                {
                    var m = pool.buffer[i];
                    if (m == null || m.id != i || m.entityId <= 0) continue;
                    float want = Raise(m, m.baseBuildRange, stage, factory.planet);
                    if (want == m.baseBuildRange) continue;
                    m.baseBuildRange = want;
                    m.prebuildDistribution = null;
                }
            }
        }

        // ---- Saves keep the base range ----

        [HarmonyPrefix, HarmonyPatch(typeof(Mecha), nameof(Mecha.Export))]
        static void MechaExportPrefix(Mecha __instance, out float __state)
        {
            __state = -1f;
            if (!SavedBase(__instance, __instance.buildArea, out float b)) return;
            __state = __instance.buildArea;
            __instance.buildArea = b;
        }

        [HarmonyFinalizer, HarmonyPatch(typeof(Mecha), nameof(Mecha.Export))]
        static void MechaExportRestore(Mecha __instance, float __state)
        {
            if (__state >= 0f) __instance.buildArea = __state;
        }

        [HarmonyPrefix, HarmonyPatch(typeof(ConstructionModuleComponent), nameof(ConstructionModuleComponent.Export))]
        static void ModuleExportPrefix(ConstructionModuleComponent __instance, out float __state)
        {
            __state = -1f;
            if (!SavedBase(__instance, __instance.baseBuildRange, out float b)) return;
            __state = __instance.baseBuildRange;
            __instance.baseBuildRange = b;
        }

        [HarmonyFinalizer, HarmonyPatch(typeof(ConstructionModuleComponent), nameof(ConstructionModuleComponent.Export))]
        static void ModuleExportRestore(ConstructionModuleComponent __instance, float __state)
        {
            if (__state >= 0f) __instance.baseBuildRange = __state;
        }

        [HarmonyPostfix, HarmonyPatch(typeof(GameHistoryData), nameof(GameHistoryData.NotifyTechUnlock))]
        static void Unlocked() => Dirty = true;

        // ---- Searches past the hash's 32 nearest buckets ----
        // The drones find targets through HashSystem, which hands out at most the 32 buckets nearest to the centre.
        // A wider range (or a planet larger than the 260 m hash sphere) would be cut there, so inside each drone search
        // we hand back only the buckets that actually hold a matching target (never walking all buildings/vegetation).

        enum SearchKind : byte { None = 0, BuildReady = 1, PlaceItem = 2, DestroyedPrebuild = 3, Repair = 4 }

        [ThreadStatic] static int searching;
        [ThreadStatic] static PlanetFactory searchFactory;
        [ThreadStatic] static SearchKind searchKind;
        [ThreadStatic] static PlanetFactory[] factoryStack;
        [ThreadStatic] static SearchKind[] kindStack;
        [ThreadStatic] static int searchDepth;
        [ThreadStatic] static bool[] bucketTaken;

        // Per-thread, per-tick snapshot of the active factory's prebuild buckets so dozens of BABs on the same planet
        // scan prebuildPool at most once per tick instead of repeating the full pool walk per base.
        [ThreadStatic] static PlanetFactory cacheFactory;
        [ThreadStatic] static long cacheTick;
        [ThreadStatic] static int cacheCursor;
        [ThreadStatic] static int cachePrebuildCount;
        [ThreadStatic] static int cacheBucketCount;
        [ThreadStatic] static bool buildCacheDirty;
        [ThreadStatic] static int[] cachedBuildBuckets, cachedPlaceBuckets, cachedDestroyedBuckets;
        [ThreadStatic] static int cachedBuildCount, cachedPlaceCount, cachedDestroyedCount;

        static void PushSearch(PlanetFactory factory, SearchKind kind, bool isMecha, out bool state)
        {
            if (isMecha) cacheTick = -1L;
            var fStack = factoryStack;
            var kStack = kindStack;
            if (fStack == null)
            {
                factoryStack = fStack = new PlanetFactory[4];
                kindStack = kStack = new SearchKind[4];
            }
            else if (searchDepth >= fStack.Length)
            {
                Array.Resize(ref fStack, fStack.Length * 2);
                Array.Resize(ref kStack, kStack.Length * 2);
                factoryStack = fStack;
                kindStack = kStack;
            }
            fStack[searchDepth] = searchFactory;
            kStack[searchDepth] = searchKind;
            searchDepth++;
            searchFactory = factory;
            searchKind = kind;
            searching++;
            state = true;
        }

        static void PopSearch(bool state)
        {
            if (!state) return;
            if (searching > 0) searching--;
            if (searchDepth > 0)
            {
                int idx = --searchDepth;
                searchFactory = factoryStack[idx];
                searchKind = kindStack[idx];
                factoryStack[idx] = null;
                kindStack[idx] = SearchKind.None;
            }
            else
            {
                searchFactory = null;
                searchKind = SearchKind.None;
            }
        }

        [HarmonyPrefix, HarmonyPatch(typeof(ConstructionModuleComponent), nameof(ConstructionModuleComponent.SearchBuildTargets))]
        static void BuildSearchEnter(ConstructionModuleComponent __instance, PlanetFactory factory, out bool __state) =>
            PushSearch(factory, SearchKind.BuildReady, __instance != null && __instance.entityId == 0, out __state);

        [HarmonyPrefix, HarmonyPatch(typeof(ConstructionModuleComponent), "PlaceItems")]
        static void PlaceSearchEnter(ConstructionModuleComponent __instance, PlanetFactory factory, out bool __state) =>
            PushSearch(factory, SearchKind.PlaceItem, __instance != null && __instance.entityId == 0, out __state);

        [HarmonyPrefix]
        [HarmonyPatch(typeof(ConstructionModuleComponent), nameof(ConstructionModuleComponent.SearchAutoReconstructTargets))]
        [HarmonyPatch(typeof(ConstructionModuleComponent), nameof(ConstructionModuleComponent.AutoReconstructAllInstantly))]
        static void ReconstructSearchEnter(ConstructionModuleComponent __instance, PlanetFactory factory, out bool __state) =>
            PushSearch(factory, SearchKind.DestroyedPrebuild, __instance != null && __instance.entityId == 0, out __state);

        [HarmonyPrefix, HarmonyPatch(typeof(ConstructionModuleComponent), nameof(ConstructionModuleComponent.SearchRepairTargets))]
        static void RepairSearchEnter(ConstructionModuleComponent __instance, PlanetFactory factory, out bool __state) =>
            PushSearch(factory, SearchKind.Repair, __instance != null && __instance.entityId == 0, out __state);

        [HarmonyFinalizer]
        [HarmonyPatch(typeof(ConstructionModuleComponent), nameof(ConstructionModuleComponent.SearchBuildTargets))]
        [HarmonyPatch(typeof(ConstructionModuleComponent), "PlaceItems")]
        [HarmonyPatch(typeof(ConstructionModuleComponent), nameof(ConstructionModuleComponent.SearchRepairTargets))]
        [HarmonyPatch(typeof(ConstructionModuleComponent), nameof(ConstructionModuleComponent.SearchAutoReconstructTargets))]
        [HarmonyPatch(typeof(ConstructionModuleComponent), nameof(ConstructionModuleComponent.AutoReconstructAllInstantly))]
        static void SearchLeave(bool __state) => PopSearch(__state);

        [HarmonyPrefix, HarmonyPatch(typeof(HashSystem), nameof(HashSystem.GetBucketIdxesInArea), typeof(Vector3), typeof(float))]
        static bool AllBuckets(HashSystem __instance, Vector3 center, float areaRadius)
        {
            if (searching == 0 || HashSystem.bucketMap == null) return true;
            if (!NeedsAll(center, areaRadius)) return true;
            int n = HashSystem.bucketCount;
            var active = __instance.activeBuckets;
            if (active == null || active.Length < n) return true;
            var factory = searchFactory;
            var kind = searchKind;
            if (factory != null && factory.hashSystemStatic == __instance)
            {
                if (kind == SearchKind.Repair)
                {
                    var stats = factory.constructionSystem?.constructStats;
                    var entities = factory.entityPool;
                    if (stats != null && entities != null)
                    {
                        __instance.activeBucketsCount = stats.count <= 0 || stats.buffer == null
                            ? 0
                            : RepairBuckets(stats.buffer, stats.cursor, stats.count, entities, n, active);
                        return false;
                    }
                }
                else if (factory.prebuildPool != null)
                {
                    int live = factory.prebuildCount;
                    if (live <= 0)
                    {
                        if (cacheFactory == factory) { cacheFactory = null; cacheTick = -1L; }
                        __instance.activeBucketsCount = 0;
                        return false;
                    }
                    __instance.activeBucketsCount = CachedPrebuildBuckets(factory, kind, live, n, active);
                    return false;
                }
            }
            for (int i = 0; i < n; i++) active[i] = i;
            __instance.activeBucketsCount = n;
            return false;
        }

        static bool[] EnsureTaken(int bucketCount)
        {
            var taken = bucketTaken;
            if (taken == null || taken.Length < bucketCount) bucketTaken = taken = new bool[bucketCount];
            return taken;
        }

        static int[] EnsureList(ref int[] buf, int bucketCount)
        {
            if (buf == null || buf.Length < bucketCount) buf = new int[bucketCount];
            return buf;
        }

        static int CachedPrebuildBuckets(PlanetFactory factory, SearchKind kind, int liveCount, int bucketCount, int[] active)
        {
            long tick = GameMain.gameTick;
            int cursor = factory.prebuildCursor;
            var pool = factory.prebuildPool;
            if (cacheFactory != factory || cacheTick != tick || cacheCursor != cursor || cachePrebuildCount != liveCount || cacheBucketCount != bucketCount)
            {
                var buildBuf = EnsureList(ref cachedBuildBuckets, bucketCount);
                var placeBuf = EnsureList(ref cachedPlaceBuckets, bucketCount);
                var destBuf = EnsureList(ref cachedDestroyedBuckets, bucketCount);
                ClassifyPrebuildBuckets(pool, cursor, liveCount, bucketCount, buildBuf, out cachedBuildCount, placeBuf, out cachedPlaceCount, destBuf, out cachedDestroyedCount);
                cacheFactory = factory;
                cacheTick = tick;
                cacheCursor = cursor;
                cachePrebuildCount = liveCount;
                cacheBucketCount = bucketCount;
                buildCacheDirty = false;
            }
            else if (kind == SearchKind.BuildReady && buildCacheDirty)
            {
                var buildBuf = EnsureList(ref cachedBuildBuckets, bucketCount);
                cachedBuildCount = BuildReadyBuckets(pool, cursor, liveCount, bucketCount, buildBuf);
                buildCacheDirty = false;
            }

            int[] src;
            int count;
            if (kind == SearchKind.BuildReady)
            {
                src = cachedBuildBuckets;
                count = cachedBuildCount;
            }
            else if (kind == SearchKind.PlaceItem)
            {
                src = cachedPlaceBuckets;
                count = cachedPlaceCount;
                // Placing an item on a prebuild can drop its itemRequired to 0 within the same tick, making it build-ready.
                if (count > 0) buildCacheDirty = true;
            }
            else
            {
                src = cachedDestroyedBuckets;
                count = cachedDestroyedCount;
                // ReconstructTargetFinally clears isDestroyed and may change itemRequired within the same tick.
                if (count > 0) cacheTick = -1L;
            }
            if (count > 0) Array.Copy(src, 0, active, 0, count);
            return count;
        }

        static void ClassifyPrebuildBuckets(PrebuildData[] pool, int cursor, int liveCount, int bucketCount,
            int[] buildOut, out int buildCount, int[] placeOut, out int placeCount, int[] destroyedOut, out int destroyedCount)
        {
            buildCount = placeCount = destroyedCount = 0;
            if (pool == null || liveCount <= 0 || bucketCount <= 0 || cursor <= 1) return;
            var taken = EnsureTaken(bucketCount * 3);
            int placeOff = bucketCount, destOff = bucketCount * 2;
            int limit = Math.Min(cursor, pool.Length);
            int seen = 0;
            for (int i = 1; i < limit; i++)
            {
                ref PrebuildData p = ref pool[i];
                if (p.id != i) continue;
                int b = (int)((uint)p.hashAddress >> 22);
                if (b >= 0 && b < bucketCount)
                {
                    if (p.itemRequired <= 0 && !p.builderLaunched && !taken[b])
                    {
                        taken[b] = true;
                        buildOut[buildCount++] = b;
                    }
                    if (p.isDestroyed)
                    {
                        if (!taken[destOff + b])
                        {
                            taken[destOff + b] = true;
                            destroyedOut[destroyedCount++] = b;
                        }
                    }
                    else if (p.itemRequired != 0 && !taken[placeOff + b])
                    {
                        taken[placeOff + b] = true;
                        placeOut[placeCount++] = b;
                    }
                }
                if (++seen >= liveCount) break;
            }
            for (int k = 0; k < buildCount; k++) taken[buildOut[k]] = false;
            for (int k = 0; k < placeCount; k++) taken[placeOff + placeOut[k]] = false;
            for (int k = 0; k < destroyedCount; k++) taken[destOff + destroyedOut[k]] = false;
        }

        /// <summary>Each bucket that holds a live prebuild, once (the bucket is the top bits of its hash address)</summary>
        public static int PrebuildBuckets(PrebuildData[] pool, int cursor, int bucketCount, int[] active)
        {
            if (pool == null || bucketCount <= 0 || cursor <= 1) return 0;
            var taken = EnsureTaken(bucketCount);
            int limit = Math.Min(cursor, pool.Length);
            int count = 0;
            for (int i = 1; i < limit; i++)
            {
                if (pool[i].id != i) continue;
                int b = (int)((uint)pool[i].hashAddress >> 22);
                if (b < 0 || b >= bucketCount || taken[b]) continue;
                taken[b] = true;
                active[count++] = b;
            }
            for (int k = 0; k < count; k++) taken[active[k]] = false;
            return count;
        }

        /// <summary>Each bucket holding a live prebuild ready for a construction drone (itemRequired &lt;= 0 and not yet launched).</summary>
        public static int BuildReadyBuckets(PrebuildData[] pool, int cursor, int liveCount, int bucketCount, int[] active)
        {
            if (pool == null || liveCount <= 0 || bucketCount <= 0 || cursor <= 1) return 0;
            var taken = EnsureTaken(bucketCount);
            int limit = Math.Min(cursor, pool.Length);
            int count = 0, seen = 0;
            for (int i = 1; i < limit; i++)
            {
                ref PrebuildData p = ref pool[i];
                if (p.id != i) continue;
                if (p.itemRequired <= 0 && !p.builderLaunched)
                {
                    int b = (int)((uint)p.hashAddress >> 22);
                    if (b >= 0 && b < bucketCount && !taken[b])
                    {
                        taken[b] = true;
                        active[count++] = b;
                    }
                }
                if (++seen >= liveCount) break;
            }
            for (int k = 0; k < count; k++) taken[active[k]] = false;
            return count;
        }

        /// <summary>Each bucket holding a non-destroyed live prebuild still waiting for items.</summary>
        public static int PlaceItemBuckets(PrebuildData[] pool, int cursor, int liveCount, int bucketCount, int[] active)
        {
            if (pool == null || liveCount <= 0 || bucketCount <= 0 || cursor <= 1) return 0;
            var taken = EnsureTaken(bucketCount);
            int limit = Math.Min(cursor, pool.Length);
            int count = 0, seen = 0;
            for (int i = 1; i < limit; i++)
            {
                ref PrebuildData p = ref pool[i];
                if (p.id != i) continue;
                if (!p.isDestroyed && p.itemRequired != 0)
                {
                    int b = (int)((uint)p.hashAddress >> 22);
                    if (b >= 0 && b < bucketCount && !taken[b])
                    {
                        taken[b] = true;
                        active[count++] = b;
                    }
                }
                if (++seen >= liveCount) break;
            }
            for (int k = 0; k < count; k++) taken[active[k]] = false;
            return count;
        }

        /// <summary>Each bucket holding a destroyed prebuild awaiting auto-reconstruction.</summary>
        public static int DestroyedPrebuildBuckets(PrebuildData[] pool, int cursor, int liveCount, int bucketCount, int[] active)
        {
            if (pool == null || liveCount <= 0 || bucketCount <= 0 || cursor <= 1) return 0;
            var taken = EnsureTaken(bucketCount);
            int limit = Math.Min(cursor, pool.Length);
            int count = 0, seen = 0;
            for (int i = 1; i < limit; i++)
            {
                ref PrebuildData p = ref pool[i];
                if (p.id != i) continue;
                if (p.isDestroyed)
                {
                    int b = (int)((uint)p.hashAddress >> 22);
                    if (b >= 0 && b < bucketCount && !taken[b])
                    {
                        taken[b] = true;
                        active[count++] = b;
                    }
                }
                if (++seen >= liveCount) break;
            }
            for (int k = 0; k < count; k++) taken[active[k]] = false;
            return count;
        }

        /// <summary>Each bucket holding a damaged entity tracked in constructionSystem.constructStats.</summary>
        public static int RepairBuckets(ConstructStat[] stats, int cursor, int liveCount, EntityData[] entities, int bucketCount, int[] active)
        {
            if (stats == null || entities == null || liveCount <= 0 || bucketCount <= 0 || cursor <= 1) return 0;
            var taken = EnsureTaken(bucketCount);
            int limit = Math.Min(cursor, stats.Length);
            int count = 0, seen = 0;
            for (int k = 1; k < limit; k++)
            {
                ref ConstructStat s = ref stats[k];
                if (s.id != k) continue;
                int eid = s.entityId;
                if (eid > 0 && eid < entities.Length && entities[eid].id == eid)
                {
                    int b = (int)((uint)entities[eid].hashAddress >> 22);
                    if (b >= 0 && b < bucketCount && !taken[b])
                    {
                        taken[b] = true;
                        active[count++] = b;
                    }
                }
                if (++seen >= liveCount) break;
            }
            for (int k = 0; k < count; k++) taken[active[k]] = false;
            return count;
        }

        // Same cell lookup as the game; the 32 cells are sorted by distance, so if the last is still in range more may be.
        // HashSystem.bucketMap only covers the vanilla R = 200 m sphere inside [-270, 270]^3: on gas giants and large planets,
        // distances to R = 200 buckets are invalid (or clamp to the box face), so targeted active buckets are used instead.
        public static bool NeedsAll(Vector3 center, float areaRadius)
        {
            if (areaRadius <= 0f) return false;
            if (center.sqrMagnitude > 260f * 260f) return true;
            var map = HashSystem.bucketMap;
            if (map == null) return true;
            float size = HashSystem.cellSize;
            if (size <= 0f) return true;
            int x = Mathf.Clamp((int)((center.x + 270f) / size), 0, 99);
            int y = Mathf.Clamp((int)((center.y + 270f) / size), 0, 99);
            int z = Mathf.Clamp((int)((center.z + 270f) / size), 0, 99);
            int cell = (z * 10000 + y * 100 + x) << 5;
            return cell + 31 >= map.Length || map[cell + 31].dist <= areaRadius;
        }

        // ---- Targets held by bases that cannot launch ----
        // The game gives each prebuild / repair target to the module that values it most (a base gets 1.2x) and keeps it
        // there until that module launches a drone. A base without idle drones or launch energy holds it indefinitely,
        // and since the mecha only ever offers its nearest target, all mecha work stops behind it until the player walks
        // close enough to outbid the base. Planet-wide bases make that happen anywhere, so such holds are released.

        static bool BaseHasLaunchEnergy(ConstructionModuleComponent m, PlanetFactory factory)
        {
            var bases = factory.defenseSystem?.battleBases?.buffer;
            if (bases == null || m.battleBaseId <= 0 || m.battleBaseId >= bases.Length) return false;
            var b = bases[m.battleBaseId];
            return b != null && b.id == m.battleBaseId && b.energy >= Configs.freeMode.droneEjectEnergy;
        }

        public static bool CanLaunch(ConstructionSystem cs, int moduleId, bool build)
        {
            var buffer = cs.constructionModules?.buffer;
            if (buffer == null || moduleId <= 0 || moduleId >= buffer.Length) return false;
            var m = buffer[moduleId];
            return m != null && m.id == moduleId && m.droneEnabled && (build ? m.droneConstructEnabled : m.droneRepairEnabled)
                && m.droneIdleCount > 0 && BaseHasLaunchEnergy(m, cs.factory);
        }

        // A base that could not launch would only take the target back right after it was released.
        [HarmonyPrefix, HarmonyPatch(typeof(ConstructionModuleComponent), "PreLaunchDrone")]
        static bool BaseOffersOnlyWhenItCanLaunch(ConstructionModuleComponent __instance, PlanetFactory factory) =>
            __instance.entityId <= 0 || BaseHasLaunchEnergy(__instance, factory);

        [HarmonyPrefix, HarmonyPatch(typeof(ConstructionSystem), "DetermineLaunch")]
        static void ReleaseStuckTargets(ConstructionSystem __instance)
        {
            var factory = __instance.factory;
            if (factory == null) return;
            // Walks every prebuild and building of the planet: twice a second is enough for a hold that otherwise lasts minutes.
            if ((GameMain.gameTick + factory.index) % 30 != 0) return;
            int prebuildCount = factory.prebuildCount;
            if (prebuildCount > 0)
            {
                var pool = factory.prebuildPool;
                int limit = Math.Min(factory.prebuildCursor, pool.Length);
                int seen = 0;
                for (int i = 1; i < limit; i++)
                {
                    ref PrebuildData p = ref pool[i];
                    if (p.id != i) continue;
                    seen++;
                    if (p.builderModuleId > 0 && !p.builderLaunched && p.itemRequired == 0 && !CanLaunch(__instance, p.builderModuleId, true))
                    {
                        p.builderModuleId = 0;
                        p.builderValue = 0f;
                    }
                    if (seen >= prebuildCount) break;
                }
            }
            var stats = __instance.constructStats;
            if (stats?.buffer == null || stats.count <= 0) return;
            int statLimit = Math.Min(stats.cursor, stats.buffer.Length);
            int seenStats = 0;
            for (int k = 1; k < statLimit; k++)
            {
                ref ConstructStat s = ref stats.buffer[k];
                if (s.id != k) continue;
                seenStats++;
                if (s.repairerModuleId > 0 && s.repairerCount <= 0 && !CanLaunch(__instance, s.repairerModuleId, false))
                {
                    s.repairerModuleId = 0;
                    s.repairerValue = 0f;
                }
                if (seenStats >= stats.count) break;
            }
        }

        // ---- Mecha drone recall limits and long-range build value ----
        // The game calls a mecha repair drone back at 120 m (14400) and a construction drone back at 10000 m (100000000);
        // on large gas giants both limits fall short of the planet diameter. Both now follow mecha.buildArea.
        // In addition, GetBuildValue uses Pow(0.99999f, dist^2), which underflows to 0f past ~3224 m and makes
        // PreLaunchDrone abort before launching any drone across large gas giants.

        public static bool RepairReachPatched;
        public static bool BuildReachPatched;

        public static float RepairReach2(ConstructionSystem cs)
        {
            float r = cs?.player?.mecha?.buildArea ?? 0f;
            return Math.Max(14400f, r * r);
        }

        public static float BuildReach2(ConstructionSystem cs)
        {
            float r = cs?.player?.mecha?.buildArea ?? 0f;
            return Math.Max(100000000f, r * r);
        }

        public static float PositiveBuildValue(float value) => value > 0f ? value : 1e-30f;

        // Monotonic fallback when Pow(0.99999f, dist2) underflows past ~3224 m, preserving priority and nearest-first ordering.
        public static float PositiveBuildValue(float value, int dronePriority, float dist2)
        {
            if (value > 0f) return value;
            float weight = dronePriority == 1 ? 20f : dronePriority == 2 ? 0.1f : 1f;
            float d = dist2 > 0f && !float.IsNaN(dist2) && !float.IsInfinity(dist2) ? dist2 : 0f;
            float v = weight * (1e-28f / (1f + d * 1e-8f));
            return v > 1e-36f ? v : 1e-36f;
        }

        [HarmonyPostfix, HarmonyPatch(typeof(ConstructionModuleComponent), nameof(ConstructionModuleComponent.GetBuildValue))]
        static void BuildValueFloor(int dronePriority, float dist2, ref float __result) =>
            __result = PositiveBuildValue(__result, dronePriority, dist2);

        // The target list has room for 4 tasks per drone, all the game's own upgrades give. When something applies an upgrade
        // twice there are more: tasks land in the next drone's room, and a large blueprint runs past the end of the list.
        [HarmonyPrefix, HarmonyPatch(typeof(ConstructionModuleComponent), nameof(ConstructionModuleComponent.InsertBuildTarget))]
        static void TaskLimit(ref int movement) => movement = Math.Min(movement, 4);

        [HarmonyTranspiler, HarmonyPatch(typeof(ConstructionSystem), "UpdateDrones")]
        static IEnumerable<CodeInstruction> MechaRepairReach(IEnumerable<CodeInstruction> instructions)
        {
            var code = new List<CodeInstruction>(instructions);
            int repairAt = -1, repairFound = 0;
            int buildAt = -1, buildFound = 0;
            for (int i = 0; i < code.Count; i++)
            {
                if (code[i].opcode == OpCodes.Ldc_R4 && code[i].operand is float v)
                {
                    if (v == 14400f) { repairAt = i; repairFound++; }
                    else if (v == 100000000f) { buildAt = i; buildFound++; }
                }
            }
            // Replace higher index first so the lower index stays valid.
            var patches = new List<(int index, MethodInfo method, bool isRepair)>();
            if (repairFound == 1) patches.Add((repairAt, AccessTools.Method(typeof(Coverage), nameof(RepairReach2)), true));
            else Log?.LogWarning("Mecha repair drones keep the game's 120 m limit: the game's drone code changed");
            if (buildFound == 1) patches.Add((buildAt, AccessTools.Method(typeof(Coverage), nameof(BuildReach2)), false));
            else Log?.LogWarning("Mecha build drones keep the game's 10000 m limit: the game's drone code changed");
            patches.Sort((a, b) => b.index.CompareTo(a.index));
            foreach (var p in patches)
            {
                var old = code[p.index];
                code[p.index] = new CodeInstruction(OpCodes.Ldarg_0).MoveLabelsFrom(old);
                code.Insert(p.index + 1, new CodeInstruction(OpCodes.Call, p.method));
                if (p.isRepair) RepairReachPatched = true;
                else BuildReachPatched = true;
            }
            return code;
        }

        // ---- Mecha drone energy ----

        internal static ConfigEntry<float> MechaEnergy;
        static volatile float cachedEnergyScale = 1f;

        internal static void SyncEnergyScale() =>
            cachedEnergyScale = MechaEnergy == null ? 1f : Mathf.Clamp01(MechaEnergy.Value);

        public static double EnergyScale => MechaEnergy == null ? 1.0 : cachedEnergyScale;

        [HarmonyPrefix]
        [HarmonyPatch(typeof(DroneComponent), nameof(DroneComponent.InternalUpdate),
            new[] { typeof(CraftData), typeof(PlanetFactory), typeof(Vector3), typeof(float), typeof(float), typeof(double), typeof(double), typeof(double), typeof(double), typeof(float) },
            new[] { ArgumentType.Ref, ArgumentType.Normal, ArgumentType.Ref, ArgumentType.Normal, ArgumentType.Normal, ArgumentType.Ref, ArgumentType.Ref, ArgumentType.Normal, ArgumentType.Normal, ArgumentType.Out })]
        static void MechaDroneEnergy(ref double flyEnergyRate, ref double repairEnergyCost)
        {
            double s = EnergyScale;
            if (s == 1.0) return;
            flyEnergyRate *= s;
            repairEnergyCost *= s;
        }

        // ---- Upgrade techs ----

        [HarmonyPostfix, HarmonyPatch(typeof(VFPreload), "InvokeOnLoadWorkEnded")]
        [HarmonyAfter("me.xiaoye97.plugin.Dyson.LDBTool", "dsp.common-api.CommonAPI", "org.LoShin.GenesisBook", "bug.dsp.deliveryitemchain")]
        static void Register()
        {
            if (Tiers != null) return;
            try { Build(); }
            catch (Exception e) { Log?.LogError("Upgrade techs not added: " + e); Tiers = new TechProto[0]; }
        }

        static void Build()
        {
            var set = LDB.techs;
            var ranges = TierRanges();
            for (int t = 0; t < ranges.Count; t++)
                if (set.Exist(Base + t + 1))
                {
                    Log?.LogWarning("Tech ids " + (Base + 1) + "-" + (Base + ranges.Count) + " are taken by another mod (" + (Base + t + 1) + "), upgrades not added");
                    Tiers = new TechProto[0];
                    return;
                }
            int pre = MechaDroneTech();
            Layout(set.dataArray, out float x0, out float dx, out float y0);
            var tiers = new TechProto[ranges.Count];
            for (int t = 0; t < ranges.Count; t++)
            {
                int cubes = Cubes(ranges[t][0]);
                var items = new int[cubes];
                var points = new int[cubes];
                for (int c = 0; c < cubes; c++) { items[c] = TechProto.matrixIds[c]; points[c] = 20; }
                bool last = ranges[t][1] >= MaxStage;
                tiers[t] = new TechProto
                {
                    ID = Base + t + 1,
                    Name = last ? LastName : Name,
                    Desc = Desc,
                    Conclusion = last ? LastConclusion : Conclusion,
                    Published = true,
                    IsLabTech = true,
                    IconPath = "",
                    IconTag = "",
                    PreTechs = t == 0 ? new int[0] : new[] { tiers[t - 1].ID },
                    PreTechsImplicit = t == 0 && pre > 0 ? new[] { pre } : new int[0],
                    PreItem = new int[0],
                    Items = items,
                    ItemPoints = points,
                    HashNeeded = 0,
                    LevelCoef1 = last ? 240000 : 18000,  // 18000*(L + L^2): 36k at stage 1, 1.62M at stage 9; planet-wide 26.4M
                    LevelCoef2 = last ? 240000 : 18000,
                    Level = ranges[t][0],
                    MaxLevel = ranges[t][1],
                    UnlockRecipes = new int[0],
                    UnlockFunctions = new int[0],
                    UnlockValues = new double[0],
                    AddItems = new int[0],
                    AddItemCounts = new int[0],
                    PropertyOverrideItems = new int[0],
                    PropertyItemCounts = new int[0],
                    PropertyOverrideItemArray = new IDCNT[0],
                    Position = new Vector2(x0 + t * dx, y0),
                };
            }

            var old = set.dataArray;
            set.Init(old.Length + tiers.Length);
            Array.Copy(old, set.dataArray, old.Length);
            for (int i = 0; i < tiers.Length; i++) set.dataArray[old.Length + i] = tiers[i];
            var index = new Dictionary<int, int>();  // not OnAfterDeserialize: it resets every translated name to its key
            for (int i = 0; i < set.dataArray.Length; i++) index[set.dataArray[i].ID] = i;
            Traverse.Create(set).Field("dataIndices").SetValue(index);
            if (set.Select(tiers[0].ID) != tiers[0]) throw new InvalidOperationException("tech index not rebuilt");
            var sprite = LoadIcon("tech-coverage.png");
            foreach (var p in tiers) p.Preload();
            foreach (var p in tiers) { p.Preload2(); Traverse.Create(p).Field("_iconSprite").SetValue(sprite); }
            Tiers = tiers;
            Retitle();
            Log?.LogInfo("Added " + tiers.Length + " drone coverage upgrade techs (ids " + tiers[0].ID + "-" + tiers[tiers.Length - 1].ID + ")" + (sprite == null ? ", icon missing" : ""));
        }

        // Name, Desc and Conclusion keep the English texts; the game shows these.
        public static void Retitle()
        {
            if (Tiers == null) return;
            foreach (var p in Tiers)
            {
                p.name = Lang.T(p.Name);
                p.description = Lang.T(p.Desc);
                p.conclusion = Lang.T(p.Conclusion);
            }
        }

        // The upgrade that raises the mecha's construction drone count (unlock function 1), so the line opens with drones.
        static int MechaDroneTech()
        {
            int best = 0;
            foreach (var t in LDB.techs.dataArray)
                if (t?.UnlockFunctions != null && Array.IndexOf(t.UnlockFunctions, 1) >= 0 && (best == 0 || t.ID < best)) best = t.ID;
            return best;
        }

        // A new row under the lowest upgrade row, on the upgrade grid's own spacing and starting column (as DeliveryItemChain).
        public static void Layout(TechProto[] techs, out float x0, out float dx, out float y0)
        {
            float minY = float.MaxValue;
            var rowStart = new Dictionary<float, float>();
            var ys = new SortedSet<float>();
            var xs = new SortedSet<float>();
            foreach (var t in techs)
            {
                if (t == null || t.page != 1) continue;
                var p = t.Position;
                minY = Math.Min(minY, p.y);
                ys.Add(p.y);
                xs.Add(p.x);
                rowStart[p.y] = rowStart.TryGetValue(p.y, out float x) ? Math.Min(x, p.x) : p.x;
            }
            dx = CommonGap(xs, 4f);
            float dy = CommonGap(ys, 4f);
            x0 = Mode(rowStart.Values, 0f);
            y0 = (minY == float.MaxValue ? 0f : minY) - dy;
        }

        static float CommonGap(SortedSet<float> values, float fallback)
        {
            var gaps = new List<float>();
            float last = float.NaN;
            foreach (float v in values) { if (!float.IsNaN(last) && v - last > 0.5f) gaps.Add(v - last); last = v; }
            return Mode(gaps, fallback);
        }

        static float Mode(IEnumerable<float> values, float fallback)
        {
            var counts = new Dictionary<float, int>();
            float best = fallback;
            int most = 0;
            foreach (float v in values)
            {
                counts[v] = counts.TryGetValue(v, out int n) ? n + 1 : 1;
                if (counts[v] > most || counts[v] == most && v < best) { most = counts[v]; best = v; }
            }
            return best;
        }

        static Sprite LoadIcon(string name)
        {
            using (var s = typeof(Coverage).Assembly.GetManifestResourceStream(name))
            {
                if (s == null) return null;
                var bytes = new byte[s.Length];
                s.Read(bytes, 0, bytes.Length);
                var tex = new Texture2D(2, 2, TextureFormat.RGBA32, true);
                tex.LoadImage(bytes);
                return Sprite.Create(tex, new Rect(0, 0, tex.width, tex.height), new Vector2(0.5f, 0.5f));
            }
        }
    }
}
