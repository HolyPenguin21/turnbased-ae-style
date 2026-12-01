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
        private const ulong FoundationSalt = 0xC6BC279692B5CC83UL;
        // Rounds between waves: a citadel every third round (owner, 2026-11-30), a site every second.
        private const int CitadelInterval = 3, ExtractionInterval = 2;
        // A citadel spreads into at most this many neighbours (owner, 2026-11-30). Each wave picks
        // one neighbour - a new one or one already started that still has room - and adds 1-2
        // districts of kinds it lacks, up to 3 per neighbour (2 where the room allows only two).
        private const int CitadelTargetCount = 4, CitadelTargetLimit = 3, ExtractionTargetLimit = 2;
        // The citadel's own hex grows too, beyond the four neighbours, unless it is mountains,
        // city ruins or impassable (owner, 2026-12-01): two districts beside the citadel, left
        // and right, standing on its foundation. Above them is the resource row, below the
        // armies and the coordinate label. Slot = index here, x/z in outer-radius units.
        private static readonly (float x, float z)[] OwnHexSlots = { (-0.70f, 0.11f), (0.70f, 0.11f) };
        private const int OwnHexLimit = 2;
        private const int CitadelWaveLimit = CitadelTargetCount * CitadelTargetLimit + OwnHexLimit;
        // EdgeMargin keeps decorations a little inside the hex outline (owner, 2026-11-30).
        private const float Apothem = 0.8660254f, Clearance = 0.02f, EdgeMargin = 0.03f;
        // What a decoration draws (MapGrowthPresenter): building art ArtWidth wide, standing on a
        // concrete foundation FoundationSpread times as wide (owner, 2026-12-01). On the ground it
        // reaches half the foundation's width sideways and ReachDepth of the art width along the
        // map's depth: the concrete is about 0.52 of its width deep, the tallest art rises 0.73
        // of its width above its ground point. That ellipse stays inside the hex edges.
        // Foundations of neighbours may merge; Radius keeps the buildings themselves apart.
        internal const float FoundationSpread = 2f;
        private const float ReachDepth = 0.75f;
        // Slots on the source's side of the target hex, in units of the outer radius: u along
        // the shared edge's normal toward the source, v along that edge. Rows nearest the
        // source come first; a decoration never crosses the target's centre line (u >= radius).
        // A 0.02 grid: rows u = 0.68 .. 0.20, columns v = -0.60 .. 0.60.
        private const int SlotRows = 25, SlotsPerRow = 61;
        private const float SlotStep = 0.02f, FirstRowU = 0.68f, FirstColumnV = -0.60f;
        private static int SlotCount => SlotRows * SlotsPerRow;
        private static float SlotU(int slot) => FirstRowU - SlotStep * (slot / SlotsPerRow);
        private static float SlotV(int slot) => FirstColumnV + SlotStep * (slot % SlotsPerRow);
        private static int SlotAt(float u, float v) =>
            (int)Math.Round((FirstRowU - u) / SlotStep) * SlotsPerRow + (int)Math.Round((v - FirstColumnV) / SlotStep);

        // Precomputed best packings (Tools/match-save-verify checks them) for each pair of
        // opposite neighbour directions, nearest the shared edge first. A citadel neighbour holds
        // three districts except straight above/below, where the resource row and the
        // coordinate label leave room for two. Index: HexGridMath.NeighborDirectionsByEdge % 3
        // of the source as seen from the target (30/210, 90/270, 150/330 degrees).
        private static readonly int[][] CitadelLayouts =
        {
            new[] { SlotAt(0.50f, -0.06f), SlotAt(0.30f, -0.42f), SlotAt(0.22f, 0.24f) },
            new[] { SlotAt(0.38f, -0.36f), SlotAt(0.38f, 0.36f) },
            new[] { SlotAt(0.50f, 0.06f), SlotAt(0.30f, 0.42f), SlotAt(0.22f, -0.24f) },
        };
        private static readonly int[][] ExtractionLayouts =
        {
            new[] { SlotAt(0.54f, 0.10f), SlotAt(0.38f, -0.42f) },
            new[] { SlotAt(0.38f, -0.42f), SlotAt(0.38f, 0.42f) },
            new[] { SlotAt(0.54f, -0.10f), SlotAt(0.38f, 0.42f) },
        };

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

        private static bool IsExtraction(BuildingData building) =>
            building != null && !building.IsBase && !building.IsStartingCitadel && !building.HasTieredUnlock;
        private static bool IsSource(BuildingData building) => building != null && (building.IsStartingCitadel || IsExtraction(building));
        private static int Interval(BuildingData building) => building.IsStartingCitadel ? CitadelInterval : ExtractionInterval;
        private static int WaveLimit(BuildingData building) => building.IsStartingCitadel ? CitadelWaveLimit : 2;
        internal static bool IsCitadel(Kind kind) => kind >= Kind.Housing;
        internal static float Radius(Kind kind) => IsCitadel(kind) ? 0.19f : 0.26f;
        // The largest art the layout keeps in place, as its opaque width in outer-radius units.
        internal static float ArtWidth(Kind kind) => IsCitadel(kind) ? 0.34f : 0.25f;
        private static int TargetLimit(Kind kind) => IsCitadel(kind) ? CitadelTargetLimit : ExtractionTargetLimit;
        private static int TargetLimit(Kind kind, HexCoord source, HexCoord target) =>
            source.Equals(target) ? OwnHexLimit : TargetLimit(kind);
        // A district in the citadel's own hex: it stands on the citadel's foundation.
        internal static bool IsOwnHex(Decoration entry) => entry.Source.Equals(entry.Target);

        // Slot position relative to the target hex centre, in map x/z units of the outer radius.
        internal static (float x, float z) Offset(HexCoord source, HexCoord target, int slot)
        {
            if (source.Equals(target))
                return slot >= 0 && slot < OwnHexSlots.Length ? OwnHexSlots[slot] : (0f, 0f);
            float u = SlotU(slot), v = SlotV(slot);
            // HexGridMath.AxialToWorld at unit radius; neighbouring centres are sqrt(3) apart.
            float dq = source.Q - target.Q, dr = source.R - target.R;
            float x = 1.5f * dq, z = 1.7320508f * (dr + dq * 0.5f);
            float length = (float)Math.Sqrt(x * x + z * z);
            x /= length; z /= length;
            return (u * x - v * z, u * z + v * x);
        }

        internal void EnsureStarted(string matchId, int currentRound)
        {
            if (round != 0)
                return;
            seed = Seed(matchId);
            round = Math.Max(1, currentRound);
            foreach (BuildingData building in BuildingRegistry.AllBuildings())
                if (IsSource(building))
                    AddSource(building, 0, round + Interval(building));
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
                AddSource(building, 0, round + Interval(building));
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
                    source.NextRound = source.Waves == WaveLimit(source.Building) ? 0 : round + Interval(source.Building);
                    Schedule(hex, source.NextRound);
                }
            }
        }

        private bool PlaceWave(Source source)
        {
            var building = source.Building;
            var hex = building.Hex;
            var candidates = HexGridMath.Neighbors(hex).Where(target => map.TryGetTerrainAt(target, out var terrain)
                && IsEligibleTerrain(terrain) && BuildingRegistry.FindAt(target) == null
                && Occupancy(target) < (building.IsStartingCitadel ? CitadelTargetLimit : ExtractionTargetLimit)).ToArray();
            bool ownHex = building.IsStartingCitadel && Occupancy(hex) < OwnHexLimit
                && map.TryGetTerrainAt(hex, out var ownTerrain) && IsEligibleTerrain(ownTerrain);
            if (candidates.Length == 0 && !ownHex)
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
                // One hex per wave: a started neighbour with room or, while fewer than
                // CitadelTargetCount are started, a new one, or the own hex - chosen at random.
                var started = source.Decorations.Select(entry => entry.Target).Where(target => !target.Equals(hex)).Distinct().ToList();
                var options = started.Where(target => Occupancy(target) < CitadelTargetLimit).ToList();
                if (started.Count < CitadelTargetCount)
                    options.AddRange(candidates.Where(target => !started.Contains(target)));
                if (ownHex)
                    options.Add(hex);
                for (int i = options.Count - 1; i > 0; i--)
                {
                    int j = random.Next(i + 1);
                    (options[i], options[j]) = (options[j], options[i]);
                }
                foreach (HexCoord target in options)
                {
                    int wanted = 1 + random.Next(2), added = 0;
                    for (int i = 0; i < CitadelTargetLimit && added < wanted; i++)
                    {
                        Kind district = CitadelKind(seed, target, i);
                        if (!source.Decorations.Exists(entry => entry.Target.Equals(target) && entry.Kind == district)
                            && PlaceAt(source, district, target, ref random))
                            added++;
                    }
                    if (added > 0)
                        return true;
                }
                return false;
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

        // The least occupied candidate first.
        private bool Place(Source source, Kind kind, HexCoord[] candidates, ref SandstormRandom random)
        {
            for (int occupancy = 0; occupancy < TargetLimit(kind); occupancy++)
                foreach (var target in candidates)
                    if (Occupancy(target) == occupancy && PlaceAt(source, kind, target, ref random))
                        return true;
            return false;
        }

        // Rows nearest the source first; a random start along each row.
        private bool PlaceAt(Source source, Kind kind, HexCoord target, ref SandstormRandom random)
        {
            targets.TryGetValue(target, out var occupied);
            if ((occupied?.Count ?? 0) >= TargetLimit(kind, source.Building.Hex, target))
                return false;
            if (target.Equals(source.Building.Hex))
            {
                // Fixed places; only the citadel's own districts can stand on its hex.
                int first = random.Next(OwnHexSlots.Length);
                for (int i = 0; i < OwnHexSlots.Length; i++)
                {
                    int slot = (first + i) % OwnHexSlots.Length;
                    if (occupied != null && occupied.Exists(entry => entry.Slot == slot))
                        continue;
                    Add(source, new SavedPlacement { Target = target, Kind = kind, Slot = slot,
                        Variant = random.Next(VariantCount) });
                    return true;
                }
                return false;
            }
            int start = random.Next(SlotsPerRow);
            int[] layout = (IsCitadel(kind) ? CitadelLayouts : ExtractionLayouts)[DirectionIndex(source.Building.Hex, target) % 3];
            for (int i = 0; i < layout.Length; i++)
            {
                int slot = layout[(start + i) % layout.Length];
                if (!CanFit(kind, source.Building.Hex, target, slot, occupied))
                    continue;
                Add(source, new SavedPlacement { Target = target, Kind = kind, Slot = slot,
                    Variant = random.Next(VariantCount) });
                return true;
            }
            // Shared with another source or partly built over: any free place, nearest first.
            for (int row = 0; row < SlotRows; row++)
                for (int i = 0; i < SlotsPerRow; i++)
                {
                    int slot = row * SlotsPerRow + (start + i) % SlotsPerRow;
                    if (!CanFit(kind, source.Building.Hex, target, slot, occupied))
                        continue;
                    Add(source, new SavedPlacement { Target = target, Kind = kind, Slot = slot,
                        Variant = random.Next(VariantCount) });
                    return true;
                }
            return false;
        }

        private static bool IsEligibleTerrain(TerrainTypeEntry terrain) => terrain != null && !terrain.blocksGroundMovement
            && !string.Equals(terrain.terrainName, HexMap.CityRuinsTerrainName, StringComparison.OrdinalIgnoreCase)
            && !string.Equals(terrain.terrainName, "Mountains", StringComparison.OrdinalIgnoreCase)
            && terrain.contentKey != "terrain.desert.mountains" && terrain.contentKey != "terrain.arid.mountains";

        private int Occupancy(HexCoord target) => targets.TryGetValue(target, out var entries) ? entries.Count : 0;

        private static int DirectionIndex(HexCoord source, HexCoord target) =>
            Array.IndexOf(HexGridMath.NeighborDirectionsByEdge, (source.Q - target.Q, source.R - target.R));

        private static bool CanFit(Kind kind, HexCoord source, HexCoord target, int slot, List<Decoration> occupied)
        {
            float radius = Radius(kind);
            // On the source's side of the centre line.
            if (SlotU(slot) < radius)
                return false;
            var point = Offset(source, target, slot);
            // The drawn reach inside all six edges; their normals point at 30 + 60k degrees.
            double reachX = 0.5 * FoundationSpread * ArtWidth(kind), reachZ = ReachDepth * ArtWidth(kind);
            for (int i = 0; i < 6; i++)
            {
                double angle = Math.PI / 6 + Math.PI * i / 3, nx = Math.Cos(angle), nz = Math.Sin(angle);
                if (point.x * nx + point.z * nz + Math.Sqrt(reachX * nx * reachX * nx + reachZ * nz * reachZ * nz) + EdgeMargin > Apothem)
                    return false;
            }
            // Reserve the map marker, the upper resource row and the lower coordinate label.
            if (Square(point.x) + Square(point.z) < Square(0.13f + radius)
                || (Math.Abs(point.z) > 0.32f && Math.Abs(point.x) < radius + 0.15f))
                return false;
            if (occupied != null)
                foreach (Decoration entry in occupied)
                {
                    var other = Offset(entry.Source, entry.Target, entry.Slot);
                    // The precomputed layouts touch the clearance exactly; allow float rounding.
                    if (Square(other.x - point.x) + Square(other.z - point.z) < Square(Radius(entry.Kind) + radius + Clearance) - 0.0001f)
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

        // A separate visual choice derived from placement, so restore and visibility changes
        // recreate the same foundation without advancing a gameplay RNG or a save-version bump.
        internal static ulong SiteFoundationKey(string matchId, HexCoord hex) =>
            SandstormRandom.Mix(Seed(matchId) ^ CoordinateKey(hex) ^ FoundationSalt);

        internal ulong DecorationFoundationKey(Decoration entry) =>
            SandstormRandom.Mix(seed ^ CoordinateKey(entry.Source) ^ FoundationSalt
                ^ SandstormRandom.Mix(CoordinateKey(entry.Target) ^ ((ulong)(uint)entry.Slot << 40)));

        // The i-th district kind for a hex: a seed-dependent order of the three kinds.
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
            // Slot < 2^11, kind < 2^4, variant < 2^4; unsigned so nothing sign-extends (CS0675).
            ulong artKey = (uint)place.Slot | ((ulong)(uint)place.Kind << 12) | ((ulong)(uint)place.Variant << 16);
            ulong targetKey = SandstormRandom.Mix(CoordinateKey(place.Target) ^ (artKey << 40));
            bool mirror = (SandstormRandom.Mix(seed ^ CoordinateKey(hex) ^ targetKey) & 1UL) != 0;
            var entry = new Decoration(hex, place, mirror);
            source.Decorations.Add(entry);
            if (!targets.TryGetValue(entry.Target, out var entries))
                targets.Add(entry.Target, entries = new List<Decoration>(CitadelTargetLimit));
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

        // Growth is scenery: it never makes a save unloadable (owner, 2026-11-04: values and art
        // patches keep saves). An entry the current rules, terrain or art no longer accept is
        // dropped, and a site without a usable entry starts its schedule afresh.
        internal void Restore(SavedState saved, string matchId, int currentRound)
        {
            Reset();
            seed = Seed(matchId);
            round = Math.Max(1, currentRound);
            var savedSources = new Dictionary<HexCoord, SavedSource>();
            if (saved?.Sources != null)
                foreach (var entry in saved.Sources)
                    if (entry != null && !savedSources.ContainsKey(entry.Hex))
                        savedSources.Add(entry.Hex, entry);
            foreach (BuildingData building in BuildingRegistry.AllBuildings().OrderBy(b => b.Hex.Q).ThenBy(b => b.Hex.R))
            {
                if (!IsSource(building))
                    continue;
                if (!savedSources.TryGetValue(building.Hex, out var entry))
                {
                    AddSource(building, 0, round + Interval(building));
                    continue;
                }
                int limit = WaveLimit(building);
                int waves = Math.Max(0, Math.Min(limit, entry.Waves));
                int next = waves == limit ? 0
                    : entry.NextRound > round && entry.NextRound <= (long)round + Interval(building) ? entry.NextRound : round + Interval(building);
                var source = AddSource(building, waves, next);
                if (entry.Placements != null)
                    foreach (var place in entry.Placements)
                        if (CanRestore(source, place))
                            Add(source, place, publish: false);
            }
        }

        private bool CanRestore(Source source, SavedPlacement place)
        {
            HexCoord hex = source.Building.Hex;
            if (place == null)
                return false;
            bool own = place.Target.Equals(hex);
            if (!Enum.IsDefined(typeof(Kind), place.Kind) || IsCitadel(place.Kind) != source.Building.IsStartingCitadel
                || place.Slot < 0 || place.Slot >= (own ? OwnHexSlots.Length : SlotCount) || place.Variant < 0 || place.Variant >= VariantCount
                || (own ? !source.Building.IsStartingCitadel : HexGridMath.Distance(hex, place.Target) != 1 || BuildingRegistry.FindAt(place.Target) != null)
                || !map.TryGetTerrainAt(place.Target, out var terrain) || !IsEligibleTerrain(terrain))
                return false;
            targets.TryGetValue(place.Target, out var occupied);
            if ((occupied?.Count ?? 0) >= TargetLimit(place.Kind, hex, place.Target)
                || (own ? occupied != null && occupied.Exists(entry => entry.Slot == place.Slot) : !CanFit(place.Kind, hex, place.Target, place.Slot, occupied)))
                return false;
            if (!IsCitadel(place.Kind))
                return true;
            // One district of each kind per hex, at most CitadelTargetCount neighbours.
            if (source.Decorations.Exists(entry => entry.Target.Equals(place.Target) && entry.Kind == place.Kind))
                return false;
            return own || source.Decorations.Exists(entry => entry.Target.Equals(place.Target))
                || source.Decorations.Select(entry => entry.Target).Where(target => !target.Equals(hex)).Distinct().Count() < CitadelTargetCount;
        }
    }
}
