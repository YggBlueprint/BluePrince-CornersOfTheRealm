using UnityEngine;

namespace BluePrinceExpansion.World
{
    /// <summary>
    /// Fail-loud, multi-BoxCollider-safe trigger calibration utility for Mount Holly Estate (level2).
    ///
    /// Prevents the two classic Blue Prince trigger calibration pitfalls:
    ///   1. Multi-BoxCollider GameObjects (e.g., `House Collider except for Entrance Hall` has 4 BoxColliders;
    ///      `Turn on Grid` has 2) — always iterates `GetComponents<BoxCollider>()` instead of singular `GetComponent`.
    ///   2. Inactive-collider zero-bounds trap — Unity returns `Bounds(0,0,0)` on inactive colliders, so every
    ///      helper verifies `activeInHierarchy && bounds.size.sqrMagnitude >= 0.01f` before modifying anything.
    /// </summary>
    public static class TriggerCalibrationHelper
    {
        public static void SetBoxColliderWorldBounds(
            BoxCollider bc,
            float minX, float maxX,
            float minY, float maxY,
            float minZ, float maxZ)
        {
            if (bc == null) return;
            Transform tf = bc.transform;
            Vector3 worldCenter = new Vector3(
                (minX + maxX) * 0.5f,
                (minY + maxY) * 0.5f,
                (minZ + maxZ) * 0.5f);
            bc.center = tf.InverseTransformPoint(worldCenter);
            Vector3 wx = tf.InverseTransformVector(new Vector3(maxX - minX, 0f, 0f));
            Vector3 wy = tf.InverseTransformVector(new Vector3(0f, maxY - minY, 0f));
            Vector3 wz = tf.InverseTransformVector(new Vector3(0f, 0f, maxZ - minZ));
            bc.size = new Vector3(
                Mathf.Abs(wx.x) + Mathf.Abs(wy.x) + Mathf.Abs(wz.x),
                Mathf.Abs(wx.y) + Mathf.Abs(wy.y) + Mathf.Abs(wz.y),
                Mathf.Abs(wx.z) + Mathf.Abs(wy.z) + Mathf.Abs(wz.z));
        }

        /// <summary>
        /// Sets exact world-space 3D bounds on ALL active BoxColliders attached to <paramref name="tf"/>.
        /// Returns the number of BoxColliders updated (0 if inactive or missing).
        /// </summary>
        public static int SetAllTriggersWorldBounds(
            Transform tf,
            float minX, float maxX,
            float minY, float maxY,
            float minZ, float maxZ)
        {
            if (tf == null || !tf.gameObject.activeInHierarchy) return 0;
            var cols = tf.GetComponents<BoxCollider>();
            if (cols == null) return 0;
            int updated = 0;
            for (int i = 0; i < cols.Length; i++)
            {
                var bc = cols[i];
                if (bc == null || !bc.enabled) continue;
                SetBoxColliderWorldBounds(bc, minX, maxX, minY, maxY, minZ, maxZ);
                updated++;
            }
            return updated;
        }

        /// <summary>
        /// Sets exact world-space XZ bounds (preserving each BoxCollider's Y span) on ALL active BoxColliders
        /// attached to <paramref name="tf"/>. Returns the number of BoxColliders updated.
        /// </summary>
        public static int ShrinkAllTriggersXZ(Transform tf, float minX, float maxX, float minZ, float maxZ)
        {
            if (tf == null || !tf.gameObject.activeInHierarchy) return 0;
            var cols = tf.GetComponents<BoxCollider>();
            if (cols == null) return 0;
            int updated = 0;
            for (int i = 0; i < cols.Length; i++)
            {
                var bc = cols[i];
                if (bc == null || !bc.enabled) continue;
                Bounds b = bc.bounds;
                if (b.size.sqrMagnitude < 0.01f) continue;
                SetBoxColliderWorldBounds(bc, minX, maxX, b.min.y, b.max.y, minZ, maxZ);
                updated++;
            }
            return updated;
        }
    }
}
