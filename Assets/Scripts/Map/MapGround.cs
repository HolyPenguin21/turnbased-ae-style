using UnityEngine;

namespace Game.Map
{
    // The map is flat at y = 0 (every scene element sits flat there, see GameConfig): where a ray or a screen point lands
    // on it is a plane intersection instead of a raycast against a baked ground collider, so picking cannot silently break
    // if that collider is missing, disabled or not regenerated. False for a ray parallel to the ground or pointing away.
    public static class MapGround
    {
        public static bool TryHit(Ray ray, out Vector3 point)
        {
            point = Vector3.zero;
            if (!new Plane(Vector3.up, Vector3.zero).Raycast(ray, out float enter)) return false;
            point = ray.GetPoint(enter);
            return true;
        }

        public static bool TryHit(Camera camera, Vector2 screenPoint, out Vector3 point)
        {
            point = Vector3.zero;
            return camera != null && TryHit(camera.ScreenPointToRay(screenPoint), out point);
        }
    }
}
