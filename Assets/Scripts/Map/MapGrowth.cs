using System;
using System.Collections.Generic;
using System.Linq;
using Game.Economy;
using Game.HexGrid;
using Game.Terrain;

namespace Game.Map
{
    // The HexMap owns the schedule and placements. Visibility and artwork cannot change them.
    internal sealed class MapGrowth
    {
        internal enum Kind { Human, Energy, Materials, Tech, Housing, Warehouse, Workshop }
        internal const int VariantCount = 4;
        private const int CitadelGroupsPerWave = 2;
        private const int Interval = 2, SlotCount = 12, TargetLimit = 2;
        private const float OuterSlotRadius = 0.53f, Clearance = 0.02f;
        private static readonly (float x, float z)[] Slots = CreateSlots();

        [Serializable] internal sealed class SavedState { public SavedSource[] Sources; }
        [Serializable] internal sealed class SavedSource
        {
            public HexCoord Hex;
            public int Waves, NextRound;
            public SavedPlacement[] Placements;
        }
        [Serializable] internal sealed class SavedPlacement
        {
            public HexCoord Target;
            public Kind Kind;
            public int Slot, Variant;
        }

        internal sealed class Decoration
        {
            internal readonly HexCoord Source, Target;
            internal readonly Kind Kind;
            internal readonly int Slot, Variant;
            internal readonly bool MirrorX;

            internal Decoration(HexCoord source, SavedPlacement placement, bool mirrorX = false)
            {
                Source = source;
                Target = placement.Target;
                Kind = placement.Kind;
                Slot = placement.Slot;
                Variant = placement.Variant;
                MirrorX = mirrorX;
            }

            internal SavedPlacement Capture() =>
                new SavedPlacement { Target = Target, Kind = Kind, Slot = Slot, Variant = Variant };
        }

        private sealed class Source
        {
            internal readonly BuildingData Building;
            internal readonly List<Decoration> Decorations = new List<Decoration>();
            internal int Waves, NextRound;

            internal Source(BuildingData building, int waves, int nextRound)
            { Building = building; Waves = waves; NextRound = nextRound; }
        }

        private readonly HexMap map;
        private readonly Dictionary<HexCoord, Source> sources = new Dictionary<HexCoord, Source>();
        private readonly Dictionary<HexCoord, List<Decoration>> targets = new Dictionary<HexCoord, List<Decoration>>();
        private readonly SortedDictionary<int, HashSet<HexCoord>> due = new SortedDictionary<int, HashSet<HexCoord>>();
        private ulong seed;
        private int round;

        internal MapGrowth(HexMap map) => this.map = map;
        internal event Action<Decoration, bool> Changed;
        internal IEnumerable<Decoration> Decorations => targets.Values.SelectMany(entries => entries);
        internal IReadOnlyList<Decoration> AtSource(HexCoord hex) =>
            sources.TryGetValue(hex, out var source) ? (IReadOnlyList<Decoration>)source.Decorations : Array.Empty<Decoration>();

        internal static bool IsExtraction(BuildingData building) =>
            building != null && !building.IsBase && !building.IsStartingCitadel && !building.HasTieredUnlock;
        private static bool IsSource(BuildingData building) => building != null && (building.IsStartingCitadel || IsExtraction(building));
        private static int WaveLimit(BuildingData building) => building.IsStartingCitadel ? 3 : 2;
        internal static bool IsCitadel(Kind kind) => kind >= Kind.Housing;
        internal static float Radius(Kind kind) => IsCitadel(kind) ? 0.31f : 0.26f;
        internal static (float x, float z) Offset(int slot) => Slots[slot];

        internal void EnsureStarted(string matchId, int currentRound)
        {
            if (round != 0)
                return;
            seed = Seed(matchId);
            round = Math.Max(1, currentRound);
            foreach (BuildingData building in BuildingRegistry.AllBuildings())
                if (IsSource(building))
                    AddSource(building, 0, round + Interval);
        }

        internal void Reset()
        {
            if (Changed != null)
                foreach (Decoration entry in Decorations)
                    VisionSystem.PublishAfterMutation(Changed, entry, false);
            sources.Clear();
            targets.Clear();
            due.Clear();
            round = 0;
        }

        // The registry publishes only after commit. Read the final occupant, including a
        // replacement, and leave any source whose identity survived (including capture) intact.
        internal void SiteChanged(HexCoord hex)
        {
            if (round == 0)
                return;
            BuildingData building = BuildingRegistry.FindAt(hex);
            if (sources.TryGetValue(hex, out var old))
            {
                if (ReferenceEquals(old.Building, building))
                {
                    if (IsExtraction(building))
                        for (int i = old.Decorations.Count - 1; i >= 0; i--)
                        {
                            var entry = old.Decorations[i];
                            if (building.CollectedAmount((ResourceType)entry.Kind) == 0)
                                Remove(entry);
                        }
                    return;
                }
                while (old.Decorations.Count > 0)
                    Remove(old.Decorations[old.Decorations.Count - 1]);
                if (due.TryGetValue(old.NextRound, out var bucket) && bucket.Remove(hex) && bucket.Count == 0)
                    due.Remove(old.NextRound);
                sources.Remove(hex);
            }
            if (building == null)
                return;
            if (targets.TryGetValue(hex, out var entries))
                while (entries.Count > 0)
                    Remove(entries[entries.Count - 1]);
            if (IsSource(building))
                AddSource(building, 0, round + Interval);
        }

        internal void AdvanceRound(int nextRound)
        {
            if (nextRound <= round)
                return;
            round = nextRound;
            while (due.Count > 0)
            {
                var next = due.First();
                if (next.Key > round)
                    return;
                due.Remove(next.Key);
                foreach (HexCoord hex in next.Value.OrderBy(h => h.Q).ThenBy(h => h.R))
                {
                    var source = sources[hex];
                    if (PlaceWave(source))
                        source.Waves++;
                    source.NextRound = source.Waves == WaveLimit(source.Building) ? 0 : round + Interval;
                    Schedule(hex, source.NextRound);
                }
            }
        }

        private bool PlaceWave(Source source)
        {
            var building = source.Building;
            var hex = building.Hex;
            var candidates = HexGridMath.Neighbors(hex).Where(target => map.TryGetTerrainAt(target, out var terrain)
                && IsEligibleTerrain(terrain) && BuildingRegistry.FindAt(target) == null && Occupancy(target) < TargetLimit).ToArray();
            if (candidates.Length == 0)
                return false;

            var random = new SandstormRandom(SandstormRandom.Mix(seed ^ CoordinateKey(hex))
                ^ SandstormRandom.Mix(((ulong)(uint)round << 32) | (uint)source.Waves));
            for (int i = candidates.Length - 1; i > 0; i--)
            {
                int j = random.Next(i + 1);
                (candidates[i], candidates[j]) = (candidates[j], candidates[i]);
            }
            if (building.IsStartingCitadel)
            {
                Kind district = CitadelKind(seed, hex, source.Waves);
                int placedGroups = 0;
                while (placedGroups < CitadelGroupsPerWave && Place(source, district, candidates, ref random))
                    placedGroups++;
                return placedGroups > 0;
            }

            if (!map.TryGetTerrainAt(hex, out var sourceTerrain))
                return false;
            var yield = HexResourceBonusRegistry.EffectiveYield(sourceTerrain, hex);
            bool placed = false;
            int first = (random.Next(4) + source.Waves) % 4;
            for (int i = 0; i < 4; i++)
            {
                var resource = (ResourceType)((i + first) % 4);
                if (building.CollectedAmount(resource) > 0 && yield.Get(resource) > 0)
                    placed |= Place(source, (Kind)resource, candidates, ref random);
            }
            return placed;
        }

        private bool Place(Source source, Kind kind, HexCoord[] candidates, ref SandstormRandom random)
        {
            int start = random.Next(SlotCount);
            int step = random.Next(2) == 0 ? 1 : SlotCount - 1;
            for (int occupancy = 0; occupancy < TargetLimit; occupancy++)
                foreach (var target in candidates)
                {
                    targets.TryGetValue(target, out var occupied);
                    if ((occupied?.Count ?? 0) != occupancy)
                        continue;
                    // Each citadel expands into different neighbouring hexes.
                    if (IsCitadel(kind) && occupied != null
                        && occupied.Exists(entry => entry.Source.Equals(source.Building.Hex)))
                        continue;
                    for (int i = 0; i < SlotCount; i++)
                    {
                        int slot = (start + i * step) % SlotCount;
                        if (!CanFit(kind, slot, occupied))
                            continue;
                        Add(source, new SavedPlacement { Target = target, Kind = kind, Slot = slot,
                            Variant = random.Next(VariantCount) });
                        return true;
                    }
                }
            return false;
        }

        private static bool IsEligibleTerrain(TerrainTypeEntry terrain) => terrain != null && !terrain.blocksGroundMovement
            && !string.Equals(terrain.terrainName, HexMap.CityRuinsTerrainName, StringComparison.OrdinalIgnoreCase)
            && !string.Equals(terrain.terrainName, "Mountains", StringComparison.OrdinalIgnoreCase)
            && terrain.contentKey != "terrain.desert.mountains" && terrain.contentKey != "terrain.arid.mountains";

        private int Occupancy(HexCoord target) => targets.TryGetValue(target, out var entries) ? entries.Count : 0;

        private static (float x, float z)[] CreateSlots()
        {
            var slots = new (float x, float z)[SlotCount];
            for (int i = 0; i < slots.Length; i++)
            {
                double angle = Math.PI * (i % 6 + (i < 6 ? 0 : 0.5)) / 3;
                float radius = i < 6 ? 0.40f : OuterSlotRadius;
                slots[i] = (radius * (float)Math.Cos(angle), radius * (float)Math.Sin(angle));
            }
            return slots;
        }

        private static bool CanFit(Kind kind, int slot, List<Decoration> occupied)
        {
            var point = Offset(slot);
            float radius = Radius(kind);
            // Reserve the map marker, the upper resource row and the lower coordinate label.
            if (Square(point.x) + Square(point.z) < Square(0.13f + radius)
                || (Math.Abs(point.z) > 0.32f && Math.Abs(point.x) < radius + 0.15f))
                return false;
            for (int i = 0; i < 6; i++)
            {
                var normal = Slots[i + 6];
                if ((point.x * normal.x + point.z * normal.z) / OuterSlotRadius + radius + Clearance > 0.8660254f)
                    return false;
            }
            if (occupied != null)
                foreach (Decoration entry in occupied)
                {
                    var other = Offset(entry.Slot);
                    if (Square(other.x - point.x) + Square(other.z - point.z) < Square(Radius(entry.Kind) + radius + Clearance))
                        return false;
                }
            return true;
        }

        private static float Square(float value) => value * value;

        private static ulong Seed(string matchId)
        {
            ulong value = 14695981039346656037UL;
            foreach (char letter in matchId ?? string.Empty)
                value = unchecked((value ^ letter) * 1099511628211UL);
            return value;
        }

        private static ulong CoordinateKey(HexCoord hex) => ((ulong)(uint)hex.Q << 32) | (uint)hex.R;
        internal static int MainArtVariant(string matchId, HexCoord hex) =>
            (int)(SandstormRandom.Mix(Seed(matchId) ^ CoordinateKey(hex)) % 3UL);

        internal static bool MainArtMirrored(string matchId, HexCoord hex) =>
            (SandstormRandom.Mix(Seed(matchId) ^ CoordinateKey(hex) ^ 0xA71D63851E4B965FUL) & 1UL) != 0;

        private static Kind CitadelKind(ulong seed, HexCoord hex, int wave)
        {
            int order = (int)(SandstormRandom.Mix(seed ^ CoordinateKey(hex)) % 6UL);
            return Kind.Housing + (order / 2 + (order % 2 == 0 ? wave : 3 - wave)) % 3;
        }

        private Source AddSource(BuildingData building, int waves, int nextRound)
        {
            var source = new Source(building, waves, nextRound);
            sources.Add(building.Hex, source);
            Schedule(building.Hex, nextRound);
            return source;
        }

        private void Schedule(HexCoord hex, int nextRound)
        {
            if (nextRound == 0)
                return;
            if (!due.TryGetValue(nextRound, out var bucket))
                due.Add(nextRound, bucket = new HashSet<HexCoord>());
            bucket.Add(hex);
        }

        private void Add(Source source, SavedPlacement place, bool publish = true)
        {
            HexCoord hex = source.Building.Hex;
            ulong artKey = (ulong)place.Slot | ((ulong)place.Kind << 4) | ((ulong)place.Variant << 8);
            ulong targetKey = SandstormRandom.Mix(CoordinateKey(place.Target) ^ (artKey << 48));
            bool mirror = (SandstormRandom.Mix(seed ^ CoordinateKey(hex) ^ targetKey) & 1UL) != 0;
            var entry = new Decoration(hex, place, mirror);
            source.Decorations.Add(entry);
            if (!targets.TryGetValue(entry.Target, out var entries))
                targets.Add(entry.Target, entries = new List<Decoration>(TargetLimit));
            entries.Add(entry);
            if (publish)
                VisionSystem.PublishAfterMutation(Changed, entry, true);
        }

        private void Remove(Decoration entry)
        {
            sources[entry.Source].Decorations.Remove(entry);
            var entries = targets[entry.Target];
            entries.Remove(entry);
            if (entries.Count == 0)
                targets.Remove(entry.Target);
            VisionSystem.PublishAfterMutation(Changed, entry, false);
        }

        internal SavedState Capture() => new SavedState
        {
            Sources = sources.OrderBy(x => x.Key.Q).ThenBy(x => x.Key.R).Select(pair => new SavedSource
            {
                Hex = pair.Key, Waves = pair.Value.Waves, NextRound = pair.Value.NextRound,
                Placements = pair.Value.Decorations.Select(entry => entry.Capture()).ToArray()
            }).ToArray()
        };

        internal static void Validate(SavedState saved, string matchId, int currentRound,
            IReadOnlyDictionary<HexCoord, BuildingData> buildings, IReadOnlyDictionary<HexCoord, TerrainTypeEntry> terrain)
        {
            if (saved?.Sources == null)
                throw new ArgumentException("Missing map growth.");
            var remaining = new HashSet<HexCoord>(buildings.Where(pair => IsSource(pair.Value)).Select(pair => pair.Key));
            var occupied = new Dictionary<HexCoord, List<Decoration>>();
            ulong seed = Seed(matchId);
            foreach (var source in saved.Sources)
            {
                if (source == null || !remaining.Remove(source.Hex))
                    throw new ArgumentException("Invalid or duplicate map growth source.");
                var building = buildings[source.Hex];
                bool citadel = building.IsStartingCitadel;
                int limit = WaveLimit(building);
                if (source.Waves < 0 || source.Waves > limit || source.Placements == null
                    || (source.Waves == limit ? source.NextRound != 0
                        : source.NextRound <= currentRound || source.NextRound > (long)currentRound + Interval)
                    || source.Placements.Length > source.Waves * (citadel ? CitadelGroupsPerWave : 4))
                    throw new ArgumentException("Invalid map growth schedule.");
                var counts = new int[7];
                foreach (var place in source.Placements)
                {
                    if (place == null || !Enum.IsDefined(typeof(Kind), place.Kind) || IsCitadel(place.Kind) != citadel
                        || place.Slot < 0 || place.Slot >= SlotCount || place.Variant < 0 || place.Variant >= VariantCount
                        || !terrain.TryGetValue(place.Target, out var targetTerrain) || !IsEligibleTerrain(targetTerrain)
                        || buildings.ContainsKey(place.Target) || HexGridMath.Distance(source.Hex, place.Target) != 1
                        || ++counts[(int)place.Kind] > (citadel ? CitadelGroupsPerWave : source.Waves))
                        throw new ArgumentException("Invalid map growth placement.");
                    if (citadel && !Enumerable.Range(0, source.Waves).Any(w => CitadelKind(seed, source.Hex, w) == place.Kind))
                        throw new ArgumentException("Invalid citadel wave decoration.");
                    if (!occupied.TryGetValue(place.Target, out var entries))
                        occupied.Add(place.Target, entries = new List<Decoration>(TargetLimit));
                    if (entries.Count == TargetLimit || !CanFit(place.Kind, place.Slot, entries))
                        throw new ArgumentException("Overlapping map growth placements.");
                    entries.Add(new Decoration(source.Hex, place));
                }
            }
            if (remaining.Count > 0)
                throw new ArgumentException("A map growth source is missing.");
        }

        internal void Restore(SavedState saved, string matchId, int currentRound)
        {
            Reset();
            if (saved == null)
            {
                EnsureStarted(matchId, currentRound);
                return;
            }
            seed = Seed(matchId);
            round = currentRound;
            foreach (var entry in saved.Sources)
            {
                var source = AddSource(BuildingRegistry.FindAt(entry.Hex), entry.Waves, entry.NextRound);
                foreach (var place in entry.Placements)
                    Add(source, place, publish: false);
            }
        }
    }
}
