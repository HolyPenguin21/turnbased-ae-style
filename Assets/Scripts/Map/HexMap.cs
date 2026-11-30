using System.Collections.Generic;
using Game.HexGrid;
using Game.Terrain;
using UnityEngine;

namespace Game.Map
{
    // Pure data holder for a generated hex map: dimensions, per-hex terrain lookup, and
    // world<->hex conversions. Doesn't know how to build itself — HexMapGenerator populates
    // this once and then removes itself, so gameplay scripts only ever depend on the data,
    // never on the tool that produced it.
    [RequireComponent(typeof(MeshFilter), typeof(MeshRenderer))]
    public class HexMap : MonoBehaviour
    {
        // Ring radius of the field around its (0,0) centre (see HexMapGenerator/MapSize) — a
        // hexagon of hexes now, not a width/height rectangle.
        [SerializeField] private int fieldRadius;
        [SerializeField] private float outerRadius;

        private readonly Dictionary<HexCoord, TerrainTypeEntry> _hexData = new Dictionary<HexCoord, TerrainTypeEntry>();

        // The single terrain-entry rule, shared by route search, execution and placement.
        public bool CanEnter(HexCoord coord, bool airborne = false) =>
            TryGetTerrainAt(coord, out TerrainTypeEntry entry) && entry != null
            && (airborne || !entry.blocksGroundMovement);

        public bool CanEnter(HexCoord coord, ArmyData army) =>
            army != null && CanEnter(coord, Game.Aviation.AviationRules.IsAirArmy(army));

        // Data preparation only (including tests). There is no gameplay terrain-edit feature:
        // the generated combined mesh and its animation groups have a fixed layout. Reject
        // edits once that layout is published rather than silently desynchronizing its view.
        private bool _terrainLayoutPublished;
        private HexMapLayout _layout;
        private MapGrowth growth;
        internal MapGrowth Growth => growth ??= new MapGrowth(this);
        internal void ClearGrowth() => growth?.Reset();
        public HexMapLayout Layout => _layout?.Copy();

        // Rendering publishes the descriptor only after the mesh and logical data agree.
        public void SetLayout(HexMapLayout layout) => _layout = layout?.Copy();
        public void PublishTerrainLayout() => _terrainLayoutPublished = true;

        public bool SetTerrainAt(HexCoord coord, TerrainTypeEntry entry)
        {
            if (_terrainLayoutPublished || entry == null || !_hexData.ContainsKey(coord)) return false;
            _hexData[coord] = entry;
            PathingVersion++;
            return true;
        }

        public int FieldRadius => fieldRadius;
        public float OuterRadius => outerRadius;
        // SetData can replace the terrain on the SAME HexMap instance. Reference identity alone
        // is insufficient for path caches: an old route may cross terrain with a different cost.
        // Only the existing map-data owner increments this revision, no parallel terrain registry.
        public int PathingVersion { get; private set; }

        // The current public weather on this map, published only by its owner SandstormState.
        // A change of the stormy AREA invalidates every route/cost cache through the same
        // PathingVersion the terrain uses — one invalidation mechanism, not a second key that
        // some caches would miss. Ageing without an area change keeps the version.
        public SandstormSnapshot Weather { get; private set; } = SandstormSnapshot.Clear;

        internal void PublishWeather(SandstormSnapshot snapshot)
        {
            snapshot = snapshot ?? SandstormSnapshot.Clear;
            bool areaChanged = !snapshot.SameArea(Weather);
            Weather = snapshot;
            if (areaChanged) PathingVersion++;
        }

        // Every hex actually on the map — used by post-generation passes (resources, neutral
        // armies, ...) that need to enumerate the whole map rather than look up one hex at a
        // time. Live view over _hexData's own keys, not a snapshot.
        public IEnumerable<HexCoord> AllCoords => _hexData.Keys;

        // Presentation bounds include the retained decorative layout. These coordinates are
        // deliberately absent from AllCoords and every gameplay terrain lookup.
        public IEnumerable<HexCoord> AllVisualCoords
        {
            get
            {
                foreach (HexCoord coord in _hexData.Keys) yield return coord;
                if (_layout?.BorderCells == null) yield break;
                foreach (MapLayoutCell cell in _layout.BorderCells)
                    yield return new HexCoord(cell.Q, cell.R);
            }
        }


        public bool TryGetTerrainAt(HexCoord coord, out TerrainTypeEntry entry) => _hexData.TryGetValue(coord, out entry);

        // Terrain name of the "City ruins" hex type — matches GameConfig's
        // MapGenerationSettings.terrainTypes entry. Map generation ALWAYS seeds every such hex
        // with a Hex Event and may garrison it (CitadelSetupController.MapContent), a public map
        // rule — terrain itself is never fog-gated. The one owner of that name; setup and AI read
        // it through IsCityRuins rather than repeating the string.
        public const string CityRuinsTerrainName = "City ruins";

        public bool IsCityRuins(HexCoord coord) =>
            TryGetTerrainAt(coord, out TerrainTypeEntry entry)
            && string.Equals(entry.terrainName, CityRuinsTerrainName, System.StringComparison.OrdinalIgnoreCase);

        public HexCoord WorldToHex(Vector3 worldPos) => HexGridMath.WorldToAxial(transform.InverseTransformPoint(worldPos), outerRadius);

        public Vector3 HexToWorld(HexCoord coord) => transform.TransformPoint(HexGridMath.AxialToWorld(coord.Q, coord.R, outerRadius));

        // Called once by HexMapGenerator right after building the mesh.
        public void SetData(int ringRadius, float radius, Dictionary<HexCoord, TerrainTypeEntry> hexData)
        {
            ClearGrowth();
            _layout = null;
            fieldRadius = ringRadius;
            outerRadius = radius;
            _hexData.Clear();
            foreach (KeyValuePair<HexCoord, TerrainTypeEntry> entry in hexData)
                _hexData[entry.Key] = entry.Value;
            PathingVersion++;
        }
    }
}
