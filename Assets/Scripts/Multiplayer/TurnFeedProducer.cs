using System;
using System.Collections.Generic;
using Game.Ai;
using Game.Aviation;
using Game.Combat;
using Game.Core;
using Game.HexGrid;
using Game.Map;
using Game.Net;
using Game.Players;
using Game.Units;
using UnityEngine;

namespace Game.Multiplayer
{
    // The turn feed's source (S14a): on the machine playing the turn (the lease holder, or the host in its own and the AI
    // turns) world events become FeedEvents for every remote viewer, each filtered by that viewer's fog (TurnFeedFilter
    // with ArmyVisibility.CanSee / VisionSystem.IsVisible), buffered and sent as one FeedBatch per viewer every
    // IntervalMs. The coordinator starts it with the turn and stops it at the turn's end (the rest is flushed then).
    // Only data: nothing here changes the world or the local picture.
    public sealed class TurnFeedProducer
    {
        public const long IntervalMs = 100;

        private readonly Action<FeedBatch> send;
        private readonly Func<long> canonSeq;
        private readonly Func<PlayerSetupData> currentPlayer;
        private readonly Func<IReadOnlyList<PlayerSetupData>> players;
        private readonly Func<ArmyData, byte[]> appearance;
        private readonly Func<long> clockMs;
        private readonly Action<string> log;

        private readonly List<PlayerSetupData> viewers = new List<PlayerSetupData>();
        // The armies each viewer sees now: the step event comes after the step, so "saw before" is kept here.
        private readonly Dictionary<PlayerSetupData, HashSet<int>> seen = new Dictionary<PlayerSetupData, HashSet<int>>();
        private readonly Dictionary<PlayerSetupData, List<FeedEventDto>> buffers = new Dictionary<PlayerSetupData, List<FeedEventDto>>();
        private bool running;
        private long lastFlushMs;

        // send: the batch to the host (a client) or straight to the viewer (the host). players: the match's players
        // (GameSession.Players); appearance: the army's frozen appearance bytes (AppearanceBytes); log: the debug line.
        public TurnFeedProducer(Action<FeedBatch> send, Func<long> canonSeq, Func<PlayerSetupData> currentPlayer,
            Func<IReadOnlyList<PlayerSetupData>> players = null, Func<ArmyData, byte[]> appearance = null,
            Func<long> clockMs = null, Action<string> log = null)
        {
            this.send = send ?? throw new ArgumentNullException(nameof(send));
            this.canonSeq = canonSeq ?? (() => 0);
            this.currentPlayer = currentPlayer ?? (() => null);
            this.players = players ?? (() => GameSession.Players);
            this.appearance = appearance ?? AppearanceBytes;
            this.clockMs = clockMs ?? MultiplayerServices.NowMs;
            this.log = log ?? (line => { if (Debug.isDebugBuild) Debug.Log(line); });
        }

        public bool IsRunning => running;

        // The turn starts on this machine: the viewers are the living remote humans except the player whose turn it is.
        public void Start()
        {
            if (running) Stop();
            running = true;
            lastFlushMs = clockMs();
            PlayerSetupData current = currentPlayer();
            IReadOnlyList<PlayerSetupData> all = players();
            if (all != null)
                foreach (PlayerSetupData p in all)
                    if (p != null && p.Control == PlayerControl.RemoteHuman && !p.IsEliminated && p != current)
                    {
                        viewers.Add(p);
                        buffers[p] = new List<FeedEventDto>();
                        var visible = new HashSet<int>();
                        foreach (ArmyData army in ArmyRegistry.AllArmies())
                            if (Watched(army) && ArmyVisibility.CanSee(p, army, army.Hex)) visible.Add(army.Id);
                        seen[p] = visible;
                    }
            ArmyRegistry.ArmyRelocated += OnRelocated;
            ArmyRegistry.ArmyRemoved += OnRemoved;
            ArmyActions.UnitDeployed += OnDeployed;
            StealthSystem.StealthChangedAt += OnStealthChangedAt;
            AviationCombatOperation.AnyStrikeCompleted += OnAirStrike;
            ExplosionAttack.Exploded += OnExplosion;
            BattleEngine.EncounterStarted += OnEncounterStarted;
            BattleEngine.EncounterFinalized += OnEncounterFinalized;
            InfrastructureActions.BaseFounded += OnBaseFounded;
            BuildingRegistry.VisualStateChanged += OnBuildingChanged;
            AiActivityFeed.Reported += OnActivity;
            VisionSystem.VisibilityChanged += OnVisibilityChanged;
        }

        // The turn ends here: what is buffered goes out, nothing more is collected.
        public void Stop()
        {
            if (!running) return;
            ArmyRegistry.ArmyRelocated -= OnRelocated;
            ArmyRegistry.ArmyRemoved -= OnRemoved;
            ArmyActions.UnitDeployed -= OnDeployed;
            StealthSystem.StealthChangedAt -= OnStealthChangedAt;
            AviationCombatOperation.AnyStrikeCompleted -= OnAirStrike;
            ExplosionAttack.Exploded -= OnExplosion;
            BattleEngine.EncounterStarted -= OnEncounterStarted;
            BattleEngine.EncounterFinalized -= OnEncounterFinalized;
            InfrastructureActions.BaseFounded -= OnBaseFounded;
            BuildingRegistry.VisualStateChanged -= OnBuildingChanged;
            AiActivityFeed.Reported -= OnActivity;
            VisionSystem.VisibilityChanged -= OnVisibilityChanged;
            Flush();
            running = false;
            viewers.Clear();
            seen.Clear();
            buffers.Clear();
        }

        // Every frame while the turn runs; a batch per viewer at most every IntervalMs.
        public void Tick(long nowMs)
        {
            if (!running || nowMs - lastFlushMs < IntervalMs) return;
            lastFlushMs = nowMs;
            Flush();
        }

        private void Flush()
        {
            long seq = canonSeq();
            foreach (PlayerSetupData viewer in viewers)
            {
                List<FeedEventDto> buffer = buffers[viewer];
                if (buffer.Count == 0) continue;
                send(new FeedBatch { ViewerPlayerId = viewer.PlayerId, CanonSeq = seq, Events = buffer.ToArray() });
                log("[MP] feed → " + viewer.PlayerId + ": " + buffer.Count + " events");
                buffer.Clear();
            }
        }

        // ---- Events ----

        private static bool Quiet => Game.Setup.MatchRestoreScope.IsRestoring;

        // Only armies with a marker of their own, as the map draws them (empty shells, containers and prisons are not).
        private static bool Watched(ArmyData army) => army != null && ArmyVisibility.HasMarker(army);

        private void OnRelocated(ArmyData army, HexCoord from, HexCoord to)
        {
            if (Quiet || !Watched(army)) return;
            foreach (PlayerSetupData viewer in viewers)
            {
                HashSet<int> visible = seen[viewer];
                bool saw = visible.Contains(army.Id);
                bool sees = ArmyVisibility.CanSee(viewer, army, to);
                byte[] bytes = !saw && sees ? appearance(army) : null;
                FeedEventDto? e = TurnFeedFilter.Step(army.Id, army.Owner?.PlayerId, saw, sees, from, to, bytes);
                Track(visible, army.Id, sees);
                if (e.HasValue) AddStep(viewer, e.Value);
            }
        }

        // A new army, a member deployed into one, a member leaving stealth: whoever starts or stops seeing it, sees that.
        private void Reconcile(ArmyData army)
        {
            if (!Watched(army)) return;
            foreach (PlayerSetupData viewer in viewers) Reconcile(viewer, army);
        }

        private void Reconcile(PlayerSetupData viewer, ArmyData army)
        {
            HashSet<int> visible = seen[viewer];
            bool saw = visible.Contains(army.Id);
            bool sees = ArmyRegistry.IsRegistered(army) && ArmyVisibility.CanSee(viewer, army, army.Hex);
            if (saw == sees) return;
            byte[] bytes = sees ? appearance(army) : null;
            FeedEventDto? e = TurnFeedFilter.Step(army.Id, army.Owner?.PlayerId, saw, sees, army.Hex, army.Hex, bytes);
            Track(visible, army.Id, sees);
            if (e.HasValue) Add(viewer, e.Value);
        }

        // The viewer's own sight changed (an army or a building of theirs was lost, or the turn's player gave or took
        // vision): every army they now see or no longer see.
        private void OnVisibilityChanged(PlayerSetupData player)
        {
            if (Quiet || player == null || !seen.ContainsKey(player)) return;
            foreach (ArmyData army in ArmyRegistry.AllArmies())
                if (Watched(army)) Reconcile(player, army);
        }

        private void OnDeployed(ArmyData army, UnitData unit)
        {
            if (!Quiet) Reconcile(army);
        }

        private void OnStealthChangedAt(HexCoord hex)
        {
            if (Quiet) return;
            foreach (ArmyData army in ArmyRegistry.AllAt(hex)) Reconcile(army);
        }

        private void OnRemoved(ArmyData army)
        {
            if (Quiet || army == null) return;
            // The event carries no reason: a removal the viewer saw shows as destroyed (Protocol.md §3.6).
            foreach (PlayerSetupData viewer in viewers)
            {
                HashSet<int> visible = seen[viewer];
                FeedEventDto? e = TurnFeedFilter.Removed(visible.Contains(army.Id), army.Id, ArmyGoneReason.Destroyed, army.Hex);
                visible.Remove(army.Id);
                if (e.HasValue) Add(viewer, e.Value);
            }
        }

        private void OnAirStrike(ArmyData airArmy, HexCoord hex) => Strike(hex, hex, StrikeKind.Air);

        // From where the launcher stands (an anti-air blast comes from the AA's hex) to the blast's hex.
        private void OnExplosion(ExplosionAttack blast) =>
            Strike(blast.LauncherArmy != null ? blast.LauncherArmy.Hex : blast.Hex, blast.Hex,
                blast.Launcher != null && blast.Launcher.IsAviation ? StrikeKind.Bomb : StrikeKind.Missile);

        private void Strike(HexCoord from, HexCoord to, StrikeKind kind)
        {
            if (Quiet) return;
            foreach (PlayerSetupData viewer in viewers)
            {
                FeedEventDto? e = TurnFeedFilter.Strike(VisionSystem.IsVisible(viewer, from), VisionSystem.IsVisible(viewer, to),
                    from, to, (byte)kind);
                if (e.HasValue) Add(viewer, e.Value);
            }
        }

        private void OnEncounterStarted(BattleState state) => Battle(state, null);

        private void OnEncounterFinalized(BattleState state, BattleEncounterFinalization result) =>
            Battle(state, result.Survivor?.Owner?.PlayerId ?? "");

        private void Battle(BattleState state, string winner)
        {
            if (Quiet || state == null) return;
            foreach (PlayerSetupData viewer in viewers)
            {
                FeedEventDto? e = TurnFeedFilter.Battle(VisionSystem.IsVisible(viewer, state.BattleHex), state.BattleHex,
                    state.Attacker?.Owner?.PlayerId, state.Defender?.Owner?.PlayerId, winner);
                if (e.HasValue) Add(viewer, e.Value);
            }
        }

        private void OnBaseFounded(BuildingData building)
        {
            if (building != null) OnBuildingChanged(building.Hex, building);
        }

        // building null: the hex's building is gone. Raised before the change can remove a viewer's vision of the hex.
        private void OnBuildingChanged(HexCoord hex, BuildingData building)
        {
            if (Quiet) return;
            foreach (PlayerSetupData viewer in viewers)
            {
                FeedEventDto? e = TurnFeedFilter.Building(VisionSystem.IsVisible(viewer, hex), hex, building?.Owner?.PlayerId,
                    building?.CatalogSource?.authoredKey);
                if (e.HasValue) Add(viewer, e.Value);
            }
        }

        // What the AI is busy with, without any place: every viewer gets it.
        private void OnActivity(AiActivity activity)
        {
            if (Quiet) return;
            foreach (PlayerSetupData viewer in viewers)
                Add(viewer, new FeedEventDto
                {
                    Kind = FeedEventKind.TurnActivity, PlayerId = currentPlayer()?.PlayerId, Subkind = (byte)activity,
                    Text = AiActivityFeed.Phrase(activity),
                });
        }

        // ---- Buffer ----

        private static void Track(HashSet<int> visible, int armyId, bool sees)
        {
            if (sees) visible.Add(armyId);
            else visible.Remove(armyId);
        }

        private void Add(PlayerSetupData viewer, FeedEventDto e)
        {
            e.AtMs = clockMs();
            buffers[viewer].Add(e);
        }

        // Consecutive steps of one army the viewer watches become one path (up to the wire's hex list limit, HexDto.MaxArray).
        private void AddStep(PlayerSetupData viewer, FeedEventDto e)
        {
            List<FeedEventDto> buffer = buffers[viewer];
            if (e.Kind == FeedEventKind.ArmyPath && buffer.Count > 0)
            {
                FeedEventDto last = buffer[buffer.Count - 1];
                if (last.Kind == FeedEventKind.ArmyPath && last.ArmyId == e.ArmyId && last.Hexes.Length < HexDto.MaxArray)
                {
                    var hexes = new HexDto[last.Hexes.Length + e.Hexes.Length];
                    last.Hexes.CopyTo(hexes, 0);
                    e.Hexes.CopyTo(hexes, last.Hexes.Length);
                    last.Hexes = hexes;
                    buffer[buffer.Count - 1] = last;
                    return;
                }
            }
            Add(viewer, e);
        }

        // ---- Appearance ----

        // The army's marker as the viewer will draw it (Game.Saves.MatchPresentationCodec.CaptureLiveAppearance). null: no
        // marker, or it cannot be written — the viewer then draws the owner's default marker (S14b).
        internal static byte[] AppearanceBytes(ArmyData army)
        {
            MapObjectVisual live = army?.Controller != null ? army.Controller.Visual : null;
            if (live == null) return null;
            try
            {
                byte[] bytes = Game.Saves.MatchPresentationCodec.CaptureLiveAppearance(live);
                return bytes.Length <= FeedEventDto.MaxAppearance ? bytes : null;
            }
            catch (Exception e)
            {
                Debug.LogWarning("[MP] feed: no appearance for army " + army.Id + ": " + e.Message);
                return null;
            }
        }
    }
}
