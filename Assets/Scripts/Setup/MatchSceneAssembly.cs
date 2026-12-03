using System;
using Game.Core;
using Game.Map;
using UnityEngine;
namespace Game.Setup
{
    internal static class MatchSceneAssembly
    {
        internal static void ConfigureTutorial(Game.Turns.GameTurnController turns)
        {
            if (turns != null)
                Game.UI.TutorialHintController.Install(turns, turns.SceneCardHand, turns.SceneArmyViewer);
        }

        internal static void ConfigureWorld(IVisionRules config, HexMap map)
        {
            if (config == null || map == null) throw new InvalidOperationException("Match configuration or map is missing.");
            VisionSystem.Configure(config); MapObservationSystem.Configure(map);
            StealthSystem.TerrainMoveCostProvider = hex => map.TryGetTerrainAt(hex, out var terrain)
                && terrain != null ? Mathf.Max(1, terrain.moveCost) : 1;
            Game.Ai.AiMapMemory.EnsureSubscribed(map);
        }
        internal static void FailReconstruction(Exception exception, Game.Turns.GameTurnController turns)
            => Fail("Could not restore the saved match: ", exception, turns);
        // true: the online authority took the failure over; the match is not cleared and the scene stays (S10b).
        internal static bool FailReconstructionOrHandOff(Exception exception, Game.Turns.GameTurnController turns)
            => FailReconstructionOrHandOff(exception, turns, turns != null ? turns.TurnAuthority : null);
        // The authority named explicitly: a failure outside the scene (the snapshot service's preparation) has no
        // controller of the new world to ask.
        internal static bool FailReconstructionOrHandOff(Exception exception, Game.Turns.GameTurnController turns,
            Game.Turns.ITurnAuthority authority)
        {
            if (authority != null && authority.OnRestoreFailed(exception)) return true;
            FailReconstruction(exception, turns);
            return false;
        }
        // A new launch shares the cleanup but must not report itself as a failed restore.
        internal static void FailLaunch(Exception exception, Game.Turns.GameTurnController turns)
            => Fail("Could not start the match: ", exception, turns);
        private static void Fail(string prefix, Exception exception, Game.Turns.GameTurnController turns)
            => EndWithMessage(prefix + exception.Message, turns);
        // The match ends and the main menu shows the message when it opens (MainMenuController reads SetupError); the
        // caller loads the menu. Also the online match ended by its host (S11c).
        internal static void EndWithMessage(string message, Game.Turns.GameTurnController turns)
        {
            MatchStateInventory.EndMatch(turns);
            GameSession.SetupError = message;
        }
    }
}
