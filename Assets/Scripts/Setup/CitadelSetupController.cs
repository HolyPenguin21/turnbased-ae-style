using System.Collections;
using System.Collections.Generic;
using System.Linq;
using Game.Ai;
using Game.Aviation;
using Game.Cameras;
using Game.Cards;
using Game.Core;
using Game.HexGrid;
using Game.Map;
using Game.Players;
using Game.Styles;
using Game.Terrain;
using Game.Turns;
using Game.UI;
using Game.Units;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using UnityEngine.UI;

namespace Game.Setup
{
    // Everything about the "place your citadel" setup step, in one place: assigns each
    // player a candidate starting hex (near the map edge, spread apart), then walks through
    // EVERY player, in order, one at a time — human or AI alike. A human player's turn pans
    // the camera to their candidate, shows the confirm popup once it arrives, and waits for
    // them to click a hex in their candidate's neighbourhood. An AI player's turn (no
    // decision-making exists yet) just resolves instantly onto its candidate — still its own
    // turn in the sequence, so real AI logic can slot in later without reshaping this loop.
    // Only once the very last player in the list has been resolved does the whole step get
    // cleaned up — one PlayerRoot container per player (plus a neutral one) gets created
    // first, so citadel/unit markers can move there and outlive the cleanup.
    //
    // This step's temporary visuals (region/selection highlight markers) are spawned as
    // children of this GameObject, so the final cleanup just destroys this whole object
    // (plus the popup canvas) in one shot — no separate per-highlight cleanup calls needed.
    // Citadel markers are spawned unparented instead, specifically so they're unaffected by
    // that cleanup.
    [DefaultExecutionOrder(-11000)]
    public partial class CitadelSetupController : MonoBehaviour
    {
        [Header("References")]
        [SerializeField] private Camera targetCamera;
        [SerializeField] private HexMap map;
        [SerializeField] private RtsCameraController cameraController;
        [SerializeField] private HexSelectionController hexSelectionController;

        [Header("Popup")]
        [SerializeField] private GameObject popupCanvas;
        [SerializeField] private Button confirmButton;

        [Header("Camera")]
        // Camera feel/pacing stays local, not on GameConfig — this is this step's own pan
        // timing, not a shared setting.
        [SerializeField] private float cameraPanDuration = 1.5f;

        [Header("Intro")]
        // New match reveal: black curtain hold, then zoom in from the camera's zoom-out limit
        // onto the map centre, then pan to the first human's region while the vignette eases
        // from introVignetteStart/introVignetteSmoothnessStart back to the Global Volume's values.
        [SerializeField] private float introBlackHold = 1f;
        [SerializeField] private float introZoomDuration = 1f;
        [SerializeField] private float introPanDuration = 1f;
        // Zoom-in keeps going through the pan and finishes at this share of the pan path,
        // so the camera settles on its zoom just before it arrives instead of snapping early.
        [SerializeField, Range(0f, 1f)] private float introZoomFinishAt = 0.85f;
        [SerializeField] private float introCurtainFade = 0.3f;
        [SerializeField, Range(0f, 1f)] private float introVignetteStart = 0.5f;
        [SerializeField, Range(0.01f, 1f)] private float introVignetteSmoothnessStart = 1f;

        [Header("Config")]
        // Starting-hex rule, highlight prefabs/height, ground raycast layer, citadel marker
        // prefab/resource bonus all live on the shared GameConfig asset — see GameConfig. The
        // icon itself now comes from each player's own catalog (see ResolveCatalog below).
        [SerializeField] private GameConfig gameConfig;

        [Header("Cards")]
        // Looked up per-player via ResolveCatalog (GetCatalog(player.Faction)) for that
        // player's own starting citadel card art/icon — same per-player resolution CardHandUI
        // already uses, so a mixed-faction game no longer stamps every citadel with whichever
        // faction happened to be wired into a single fixed reference.
        [SerializeField] private StartingDeckCatalog startingDeckCatalog;

        // Hand-authored neutral armies placed by GenerateNeutralArmies during map generation —
        // see NeutralArmyCatalog's own comment ("available for map generation to place fixed
        // armies on the map"). Assign the NeutralArmyCatalog asset in the Inspector.
        [SerializeField] private NeutralArmyCatalog neutralArmyCatalog;

        // Hand-authored Hex Events placed by GenerateRandomEvents during map generation — see
        // EventCatalog's own comment. A guarded event's guard army still resolves through
        // neutralArmyCatalog above (EventDefinition.guardArmyName), same [ArmyTag] convention as
        // every other map-guard reference; this catalog only supplies the event's own
        // image/description/rewards.
        [SerializeField] private EventCatalog eventCatalog;

        [Header("Turns")]
        // Kicked off once every player has placed their citadel — see GameTurnController.
        [SerializeField] private GameTurnController turnController;

        private readonly Dictionary<PlayerSetupData, HexCoord> _startHexes = new Dictionary<PlayerSetupData, HexCoord>();
        private readonly List<HexCoord> _validHexes = new List<HexCoord>();
        private readonly List<PlayerSetupData> _allPlayers = new List<PlayerSetupData>();
        private readonly Dictionary<PlayerSetupData, MapObjectVisual> _citadelMarkers = new Dictionary<PlayerSetupData, MapObjectVisual>();

        // Per-player placement region glow; only the human currently placing sees theirs.
        private readonly Dictionary<PlayerSetupData, GameObject> _regionHighlights = new Dictionary<PlayerSetupData, GameObject>();

        private HexShaderHighlight _selectedHighlight;
        private HexCoord _currentCandidate;
        private HexCoord? _placedHex;
        private int _currentPlayerIndex = -1;
        private bool _canPlace;
        private long setupGeneration;
        private HexCoord? _introLandedOn;
        private VolumeProfile _introProfile;

        // Who decides placement (S09): offline everything is local. The online bridge sets AuthorityOverride before
        // the Game scene starts (OnlineMatchLauncher); GameSession.ClearMatch clears it.
        public static ISetupAuthority AuthorityOverride { get; set; }
        private ISetupAuthority setupAuthority = new OfflineSetupAuthority();

        private void Awake()
        {
            // HexMapGenerator builds fog and resource visuals in OnEnable. Clear the previous
            // match before those default-order components run, including direct Game loads.
            // Prepared GameSession players, map choices and campaign context stay intact.
            GameSession.InitializeWorld(gameObject.scene.handle.GetRawData());
            setupGeneration = GameSession.Generation;
            setupAuthority = AuthorityOverride ?? new OfflineSetupAuthority();
            // Black until the intro (or a restore) is ready; loaders already showed it before
            // the load, a direct scene start gets it here.
            SceneLoadCurtain.Hold(gameObject.scene, gameConfig != null ? gameConfig.PickLoadingScreenImage() : null);
        }

        private void OnDestroy()
        {
            if (_introProfile != null) Destroy(_introProfile);
        }

        private IEnumerator Start()
        {
            MatchSceneAssembly.ConfigureTutorial(turnController);
            if (hexSelectionController != null)
                hexSelectionController.enabled = false;

            // No player has a citadel on the map yet, so there's nothing meaningful to pan/zoom
            // toward — camera stays locked on whatever framing it started with for this entire
            // step (PanTo's own programmatic glides between candidates still work regardless,
            // same as during the Tactical Battle Module; see SetPanningEnabled's own comment).
            // Re-enabled in FinishAllPlacements once every player's citadel is actually placed.
            if (cameraController != null)
                cameraController.SetPanningEnabled(false);

            if (GameSession.PendingRestore != null)
            {
                try
                {
                    cameraController?.InitializeForMatch();
                    if (TryRestorePreparedMatch())
                    {
                        if (popupCanvas != null) Destroy(popupCanvas);
                        if (hexSelectionController != null) hexSelectionController.enabled = true;
                        if (cameraController != null) cameraController.SetPanningEnabled(true);
                        string restoreNotice = GameSession.RestoreNotice;
                        GameSession.RestoreNotice = null;
                        if (!string.IsNullOrEmpty(restoreNotice)) Game.UI.CollectionScreensUI.ShowMessage(transform, restoreNotice);
                        SceneLoadCurtain.Release(introCurtainFade);
                        ScreenWearOverlay.Reveal();
                        Destroy(gameObject);
                    }
                    else if (!_restoreHandedOff)
                        UnityEngine.SceneManagement.SceneManager.LoadScene(SceneNames.MainMenu);
                }
                catch (System.Exception ex)
                {
                    FailMatchRestore(ex);
                    if (!_restoreHandedOff) UnityEngine.SceneManagement.SceneManager.LoadScene(SceneNames.MainMenu);
                }
                yield break;
            }

            if (confirmButton != null)
            {
                confirmButton.interactable = false;
                Game.UI.UIUtility.ResetRuntimeListeners(confirmButton);
                confirmButton.onClick.AddListener(OnConfirmClicked);
            }

            try
            {
                if (gameConfig == null || map == null || GameSession.Players == null || GameSession.Players.Count == 0)
                    throw new System.InvalidOperationException("No prepared match or scene configuration.");
                if (!string.IsNullOrEmpty(GameSession.SetupError)) throw new System.InvalidOperationException(GameSession.SetupError);
                if (turnController == null) throw new System.InvalidOperationException("The match turn owner is missing.");
                turnController.InitializeNewMatchState();
                cameraController?.InitializeForMatch();
                ConfigureWorldSystems(); AssignStartingHexes(GameSession.Players);
                _allPlayers.Clear(); _allPlayers.AddRange(GameSession.Players);
            }
            catch (System.Exception ex)
            {
                FailLaunchStep(ex);
                yield break;
            }

            yield return PlayIntro();
            if (this == null || !GameSession.IsCurrent(setupGeneration)) yield break;

            // Online the first turn may wait for the other machines (the host for every client's map).
            Guarded(() => setupAuthority.OnSetupReady(this, map.Layout, () =>
            {
                if (this != null && GameSession.IsCurrent(setupGeneration)) Guarded(() => BeginPlayerTurn(0));
            }));
        }

        // A setup step that fails ends the launch, as the steps of Start always did. Network messages call in here
        // from the session's tick, outside Start.
        private void Guarded(System.Action step)
        {
            try { step(); }
            catch (System.Exception ex) { FailLaunchStep(ex); }
        }

        // Every failed launch step ends here. Online the authority stops the launch for everyone first (the host tells
        // the others, the session and the platform lobby close) and ends it here through AbortLaunch; offline this
        // machine alone goes back to the menu with the error.
        private void FailLaunchStep(System.Exception error)
        {
            if (!setupAuthority.TryAbortLaunch(this, error)) AbortLaunch(error);
        }

        // Black hold, then zoom onto the map centre and pan to the first human's region while
        // the vignette relaxes. The region glow and popup appear only after this ends.
        private IEnumerator PlayIntro()
        {
            yield return new WaitForSecondsRealtime(introBlackHold);
            if (this == null || !GameSession.IsCurrent(setupGeneration)) yield break;

            // Online: this machine's own player (LocalSeat); offline the seat is the one human or nobody (hotseat).
            PlayerSetupData firstHuman = LocalSeat.Current ?? _allPlayers.FirstOrDefault(p => p.IsHuman);
            HexCoord? target = firstHuman != null && _startHexes.TryGetValue(firstHuman, out HexCoord hex) ? hex : (HexCoord?)null;
            Vector3 centre = Vector3.zero;
            Vector3 destination = target.HasValue && map != null ? map.HexToWorld(target.Value) : centre;
            float zoomTime = Mathf.Max(0f, introZoomDuration);
            float panTime = target.HasValue ? Mathf.Max(0f, introPanDuration) : 0f;
            float total = zoomTime + panTime;
            float zoomEnd = zoomTime + panTime * introZoomFinishAt;
            float startSize = cameraController != null ? cameraController.MaxOrthoSize : 0f;
            float endSize = cameraController != null ? cameraController.PlayerOrthoSize : 0f;

            Volume vignette = CreateIntroVignette();
            cameraController?.SetFraming(centre, startSize);
            SceneLoadCurtain.Release(introCurtainFade);

            for (float t = 0f; t < total; t += Time.deltaTime)
            {
                if (cameraController != null)
                {
                    float zoom = zoomEnd > 0f ? Mathf.SmoothStep(0f, 1f, t / zoomEnd) : 1f;
                    float pan = t < zoomTime || panTime <= 0f ? 0f : Mathf.SmoothStep(0f, 1f, (t - zoomTime) / panTime);
                    cameraController.SetFraming(Vector3.Lerp(centre, destination, pan), Mathf.Lerp(startSize, endSize, zoom));
                }
                vignette.weight = 1f - Mathf.SmoothStep(0f, 1f, t / total);
                yield return null;
            }

            cameraController?.SetFraming(destination, endSize);
            Destroy(vignette.gameObject);
            Destroy(_introProfile);
            _introProfile = null;
            _introLandedOn = target;
        }

        // Temporary higher-priority global volume overriding only vignette intensity and
        // smoothness; its weight blends both back to whatever the scene's Global Volume sets.
        private Volume CreateIntroVignette()
        {
            _introProfile = ScriptableObject.CreateInstance<VolumeProfile>();
            Vignette vignette = _introProfile.Add<Vignette>();
            vignette.intensity.Override(introVignetteStart);
            vignette.smoothness.Override(introVignetteSmoothnessStart);
            var go = new GameObject("IntroVignette");
            go.transform.SetParent(transform, false);
            var volume = go.AddComponent<Volume>();
            volume.isGlobal = true;
            volume.priority = 1000f;
            volume.weight = 1f;
            volume.sharedProfile = _introProfile;
            return volume;
        }

        private void ConfigureWorldSystems()
        {
            MatchSceneAssembly.ConfigureWorld(gameConfig, map);
        }

        // --- Per-player turn sequencing --------------------------------------------------
        // One ordered pass over EVERY player, human or AI — not "all humans, then the rest".
        // The whole step only finishes once the last player in this list, whoever they are,
        // has been resolved.

        private void BeginPlayerTurn(int index)
        {
            _currentPlayerIndex = index;
            PlayerSetupData player = _allPlayers[index];
            _currentCandidate = _startHexes[player];
            // An online client follows the host: PlacementTurn (its own turn) and PlacementDone (every turn).
            if (!setupAuthority.DecidesPlacements) return;

            if (!player.IsHuman)
            {
                // No AI decision-making exists yet — for now an AI "turn" is just an instant
                // confirmation on its candidate. Structured as its own turn (not skipped) so
                // real AI logic can slot in here later without reshaping this loop.
                FinalizeAndAnnounce(player, _currentCandidate);
                return;
            }

            setupAuthority.OnPlacementTurn(player, PlacementOptions(player, _currentCandidate).ToList());
            if (!setupAuthority.IsLocal(player))
            {
                // A remote human chooses on its own machine; the host waits for ApplyRemotePlacement.
                if (popupCanvas != null) popupCanvas.SetActive(false);
                return;
            }

            // Hotseat: every human places their own citadel after taking the screen.
            if (turnController != null && turnController.IsHotseat && !LocalSeat.Is(player))
            {
                turnController.ShowSetupHandoff(player, () =>
                {
                    if (this != null && _currentPlayerIndex == index) BeginHumanPlacement(player);
                });
                return;
            }
            BeginHumanPlacement(player);
        }

        // options: the host's list for an online client's own turn; otherwise this machine's own.
        private void BeginHumanPlacement(PlayerSetupData player, IEnumerable<HexCoord> options = null)
        {
            _validHexes.Clear();
            _validHexes.AddRange(options ?? PlacementOptions(player, _currentCandidate));
            if (_regionHighlights.TryGetValue(player, out GameObject region) && region != null)
            {
                region.GetComponent<HexClusterHighlight>().ShowCluster(_validHexes, map.OuterRadius);
                region.SetActive(true);
            }
            _placedHex = null;
            _canPlace = false;
            if (confirmButton != null)
                confirmButton.interactable = false;
            if (popupCanvas != null)
                popupCanvas.SetActive(false);

            // A fresh marker per player (not reused) so everyone's confirmed pick stays
            // visible as we move on to the next player. Always the same technical colour
            // (not the player's own) — this marks "your citadel", not "which player".
            if (gameConfig != null)
            {
                var highlightObject = new GameObject("SelectedHighlight");
                highlightObject.transform.SetParent(transform, false);
                _selectedHighlight = highlightObject.AddComponent<HexShaderHighlight>();
                _selectedHighlight.ApplyStyle(HexShaderHighlight.FixedMapSelectionStyle);
                _selectedHighlight.SetColor(TechnicalColors.HexSelection);
            }

            bool introFramed = _introLandedOn.HasValue && _introLandedOn.Value.Equals(_currentCandidate);
            _introLandedOn = null;
            if (cameraController != null && !introFramed)
                cameraController.PanTo(map.HexToWorld(_currentCandidate), cameraPanDuration, ShowPopup);
            else
                ShowPopup(); // already framed by the intro, or no camera configured
        }

        private void FinalizePlayer(PlayerSetupData player, HexCoord hex)
        {
            if (map == null || !map.CanEnter(hex) || BuildingRegistry.FindAt(hex) != null)
                throw new System.InvalidOperationException($"Cannot place the citadel for '{player.Nickname}' at {hex}.");
            using var mutation = VisionSystem.BeginMutation();
            player.CitadelHexQ = hex.Q;
            player.CitadelHexR = hex.R;

            // The hex is about to hold exactly the citadel building, nothing else — resolved
            // explicitly here rather than by querying live map/registry state, since the marker
            // doesn't exist yet at this point for a query to find.
            HexObjectLayout.Result layout = HexObjectLayout.Resolve(gameConfig, hasBuilding: true, new List<PlayerSetupData>());
            SpawnCitadelMarker(player, hex, layout.BuildingOffset);
            CreateGarrison(player, hex);
            // Same as a played Base (InfrastructureActions.SpawnBase): the airfield container
            // exists from the start, so aircraft cards can deploy here immediately.
            AviationActions.EnsureAirfield(hexSelectionController, player, hex);
            CreatePrison(player, hex);
            GrantCampaignLeader(player, hex);

            // The hex's resource display (already showing its plain terrain yield since map
            // generation) needs to be redrawn now with the citadel's bonus folded in.
            MapResourceDisplay resourceDisplay = map != null ? map.GetComponent<MapResourceDisplay>() : null;
            if (resourceDisplay != null)
                resourceDisplay.RefreshHex(hex);
        }

        // Setup grant is deliberately outside paid deployment; no bank/AP transaction is opened.
        private void GrantCampaignLeader(PlayerSetupData player, HexCoord hex)
        {
            if (GameSession.CampaignContext == null || player.IsHuman || player.IsNeutral
                || !string.IsNullOrEmpty(player.AiGrantedLeaderKey) || startingDeckCatalog == null
                || hexSelectionController == null)
                return;
            var definition = startingDeckCatalog.ResolveAiLeader(player.Faction, player.AiDeckName);
            var garrison = ArmyRegistry.FindGarrisonAt(hex, player);
            if (definition == null || garrison == null) return;
            var leader = hexSelectionController.SpawnUnit(definition.displayName, player, definition.moveMax,
                definition.activationApCost, true, definition.commandRating, definition.art, definition.grantedAbilities,
                definition.attack, definition.range, definition.hitPoints, definition.initiative, definition.luck,
                definition.defenseRating, definition.unitTypeTags, definition.detailArt,
                definition.apCost, definition.resourceCost, definition.isAviation, definition.launchEnergyCost,
                definition.turnsWithoutRefuel, definition.antiAirRadius, definition);
            if (leader == null) return;
            ArmyActions.AddSetupMember(garrison, leader);
            player.AiGrantedLeaderKey = definition.authoredKey;
            hexSelectionController.RestackArmiesOn(hex, null);
            VisionSystem.RecomputeFor(player);
            VisionSystem.NotifyContentChanged(hex);
        }

        private FactionCardCatalog ResolveCatalog(PlayerSetupData player) =>
            player != null && startingDeckCatalog != null ? startingDeckCatalog.GetCatalog(player.Faction) : null;

        // Not parented under this controller (which FinishAllPlacements destroys) or even
        // under the map yet — it ends up under the player's own PlayerRoot once that's
        // created, at the end of the whole step (see CreatePlayerRoots).
        private void SpawnCitadelMarker(PlayerSetupData player, HexCoord hex, Vector2 offset2D)
        {
            if (map == null)
                return;

            FactionCardCatalog catalog = ResolveCatalog(player);
            if (catalog == null || catalog.citadelPrefab == null)
                return;

            MapObjectVisual marker = Instantiate(catalog.citadelPrefab);
            marker.PersistenceSourcePrefab = catalog.citadelPrefab;
            Vector3 offset = new Vector3(offset2D.x, 0f, offset2D.y) * map.OuterRadius;
            marker.transform.position = map.HexToWorld(hex) + offset;
            marker.SetColor(PlayerColorPalette.Colors[player.ColorIndex]);
            MapFlagAnimator.ApplyFaction(marker, player.Faction);
            // The same pick MatchWorldCodec makes on restore.
            if (gameConfig != null)
                marker.SetFoundation(gameConfig.PickGrowthFoundation(MapGrowth.SiteFoundationKey(GameSession.MatchId, hex)));
            marker.SetSortingOrder(MapSortingOrder.BuildingCircle, MapSortingOrder.BuildingIcon);
            _citadelMarkers[player] = marker;

            CardDefinition citadelCard = catalog != null ? catalog.ForType(CardType.Base).FirstOrDefault() : null;

            // Starting and played bases share one authored-field materializer. Setup adds
            // only its presentation/name and match-ending identity, plus the legacy fallback.
            var building = BuildingData.FromDefinition(citadelCard, hex, player) ?? new BuildingData
            {
                Hex = hex, Owner = player, IsBase = true,
                StructurePointsMax = 1, StructurePointsCurrent = 1, Defense = 1, LuckCurrent = 1,
            };
            building.Name = "Citadel";
            building.Visual = marker;
            building.IsStartingCitadel = true;
            BuildingRegistry.Register(hex, building);

            // The bonus belongs to the hex the player chose, permanently — not to the citadel's
            // continued presence there (see HexResourceBonusRegistry). Stamped once, here, at
            // the moment the citadel is actually placed.
            HexResourceBonusRegistry.Set(hex, gameConfig.citadelResourceBonus);
        }

        // Every citadel starts with one — deployed Unit/Hero cards land here first (see
        // CardHandUI.TryPlayCard), matching the original game's manual rather than needing a
        // separate "unassigned pile" data structure. Not the same thing as a player-created
        // army (see ArmyData.IsGarrison) — this one is never renamed, and its capacity rule is
        // its own (faction base + bonus, not a hero's Command Rating).
        private void CreateGarrison(PlayerSetupData player, HexCoord hex)
        {
            var garrison = new ArmyData { Name = "Garrison", Hex = hex, Owner = player, IsGarrison = true };
            ArmyRegistry.Register(garrison);
            hexSelectionController?.CreateArmyMarker(garrison);
        }

        // Holds this player's Captured enemy heroes (see BattleScreenUI.Combat.cs's
        // TryImprison) — starts empty and stays that way for most games. Deliberately no
        // CreateArmyMarker call: unlike the garrison, this one never gets a map icon at all,
        // empty or not (see ArmyData.IsPrison's own comment).
        private void CreatePrison(PlayerSetupData player, HexCoord hex)
        {
            var prison = new ArmyData { Name = "Prison", Hex = hex, Owner = player, IsPrison = true };
            ArmyRegistry.Register(prison);
        }

        // The deciding machine's final placement: online the host tells everyone before the next turn.
        private void FinalizeAndAnnounce(PlayerSetupData player, HexCoord hex)
        {
            FinalizePlayer(player, hex);
            setupAuthority.OnPlacementDone(player, hex);
            AdvanceToNextPlayer();
        }

        // --- Online placement (S09), called by the bridge (OnlineSetupAuthority) ---------------
        // Each returns false (and does nothing) when `player` is not the one whose turn it is here.

        // Host: a remote human's choice; a hex outside its options falls back to its candidate.
        internal bool ApplyRemotePlacement(PlayerSetupData player, HexCoord hex)
        {
            if (!setupAuthority.DecidesPlacements || !IsCurrentTurn(player)) return false;
            HexCoord final = PlacementOptions(player, _currentCandidate).Contains(hex) ? hex : _currentCandidate;
            Guarded(() => FinalizeAndAnnounce(player, final));
            return true;
        }

        // Client: the host's final hex for the current player (AI, another human or this machine's own).
        internal bool ApplyPlacementDone(PlayerSetupData player, HexCoord hex)
        {
            if (setupAuthority.DecidesPlacements || !IsCurrentTurn(player)) return false;
            _canPlace = false;
            if (popupCanvas != null) popupCanvas.SetActive(false);
            if (_regionHighlights.TryGetValue(player, out GameObject region) && region != null) region.SetActive(false);
            Guarded(() =>
            {
                FinalizePlayer(player, hex);
                AdvanceToNextPlayer();
            });
            return true;
        }

        // Client: this machine's own placement turn, with the hexes the host allows.
        internal bool BeginRemoteChosenPlacement(PlayerSetupData player, IReadOnlyList<HexCoord> validHexes)
        {
            if (setupAuthority.DecidesPlacements || !IsCurrentTurn(player) || validHexes == null) return false;
            Guarded(() => BeginHumanPlacement(player, validHexes));
            return true;
        }

        // The launch cannot go on (a step failed; online also: another machine's map differs, a player left, the host
        // aborted): the match ends, the menu shows the error.
        internal void AbortLaunch(System.Exception error)
        {
            _canPlace = false;
            FailMatchLaunch(error);
            UnityEngine.SceneManagement.SceneManager.LoadScene(SceneNames.MainMenu);
        }

        private bool IsCurrentTurn(PlayerSetupData player) =>
            this != null && GameSession.IsCurrent(setupGeneration) && player != null
            && _currentPlayerIndex >= 0 && _currentPlayerIndex < _allPlayers.Count
            && ReferenceEquals(_allPlayers[_currentPlayerIndex], player);

        private void AdvanceToNextPlayer()
        {
            int nextIndex = _currentPlayerIndex + 1;
            if (nextIndex < _allPlayers.Count)
                BeginPlayerTurn(nextIndex);
            else
                FinishAllPlacements();
        }

        private void ShowPopup()
        {
            if (!GameSession.IsCurrent(setupGeneration) || !isActiveAndEnabled) return;
            _canPlace = true;
            if (popupCanvas != null)
                popupCanvas.SetActive(true);
        }

        // --- Starting hex assignment (near the edge, spread apart) ---------------------
        //
        // The field is a hexagon of hexes around (0,0) now, not a rectangle (see
        // HexMapGenerator) — "spread around the map" means angular sectors around that centre
        // (one per player) rather than a farthest-point search over a rectangular edge band.
        // Per the project owner's own call: still one player per sector so they can't clump,
        // but BOTH the sector-ring rotation and which eligible hex within a sector gets picked
        // are randomised per game, so starting spots don't always land in the same place.

        private void AssignStartingHexes(List<PlayerSetupData> players)
        {
            _startHexes.Clear();
            _regionHighlights.Clear();
            var plan = CitadelPlacementPlanner.Plan(map, gameConfig, GetCityRuinsHexes(), players.Count,
                MapGenerationRandomSource.Current);
            if (plan.Count != players.Count)
                throw new System.InvalidOperationException("There are not enough eligible citadel regions for this match.");
            for (int i = 0; i < plan.Count; i++) _startHexes.Add(players[i], plan[i]);
            for (int i = 0; i < plan.Count; i++) SpawnRegionHighlight(players[i], plan[i]);
        }

        // Every hex whose terrain is "City ruins" — same name/lookup convention as
        // GenerateCityRuinsGarrisons (CitadelSetupController.MapContent.cs) uses for the
        // post-placement garrison pass. Terrain is already fully painted on `map` by the time
        // this setup step runs, so it's safe to read here even though the garrisons themselves
        // don't spawn until FinishAllPlacements, well after starting hexes are assigned.
        private List<HexCoord> GetCityRuinsHexes()
        {
            var result = new List<HexCoord>();
            foreach (HexCoord hex in map.AllCoords)
            {
                if (map.IsCityRuins(hex))
                    result.Add(hex);
            }
            return result;
        }

        private void SpawnRegionHighlight(PlayerSetupData player, HexCoord coord)
        {
            if (map == null)
                return;

            // The candidate + its selectable neighbours — near the map's edge (which is
            // exactly where every candidate is, by construction) some neighbours don't
            // actually exist, and any that are Mountains aren't valid citadel spots either.
            // HexClusterGlow.shader traces the true outer boundary of whichever of these end
            // up in the set itself, so there's no boundary geometry to build here anymore.
            var cluster = PlacementOptions(player, coord).ToList();

            var highlightObject = new GameObject("RegionHighlight");
            highlightObject.transform.SetParent(transform, false);
            HexClusterHighlight marker = highlightObject.AddComponent<HexClusterHighlight>();
            marker.ApplyStyle(gameConfig.regionHighlightStyle);
            marker.SetColor(PlayerColorPalette.Colors[player.ColorIndex]);
            marker.ShowCluster(cluster, map.OuterRadius);

            // Hidden until this player's own placement turn (see BeginPlayerTurn) — nobody
            // should see where the other players' regions are, and AI ones never show at all.
            highlightObject.SetActive(false);
            _regionHighlights[player] = highlightObject;
        }

        // --- Citadel placement (current human player clicks within their neighbourhood) --

        private IEnumerable<HexCoord> PlacementOptions(PlayerSetupData player, HexCoord candidate)
        {
            // If regions overlap, each player keeps their fallback hex until they place a citadel.
            // After placement, only the actual position is reserved.
            var reserved = new HashSet<HexCoord>();
            foreach (var pair in _startHexes)
                if (pair.Key != player)
                    reserved.Add(pair.Key.CitadelHexQ.HasValue && pair.Key.CitadelHexR.HasValue
                        ? new HexCoord(pair.Key.CitadelHexQ.Value, pair.Key.CitadelHexR.Value) : pair.Value);
            return CitadelPlacementPlanner.PlacementOptions(map, candidate, reserved);
        }

        private void Update()
        {
            if (Game.UI.UIFocusUtility.IsGameplayInputBlocked) return;
            if (!_canPlace)
                return;

            // Space confirms the popup exactly when the Confirm button itself would accept a
            // click — i.e. only after a valid hex has actually been picked.
            if (confirmButton != null && confirmButton.interactable && UIFocusUtility.WasSpacePressed())
            {
                Game.Audio.GameAudioManager.Instance?.PlayClick();
                OnConfirmClicked();
                return;
            }

            if (Mouse.current == null || !Mouse.current.leftButton.wasPressedThisFrame)
                return;

            if (EventSystem.current != null && EventSystem.current.IsPointerOverGameObject())
                return;

            if (targetCamera == null || map == null)
                return;

            Vector2 mousePos = Mouse.current.position.ReadValue();
            Ray ray = targetCamera.ScreenPointToRay(mousePos);

            // The map is flat at Y=0 — a math plane intersection instead of Physics.Raycast
            // against a baked Ground collider, so this can't silently break if that collider's
            // ever missing/disabled (see HexSelectionController.RaycastHex's identical fix).
            if (!new Plane(Vector3.up, Vector3.zero).Raycast(ray, out float enter))
                return;

            HexCoord clicked = map.WorldToHex(ray.GetPoint(enter));
            if (!_validHexes.Contains(clicked))
                return; // outside this player's selectable neighbourhood — ignore

            _placedHex = clicked;
            if (confirmButton != null)
                confirmButton.interactable = true;
            if (_selectedHighlight != null)
                _selectedHighlight.ShowAt(map.HexToWorld(clicked), map.OuterRadius);
        }

        // --- Confirm ---------------------------------------------------------------------

        private void OnConfirmClicked()
        {
            if (!GameSession.IsCurrent(setupGeneration) || !_placedHex.HasValue || !_canPlace) return;
            _canPlace = false;
            if (confirmButton != null) confirmButton.interactable = false;

            if (_regionHighlights.TryGetValue(_allPlayers[_currentPlayerIndex], out GameObject region) && region != null)
                region.SetActive(false);
            PlayerSetupData player = _allPlayers[_currentPlayerIndex];
            try
            {
                // A client sends its choice; the host's PlacementDone finalizes it (ApplyPlacementDone).
                if (setupAuthority.DecidesPlacements) FinalizeAndAnnounce(player, _placedHex.Value);
                else setupAuthority.OnLocalPlacementChosen(player, _placedHex.Value);
            }
            catch (System.Exception ex) { FailLaunchStep(ex); }
        }

        private void FinishAllPlacements()
        {
            try { CompleteNewMatchAssembly(); ScreenWearOverlay.Reveal(); }
            catch (System.Exception ex) { FailLaunchStep(ex); }
        }
        private void CompleteNewMatchAssembly()
        {
            if (popupCanvas != null)
                Destroy(popupCanvas);

            // An online client takes no map input before the host's first canon (applied by reload: the client's match is
            // not running yet, so not in place, S12);
            // at TurnNumber 0 the selector would otherwise accept clicks.
            if (hexSelectionController != null)
                hexSelectionController.enabled = setupAuthority.StartsMatch;

            // Every citadel is placed now — hand manual pan/zoom back to the player.
            if (cameraController != null)
                cameraController.SetPanningEnabled(true);

            CreatePlayerRoots();

            // Post-generation content passes (see CitadelSetupController.MapContent.cs) — run
            // only now, once every citadel hex is finalized, so they can steer clear of them.
            // Order matches the user's own spec: resources, then neutral armies, then City ruins
            // garrisons (must run before events so those hexes register as guaranteed event
            // targets — see GenerateCityRuinsGarrisons's own comment), then random events, then
            // the not-yet-implemented special-hexes hook.
            GenerateResources();
            GenerateNeutralArmies();
            GenerateCityRuinsGarrisons();
            GenerateRandomEvents();

            // Fog needs an actual viewer the instant citadel placement ends — otherwise it stays
            // off (VisionSystem.IsVisibleToCurrentViewer fails open with no CurrentViewer) for
            // the whole tokens-off phase and however many AI turns come before the human's own
            // first one, which is exactly the gap the project owner flagged: resource hexes and
            // every army sitting fully visible right up until GameTurnController.BeginPlayerTurn
            // eventually reaches a human. GameTurnController's own turn loop still owns
            // CurrentViewer from here on (see its BeginPlayerTurn) — this is only the interim
            // value for the window before that loop's first human turn actually begins.
            // The human holding the screen (hotseat: the last one who placed; one human: that
            // human). Each later human turn switches it behind that human's curtain.
            PlayerSetupData viewer = LocalSeat.Current ?? GameSession.FirstHuman;
            if (viewer != null)
            {
                VisionSystem.CurrentViewer = viewer;
                VisionSystem.RecomputeFor(viewer);
            }

            GameSession.BeginPresentationBinding();
            setupAuthority.OnPlacementsFinished();
            // An online client's copy is a draft: the host deals hands and starts the match (its first canon, S10b).
            if (setupAuthority.StartsMatch && turnController != null) turnController.BeginGame();

            // Removes this controller AND every highlight it spawned as a child in one shot.
            // Citadel markers aren't affected — SpawnCitadelMarker never parented them here,
            // and CreatePlayerRoots just moved them under their own player's root.
            Destroy(gameObject);
        }

        // One container GameObject per active player (everything they own lives under it from
        // here on) plus a neutral one for map objects that belong to no player. Done only now,
        // once every player's citadel is finalised — not earlier, so this stays a single clean
        // step rather than something the placement loop has to thread through.
        private void CreatePlayerRoots()
        {
            foreach (PlayerSetupData player in _allPlayers)
            {
                PlayerRoot root = PlayerRoot.Create(player, $"Player_{player.Nickname}");
                if (_citadelMarkers.TryGetValue(player, out MapObjectVisual citadelMarker))
                {
                    citadelMarker.transform.SetParent(root.transform, worldPositionStays: true);
                    root.SetCitadel(citadelMarker);
                }
                PlayerRootRegistry.Register(player, root);

                // Garrison markers (see CreateGarrison) are created before this point, when no
                // PlayerRoot exists yet for CreateArmyMarker to parent under — same ordering
                // problem the citadel marker above already has to solve. Sweeping every
                // registered army here, rather than special-casing garrisons, means this stays
                // correct for any other army creation site that might ever run this early too.
                foreach (ArmyData army in ArmyRegistry.AllForOwner(player))
                    if (army.Controller != null)
                        army.Controller.transform.SetParent(root.transform, worldPositionStays: true);
            }

            // A real PlayerSetupData (never added to _allPlayers/GameSession.Players, so it
            // never gets a turn slot or a tokens-off roll) rather than a bare null Owner — plain
            // null is explicitly rejected by CreateArmyMarker (no marker, no visible presence at
            // all), and most of the codebase already assumes Owner resolves to a real profile
            // (colour, nickname, ...) rather than guarding for null everywhere. See
            // GenerateNeutralArmies (CitadelSetupController.MapContent.cs) for what actually
            // spawns under this owner.
            _neutralPlayer = new PlayerSetupData
            {
                PlayerId = "neutral",
                Nickname = "Neutral",
                ColorIndex = PlayerColorPalette.NeutralColorIndex, // white, reserved — never offered to real players
                Faction = Faction.Neutral,
                IsHuman = false,
                IsNeutral = true,
            };
            PlayerRoot neutralRoot = PlayerRoot.Create(null, "Neutral");
            PlayerRootRegistry.Register(_neutralPlayer, neutralRoot);
        }

    }
}
