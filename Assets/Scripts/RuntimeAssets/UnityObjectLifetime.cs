using UnityEngine;

namespace Game.Core
{
    // Destroy for code that also runs outside Play Mode (EditMode tests, editor tools): Unity
    // refuses deferred Destroy there, so the object goes immediately.
    public static class UnityObjectLifetime
    {
        public static void Destroy(Object value)
        {
            if (value == null) return;
            if (Application.isPlaying) Object.Destroy(value);
            else Object.DestroyImmediate(value);
        }

        // A scene object that must be gone at once: hidden now (Destroy in Play Mode waits for the end of the frame, while
        // the caller may already build its replacement), destroyed as above.
        public static void Remove(GameObject value)
        {
            if (value == null) return;
            value.SetActive(false);
            Destroy(value);
        }
    }
}
