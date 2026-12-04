using System;
using System.Collections;
using System.Collections.Generic;
using Game.Core;
using Game.HexGrid;
using Game.Map;
using Game.Net;
using Game.Saves;
using Game.Setup;
using Game.Turns;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Game.Multiplayer
{
    // The turn feed at the viewer (S14b): another machine's turn, already filtered by this player's fog (TurnFeedProducer),
    // is played here as a picture over the unchanged world — ghost markers walk the hexes, a battle shows a marker, a
    // strike an arrow, a changed building a short highlight, the AI's phrase goes under "Current turn". Nothing here
    // changes the world: the live and the remembered marker of an army with a ghost are only hidden, and the whole picture
    // goes with the world it was drawn over (ResetForSnapshot: the in-place apply of a canon, of the host's rollback or of
    // the final map; a reload makes a new scene). The camera is never moved. OnlineMatchLauncher binds Enqueue to the
    // match's coordinator.
    public sealed class TurnFeedPresenter : MonoBehaviour, IMatchSceneReset
    {
        private const float HighlightSeconds = 1f;
        private const float StrikeSteps = 2f;   // a strike's arrow stays this many steps

        [SerializeField] private Transform ghostRoot;
        [SerializeField] private GameObject battleMarkerPrefab;
        [SerializeField] private float stepSeconds = 0.35f;

        private readonly FeedQueue queue = new FeedQueue();
        private readonly FeedGhostRegistry ghosts = new FeedGhostRegistry();
        // The markers this world shows for an army with a ghost (its live one, the viewer's remembered one), hidden, with
        // whether they showed before; by army.
        private readonly Dictionary<int, List<(MapObjectVisual Marker, bool WasVisible)>> hidden =
            new Dictionary<int, List<(MapObjectVisual, bool)>>();
        private readonly Dictionary<HexCoord, GameObject> battleMarkers = new Dictionary<HexCoord, GameObject>();
        private readonly List<GameObject> highlights = new List<GameObject>();
        private MoveArrowMarker pathArrow, strikeArrow;
        private Coroutine playing;
        private HexMap map;
        private GameTurnController turns;
        private HexSelectionController selection;

        private Transform Root => ghostRoot != null ? ghostRoot : transform;

        private void OnDisable() => ClearAll();

        private void OnDestroy()
        {
            if (pathArrow != null) UnityObjectLifetime.Destroy(pathArrow.gameObject);
            if (strikeArrow != null) UnityObjectLifetime.Destroy(strikeArrow.gameObject);
        }

        // The in-place apply resets the scene before another world is restored into it (MatchSnapshotApplier.ResetOrder).
        public void ResetForSnapshot() => ClearAll();

        // A batch for this machine's player. The coordinator may still hold this method after the scene was unloaded.
        public void Enqueue(FeedBatch batch)
        {
            if (this == null || !isActiveAndEnabled || batch?.Events == null) return;
            queue.Enqueue(batch.Events, MultiplayerServices.NowMs());
            if (playing == null) playing = StartCoroutine(Play());
        }

        // The picture goes: every ghost, marker and arrow, the hidden markers that still exist show as before, nothing
        // waits any more.
        public void ClearAll()
        {
            StopAllCoroutines();
            playing = null;
            queue.Clear();
            foreach (int id in new List<int>(ghosts.Ids)) DestroyGhost(id);
            ghosts.Clear();
            foreach (var markers in hidden.Values)
                foreach (var marker in markers)
                    if (marker.Marker != null) marker.Marker.SetVisible(marker.WasVisible);
            hidden.Clear();
            foreach (GameObject marker in battleMarkers.Values)
                if (marker != null) UnityObjectLifetime.Destroy(marker);
            battleMarkers.Clear();
            foreach (GameObject highlight in highlights)
                if (highlight != null) UnityObjectLifetime.Destroy(highlight);
            highlights.Clear();
            if (pathArrow != null) pathArrow.Hide();
            if (strikeArrow != null) strikeArrow.Hide();
        }

        // ---- Playback ----

        // The events one after another. The nested steps are run here, so that an error in one event's picture is logged
        // and the next event plays (a failed nested coroutine would stop the whole queue).
        private IEnumerator Play()
        {
            var pending = new Stack<IEnumerator>();
            while (true)
            {
                if (pending.Count == 0)
                {
                    if (!queue.TryDequeue(out FeedEventDto e)) break;
                    if (Map == null) continue;
                    KeepHidden();
                    IEnumerator shown = null;
                    try { shown = Show(e); }
                    catch (Exception ex) { Debug.LogException(ex); }
                    if (shown != null) pending.Push(shown);
                    continue;
                }
                object step;
                try
                {
                    IEnumerator active = pending.Peek();
                    if (!active.MoveNext()) { pending.Pop(); continue; }
                    step = active.Current;
                }
                catch (Exception ex)
                {
                    Debug.LogException(ex);
                    pending.Clear();
                    continue;
                }
                if (step is IEnumerator nested) pending.Push(nested);
                else yield return step;
            }
            playing = null;
        }

        // One event: instant ones return null, the others the routine that plays them.
        private IEnumerator Show(FeedEventDto e)
        {
            switch (e.Kind)
            {
                case FeedEventKind.ArmyAppeared: return Appear(e);
                case FeedEventKind.ArmyPath: return Walk(e);
                case FeedEventKind.ArmyGone: return Gone(e);
                case FeedEventKind.BattleAt: Battle(e); return null;
                case FeedEventKind.Strike: return Strike(e);
                case FeedEventKind.BuildingChanged: Highlight(e); return null;
                case FeedEventKind.TurnActivity: Activity(e); return null;
                default: return null;
            }
        }

        // The time of one step now: a third of it while the picture is more than FeedQueue.CatchUpLagMs behind.
        private float StepSeconds => stepSeconds / queue.Speed(MultiplayerServices.NowMs());

        private IEnumerator Appear(FeedEventDto e)
        {
            if (!TryHex(e, 0, out HexCoord hex)) yield break;
            bool existed = ghosts.TryGet(e.ArmyId, out MapObjectVisual known) && known != null;
            MapObjectVisual ghost = Ghost(e.ArmyId, e.Appearance);
            if (ghost == null) yield break;
            if (existed) { yield return MoveTo(ghost, hex); yield break; }
            ghost.transform.position = WorldAt(hex, ghost.transform.position.y);
        }

        private IEnumerator Walk(FeedEventDto e)
        {
            MapObjectVisual ghost = Ghost(e.ArmyId, e.Appearance);
            if (ghost == null || e.Hexes == null || e.Hexes.Length == 0) yield break;
            var hexes = new List<HexCoord> { Map.WorldToHex(ghost.transform.position) };
            foreach (HexDto hex in e.Hexes) hexes.Add(hex.ToHex());
            Arrow(ref pathArrow, "Feed Path Arrow").ShowRoute(MoveArrowMarker.RoutePoints(Map, hexes),
                Config != null ? Config.moveArrowMoveColor : Color.white);
            foreach (HexDto hex in e.Hexes) yield return MoveTo(ghost, hex.ToHex());
            pathArrow.Hide();
        }

        // LeftView: the ghost goes to where the army was last seen, then disappears; Destroyed and Merged: at once (a
        // destroyed one with the marker's own destruction effect, played on the ghost).
        private IEnumerator Gone(FeedEventDto e)
        {
            MapObjectVisual ghost = Ghost(e.ArmyId, null);
            if (ghost == null) yield break;
            var reason = (ArmyGoneReason)e.Subkind;
            if (reason == ArmyGoneReason.LeftView && TryHex(e, 0, out HexCoord hex)) yield return MoveTo(ghost, hex);
            ArmyDestructionEffect.Appearance effect = reason == ArmyGoneReason.Destroyed ? ArmyDestructionEffect.Capture(ghost) : null;
            DestroyGhost(e.ArmyId);
            ArmyDestructionEffect.Play(effect);
        }

        private void Battle(FeedEventDto e)
        {
            if (!TryHex(e, 0, out HexCoord hex)) return;
            battleMarkers.TryGetValue(hex, out GameObject marker);
            if (e.WinnerPlayerId != null)
            {
                if (marker != null) UnityObjectLifetime.Destroy(marker);
                battleMarkers.Remove(hex);
                return;
            }
            if (marker != null || battleMarkerPrefab == null) return;
            battleMarkers[hex] = Instantiate(battleMarkerPrefab, Map.HexToWorld(hex), battleMarkerPrefab.transform.rotation, Root);
        }

        // From the launcher to the target; an end the viewer does not see is on the screen's edge, out along the line from
        // the screen's centre through the end it sees.
        private IEnumerator Strike(FeedEventDto e)
        {
            int next = 0;
            Vector3? from = e.HasFrom && TryHex(e, next++, out HexCoord a) ? Map.HexToWorld(a) : (Vector3?)null;
            Vector3? to = e.HasTo && TryHex(e, next, out HexCoord b) ? Map.HexToWorld(b) : (Vector3?)null;
            if (from == null && to == null) yield break;
            Vector3 start = from ?? ScreenEdgeBeyond(to.Value);
            Vector3 end = to ?? ScreenEdgeBeyond(from.Value);
            MoveArrowMarker arrow = Arrow(ref strikeArrow, "Feed Strike Arrow");
            arrow.ShowRoute(new[] { start, end }, Config != null ? Config.moveArrowAttackColor : Color.red);
            yield return new WaitForSeconds(StepSeconds * StrikeSteps);
            arrow.Hide();
        }

        private void Highlight(FeedEventDto e)
        {
            if (!TryHex(e, 0, out HexCoord hex)) return;
            HexShaderHighlight highlight = HexShaderHighlight.CreateSelectionMarker(Root, "Feed Building Highlight");
            highlight.ShowAt(Map.HexToWorld(hex), Map.OuterRadius);
            highlights.Add(highlight.gameObject);
            StartCoroutine(RemoveAfter(highlight.gameObject, HighlightSeconds));
        }

        private IEnumerator RemoveAfter(GameObject item, float seconds)
        {
            yield return new WaitForSeconds(seconds);
            highlights.Remove(item);
            if (item != null) UnityObjectLifetime.Destroy(item);
        }

        private void Activity(FeedEventDto e)
        {
            if (Turns != null) Turns.ShowOtherTurnActivity(NetMatchContext.FindPlayer(e.PlayerId), e.Text);
        }

        // ---- Ghosts ----

        // The army's ghost: the existing one, else a frozen copy of its live marker here, else the marker the event
        // brought; null when there is neither. The army's own markers here (live, remembered) are hidden behind it.
        private MapObjectVisual Ghost(int armyId, byte[] appearance)
        {
            if (ghosts.TryGet(armyId, out MapObjectVisual ghost) && ghost != null) return ghost;
            ghosts.Remove(armyId);
            MapObjectVisual live = LiveMarker(armyId);
            if (live != null) ghost = live.CreateFrozenSnapshot(Root);
            else if (appearance != null)
            {
                try
                {
                    ghost = MatchPresentationCodec.RestoreAppearance(appearance);
                    ghost.transform.SetParent(Root, true);
                }
                catch (Exception ex)
                {
                    Debug.LogWarning("[MP] feed: no ghost for army " + armyId + ": " + ex.Message);
                    return null;
                }
            }
            if (ghost == null) return null;
            Hide(armyId, live);
            Hide(armyId, Selection != null ? Selection.RememberedArmyMarker(NetMatchContext.LocalPlayer, armyId) : null);
            ghost.name = "Feed Ghost " + armyId;
            ghost.SetVisible(true);
            ghosts.Add(armyId, ghost);
            return ghost;
        }

        private void DestroyGhost(int armyId)
        {
            if (ghosts.TryGet(armyId, out MapObjectVisual ghost) && ghost != null) UnityObjectLifetime.Destroy(ghost.gameObject);
            ghosts.Remove(armyId);
        }

        // The army's live marker in this world (read only).
        private static MapObjectVisual LiveMarker(int armyId)
        {
            foreach (ArmyData army in ArmyRegistry.AllArmies())
                if (army.Id == armyId)
                    return army.Controller != null ? army.Controller.Visual : null;
            return null;
        }

        private void Hide(int armyId, MapObjectVisual marker)
        {
            if (marker == null) return;
            if (!hidden.TryGetValue(armyId, out var markers)) hidden[armyId] = markers = new List<(MapObjectVisual, bool)>();
            if (!markers.Exists(m => m.Marker == marker)) markers.Add((marker, marker.IsVisible));
            marker.SetVisible(false);
        }

        // A map refresh may show a hidden marker again: the ghost stands for it until the world is replaced.
        private void KeepHidden()
        {
            foreach (var markers in hidden.Values)
                foreach (var marker in markers)
                    if (marker.Marker != null && marker.Marker.IsVisible) marker.Marker.SetVisible(false);
        }

        // One step: to a neighbouring hex (or the same one) in StepSeconds, further at once (a gap in what the viewer saw).
        private IEnumerator MoveTo(MapObjectVisual ghost, HexCoord hex)
        {
            Vector3 from = ghost.transform.position;
            Vector3 to = WorldAt(hex, from.y);
            if (HexGridMath.Distance(Map.WorldToHex(from), hex) > 1) { ghost.transform.position = to; yield break; }
            float duration = Mathf.Max(0.01f, StepSeconds);
            for (float t = 0f; t < duration; t += Time.deltaTime)
            {
                if (ghost == null) yield break;
                ghost.transform.position = Vector3.Lerp(from, to, t / duration);
                yield return null;
            }
            if (ghost != null) ghost.transform.position = to;
        }

        // ---- Scene ----

        private HexMap Map => map != null ? map : map = MatchSaveApplication.SceneMap();
        private GameTurnController Turns => turns != null ? turns : turns = MatchSnapshotService.SceneTurns();
        private HexSelectionController Selection => selection != null ? selection : selection = MatchSaveApplication.SceneSelection();
        private GameConfig Config => Turns != null ? Turns.SaveConfiguration : null;

        private Vector3 WorldAt(HexCoord hex, float height)
        {
            Vector3 world = Map.HexToWorld(hex);
            world.y = height;
            return world;
        }

        private static bool TryHex(FeedEventDto e, int index, out HexCoord hex)
        {
            bool has = e.Hexes != null && index < e.Hexes.Length;
            hex = has ? e.Hexes[index].ToHex() : default;
            return has;
        }

        private MoveArrowMarker Arrow(ref MoveArrowMarker arrow, string name) =>
            arrow != null ? arrow : arrow = MoveArrowMarker.Create(Root, name, Config);

        // Where the line from the screen's centre through a seen point leaves the screen, on the ground (the point itself
        // when there is no camera).
        private static Vector3 ScreenEdgeBeyond(Vector3 seen)
        {
            Camera camera = Camera.main;
            if (camera == null) return seen;
            var centre = new Vector2(Screen.width * 0.5f, Screen.height * 0.5f);
            Vector2 direction = (Vector2)camera.WorldToScreenPoint(seen) - centre;
            if (direction.sqrMagnitude < 1f) direction = Vector2.up;
            direction.Normalize();
            float reach = Mathf.Min(
                Mathf.Abs(direction.x) > 1e-4f ? centre.x / Mathf.Abs(direction.x) : float.MaxValue,
                Mathf.Abs(direction.y) > 1e-4f ? centre.y / Mathf.Abs(direction.y) : float.MaxValue);
            return MapGround.TryHit(camera, centre + direction * reach, out Vector3 edge) ? edge : seen;
        }
    }
}
