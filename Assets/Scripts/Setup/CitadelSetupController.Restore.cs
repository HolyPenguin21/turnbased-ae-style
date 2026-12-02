using System;
using Game.Core;
using UnityEngine;

namespace Game.Setup
{
    public partial class CitadelSetupController
    {
        // The scene coroutine owns navigation/input activation. Keep the restore transaction
        // and its failure cleanup together so every entry follows the same owner lifecycle.
        internal bool TryRestorePreparedMatch()
        {
            try
            {
                if (!string.IsNullOrEmpty(GameSession.SetupError))
                    throw new InvalidOperationException(GameSession.SetupError);
                ConfigureWorldSystems();
                MatchRestoreCoordinator.RestorePending(gameConfig, map, turnController, hexSelectionController);
                return true;
            }
            catch (Exception ex)
            {
                FailMatchRestore(ex);
                return false;
            }
        }

        // Online the turn authority may take a failed restore over (S10b): the match is not cleared, this scene does not
        // go to the menu, and the loading curtain stays until the next successful load.
        private bool _restoreHandedOff;
        private void FailMatchRestore(Exception exception)
        {
            Debug.LogException(exception);
            _restoreHandedOff = MatchSceneAssembly.FailReconstructionOrHandOff(exception, turnController);
        }

        private void FailMatchLaunch(Exception exception)
        {
            Debug.LogException(exception);
            MatchSceneAssembly.FailLaunch(exception, turnController);
        }
    }
}
