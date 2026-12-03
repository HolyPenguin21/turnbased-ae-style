using System;
using System.Collections.Generic;
using System.Linq;
using Game.Core;
using Game.Map;
using Game.Net;
using Game.Saves;
using Game.Setup;
using Game.Turns;
using Game.UI;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Game.Multiplayer
{
    // The owners of the open Game scene an in-place apply works on, and the reload it falls back to. The scene's by default
    // (Find); tests give their own inactive world and record the reload instead of loading a scene.
    internal sealed class InPlaceApplyScene
    {
        public GameConfig Config;
        public HexMap Map;
        public GameTurnController Turns;
        public HexSelectionController Selection;
        // The fallback (MatchSnapshotService.ApplyByReload / ApplyFinalByReload): it decodes the envelope anew.
        public Action<MatchSnapshotEnvelope, bool, MatchSaveValidation, bool> Reload = MatchSnapshotService.ApplyByReload;
        public Action<MatchFinished> ReloadFinal = MatchSnapshotService.ApplyFinalByReload;
        // Tests: a failure injected after the reset (the scene and the match state are empty, the source is prepared).
        public Action AfterReset;

        public static InPlaceApplyScene Find()
        {
            GameTurnController turns = MatchSnapshotService.SceneTurns();
            return new InPlaceApplyScene
            {
                Turns = turns, Config = turns != null ? turns.SaveConfiguration : null,
                Map = MatchSaveApplication.SceneMap(), Selection = MatchSaveApplication.SceneSelection(),
            };
        }
    }

    // Applies an online snapshot in the open Game scene (S12): the scene's runtime objects of the outgoing world are reset
    // in one fixed order, the match state is reset the way a scene load resets it, and the same restore a loaded scene
    // runs (MatchRestoreCoordinator.RestoreInto) builds the incoming world — no loading screen; the camera, the chat, the
    // HUD and the fog stay. Every check of the envelope runs before the scene is touched, with the caller's mode and flag.
    // A scene that cannot take it now (a battle, a moving army, an open decision, a load) and a failure after the reset
    // fall back to the reload, which decodes the envelope again with the same mode and flag (a restore source is consumed
    // once). The turn authority hears of a completed restore through OnRestoreCompleted, as after a load.
    public static class MatchSnapshotApplier
    {
        internal const string InPlace = "in-place";
        // The curtain's fade after an in-place apply (the screen is black for the frame of the apply).
        internal const float FadeSeconds = 0.15f;

        // false: a battle, an army's movement or an open decision is under way, or the scene is loading or restoring.
        public static bool CanApplyInPlace(out string why) => CanApplyInPlace(InPlaceApplyScene.Find(), out why);

        internal static bool CanApplyInPlace(InPlaceApplyScene scene, out string why)
        {
            why = SceneBlockingReason(scene);
            return why == null;
        }

        // An incoming snapshot (with the duplicate filter) or, with hostRollback, the host's own canon (RestoreHostCanon).
        public static void ApplyInPlace(MatchSnapshotEnvelope e, bool mayAct,
            MatchSaveValidation validation = MatchSaveValidation.Settled, bool hostRollback = false) =>
            ApplyInPlace(e, mayAct, validation, hostRollback, InPlaceApplyScene.Find());

        internal static void ApplyInPlace(MatchSnapshotEnvelope e, bool mayAct, MatchSaveValidation validation,
            bool hostRollback, InPlaceApplyScene scene)
        {
            // The scene first: a scene that cannot take it goes the reload's way at once (its checks are the same).
            if (!CanApplyInPlace(scene, out string why))
            {
                Debug.Log("[MP] Canon " + (e != null ? e.CanonSeq : 0) + " by reload: " + why);
                scene.Reload(e, mayAct, validation, hostRollback);
                return;
            }
            MatchSnapshotService.AcceptResult result = MatchSnapshotService.TryAccept(e, validation, scene.Config,
                out IMatchRestoreSource source, out string error, hostRollback);
            if (result == MatchSnapshotService.AcceptResult.IgnoredDuplicate) return;
            if (result == MatchSnapshotService.AcceptResult.Rejected) { MatchSnapshotService.OnRejected(e, error, hostRollback); return; }
            if (!SameMap(scene.Map, source.Map))
            {
                Debug.LogWarning("[MP] Canon " + e.CanonSeq + " has another map: applying it by reload");
                scene.Reload(e, mayAct, validation, hostRollback);
                return;
            }
            MatchSnapshotService.BeginApply(e.CanonSeq);
            Run(scene, source, e.Phase, mayAct, validation, "canon " + e.CanonSeq,
                () => scene.Reload(e, mayAct, validation, hostRollback));
        }

        // The finished match's map (S11b, Protocol.md §3.10): checked, FinalReview all the way, no turn, no canon number;
        // the fallback keeps the package (ApplyFinalByReload checks and decodes it anew).
        public static void ApplyFinalInPlace(MatchFinished m) => ApplyFinalInPlace(m, InPlaceApplyScene.Find());

        internal static void ApplyFinalInPlace(MatchFinished m, InPlaceApplyScene scene)
        {
            if (!CanApplyInPlace(scene, out string why))
            {
                Debug.Log("[MP] The final map by reload: " + why);
                scene.ReloadFinal(m);
                return;
            }
            if (!MatchSnapshotService.TryBeginFinal(m, scene.Config, out IMatchRestoreSource source)) return;
            if (!SameMap(scene.Map, source.Map))
            {
                Debug.LogWarning("[MP] The final map has another map: applying it by reload");
                scene.ReloadFinal(m);
                return;
            }
            Run(scene, source, SnapshotPhase.Settled, mayAct: false, MatchSaveValidation.FinalReview, "the final map",
                () => scene.ReloadFinal(m));
        }

        // Why the open scene cannot take a world now; null = it can.
        private static string SceneBlockingReason(InPlaceApplyScene scene)
        {
            if (scene == null || scene.Config == null || scene.Map == null || scene.Turns == null || scene.Selection == null)
                return "there is no match scene";
            if (SceneLoadCurtain.IsLoading) return "a scene is loading";
            if (GameSession.Stage != MatchSessionStage.Running) return "the match is not running";
            return BlockingReason(scene.Turns.ReadSaveConditions(), scene.Turns.IsCombatPresentationActive);
        }

        // The rule on the scene's own conditions: whatever the reset would cut off in the middle — a battle (or its
        // screen), an army on its way, a decision or a card/production operation still open, a restore.
        internal static string BlockingReason(MatchSaveConditions c, bool combatShown)
        {
            if (c.Restoring) return "a restore is under way";
            if (c.Combat || combatShown) return "a battle is under way";
            if (c.Moving) return "an army is moving";
            if (c.BlockingDecision) return "a decision is open";
            if (c.CardOperation || c.Production) return "a card or production operation is open";
            return null;
        }

        // The terrain of the open scene is not rebuilt: the snapshot must have the same map (always so within a match).
        private static bool SameMap(HexMap map, HexMapLayout layout)
        {
            HexMapLayout current = map != null ? map.Layout : null;
            return current != null && layout != null
                && OnlineSetupAuthority.LayoutHash(current).SequenceEqual(OnlineSetupAuthority.LayoutHash(layout));
        }

        // The reset and the restore. The order of the resets is fixed (S12 §4 step 3); the match state is reset after
        // them, through the same entry a loaded scene's Awake uses (GameSession.InitializeWorld: a new generation, so the
        // outgoing world's coroutines that check IsCurrent end, and MatchStateInventory.ResetForNewMatch).
        private static void Run(InPlaceApplyScene scene, IMatchRestoreSource source, SnapshotPhase phase, bool mayAct,
            MatchSaveValidation validation, string what, Action fallback)
        {
            MatchSnapshotService.StartTiming(InPlace);
            bool covered = Cover();
            MatchSnapshotService.EnterInPlace();
            try
            {
                Debug.Log("[MP] Applying " + what + " in place");
                // The roots live in the scene (a reload destroys them): taken before the reset, destroyed after it (the
                // reset's statistics still read them).
                PlayerRoot[] roots = PlayerRootRegistry.Roots();
                foreach (IMatchSceneReset reset in ResetOrder(scene)) reset.ResetForSnapshot();
                MatchStateInventory.CancelWorldOperations();
                if (!GameSession.TryPrepareRestore(source, scene.Config, out string error, phase, mayAct, validation))
                    throw new InvalidOperationException(error);
                GameSession.InitializeWorld(scene.Turns.gameObject.scene.handle.GetRawData());
                foreach (PlayerRoot root in roots)
                {
                    if (root == null) continue;
                    root.gameObject.SetActive(false);   // gone at once (Destroy in Play Mode waits for the frame's end)
                    UnityObjectLifetime.Destroy(root.gameObject);
                }
                MatchSceneAssembly.ConfigureWorld(scene.Config, scene.Map);
                // The picture is new, as after a load: the connection lines of the old one are gone (the coordinator
                // shows them again over the restored world).
                scene.Turns.TurnAuthority?.Attach(scene.Turns);
                scene.AfterReset?.Invoke();
                MatchRestoreCoordinator.RestoreInto(GameSession.PendingRestore, scene.Config, scene.Map, scene.Turns,
                    scene.Selection, phase, mayAct);
            }
            catch (Exception ex)
            {
                Debug.LogException(ex);
                Debug.LogWarning("[MP] The in-place apply of " + what + " failed: reloading the scene");
                fallback();
            }
            finally
            {
                MatchSnapshotService.LeaveInPlace();
                Uncover(covered);
            }
        }

        // The fixed order of S12 §4 step 3: GameTurnController → AviationCombatPresenter → BattleScreenUI → CardHandUI →
        // HexSelectionController (it owns the move arrow) → MapEventDisplay → MapResourceDisplay → SandstormMapLayer.
        internal static IReadOnlyList<IMatchSceneReset> ResetOrder(InPlaceApplyScene scene)
        {
            var order = new List<IMatchSceneReset>();
            Add(order, scene.Turns);
            Add(order, scene.Selection != null ? scene.Selection.AviationCombatPresenter : null);
            Add(order, scene.Turns != null ? scene.Turns.SceneBattleScreen : null);
            Add(order, scene.Turns != null ? scene.Turns.SceneCardHand : null);
            Add(order, scene.Selection);
            Add(order, scene.Map != null ? scene.Map.GetComponent<MapEventDisplay>() : null);
            Add(order, scene.Map != null ? scene.Map.GetComponent<MapResourceDisplay>() : null);
            Add(order, scene.Map != null ? scene.Map.GetComponent<SandstormMapLayer>() : null);
            return order;
        }

        // Unity's null: a destroyed or missing component is skipped.
        private static void Add(List<IMatchSceneReset> order, Object component)
        {
            if (component != null && component is IMatchSceneReset reset) order.Add(reset);
        }

        // Black for the frame of the apply, then a short fade (the existing curtain, no picture). Edit mode (tests) has no
        // screen to cover.
        private static bool Cover()
        {
            if (!Application.isPlaying) return false;
            SceneLoadCurtain.Show();
            return true;
        }

        // A fallback reload keeps the curtain: Release does nothing while a scene loads.
        private static void Uncover(bool covered)
        {
            if (covered) SceneLoadCurtain.Release(FadeSeconds);
        }
    }
}
