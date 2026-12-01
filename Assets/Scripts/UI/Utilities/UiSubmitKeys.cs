using System;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.UI;
using UnityEngine.SceneManagement;

namespace Game.UI
{
    // Enter belongs to the chat only (MP-D9): the keyboard never submits a selected button, toggle or dropdown,
    // in any scene or mode. The UI modules' Submit keeps the gamepad; Space confirms where a window handles it
    // itself (UIFocusUtility.WasSpacePressed). Applied to every InputSystemUIInputModule of each loaded scene.
    internal static class UiSubmitKeys
    {
        internal const string AnySubmitPath = "*/{Submit}";
        internal const string GamepadSubmitPath = "<Gamepad>/{Submit}";
        private const string KeyboardPrefix = "<Keyboard>";

        // Overrides only: the action assets themselves are not changed. Repeated calls change nothing.
        internal static void RemoveKeyboard(InputAction submit)
        {
            if (submit == null) return;
            var bindings = submit.bindings;
            for (int i = 0; i < bindings.Count; i++)
            {
                InputBinding binding = bindings[i];
                if (binding.isComposite || binding.isPartOfComposite) continue;
                string path = binding.path;
                string target;
                if (path == AnySubmitPath) target = GamepadSubmitPath;
                else if (path != null && path.StartsWith(KeyboardPrefix, StringComparison.OrdinalIgnoreCase)) target = string.Empty;
                else continue;
                if (binding.overridePath != target) submit.ApplyBindingOverride(i, target);
            }
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void Install()
        {
            SceneManager.sceneLoaded -= OnSceneLoaded;
            SceneManager.sceneLoaded += OnSceneLoaded;
        }

        private static void OnSceneLoaded(Scene scene, LoadSceneMode mode)
        {
            foreach (InputSystemUIInputModule module in UnityEngine.Object.FindObjectsByType<InputSystemUIInputModule>(FindObjectsInactive.Include))
                RemoveKeyboard(module.submit != null ? module.submit.action : null);
        }
    }
}
