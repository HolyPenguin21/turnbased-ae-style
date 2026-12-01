#if UNITY_INCLUDE_TESTS
using Game.UI;
using NUnit.Framework;
using UnityEngine.InputSystem;

namespace Game.EditorTests
{
    // Enter is the chat's key only: the UI Submit action loses its keyboard bindings and keeps the gamepad.
    public sealed class UiSubmitKeysTests
    {
        [Test]
        public void KeyboardIsRemovedFromSubmit()
        {
            var submit = new InputAction("Submit", InputActionType.Button, UiSubmitKeys.AnySubmitPath);
            submit.AddBinding("<Keyboard>/enter");
            submit.AddBinding("<Gamepad>/buttonSouth");
            try
            {
                UiSubmitKeys.RemoveKeyboard(submit);
                UiSubmitKeys.RemoveKeyboard(submit);   // a second scene load changes nothing

                Assert.That(submit.bindings[0].effectivePath, Is.EqualTo(UiSubmitKeys.GamepadSubmitPath));
                Assert.That(submit.bindings[1].effectivePath, Is.Empty);
                Assert.That(submit.bindings[2].effectivePath, Is.EqualTo("<Gamepad>/buttonSouth"));
                Assert.That(submit.bindings[0].path, Is.EqualTo(UiSubmitKeys.AnySubmitPath), "the asset binding itself stays");
            }
            finally { submit.Dispose(); }
        }
    }
}
#endif
