using UnityEngine;

namespace MistIsles.World
{
    /// <summary>
    /// The stylized palm trees came without colliders, so the player walked straight through
    /// their trunks. When a scene loads, every palm mesh (named Palm_*, highest level of detail)
    /// without a collider gets a solid trunk: a capsule fitted to the lower part of the tree.
    /// The leaves stay walk-through. Nothing in the scene file changes.
    /// </summary>
    public static class PalmColliders
    {
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void AddTrunks()
        {
            int added = 0;
            foreach (MeshFilter mf in Object.FindObjectsByType<MeshFilter>(FindObjectsSortMode.None))
            {
                string n = mf.gameObject.name;
                if (!n.StartsWith("Palm_") || n.Contains("LOD1") || n.Contains("LOD2") || n.Contains("LOD3"))
                    continue;
                Transform root = mf.transform;
                if (root.GetComponentInParent<Collider>() != null || root.GetComponentInChildren<CapsuleCollider>() != null)
                    continue;
                Renderer r = mf.GetComponent<Renderer>();
                if (r == null)
                    continue;
                Bounds b = r.bounds;
                float height = b.size.y;
                if (height < 1f)
                    continue;

                var trunk = new GameObject("MistIsles_PalmTrunk");
                trunk.transform.SetParent(root, true);
                // the mesh pivot sits at the foot of the trunk (the leaves lean away from it)
                trunk.transform.position = new Vector3(root.position.x, b.min.y, root.position.z);
                trunk.transform.rotation = Quaternion.identity;
                CapsuleCollider cap = trunk.AddComponent<CapsuleCollider>();
                float radius = Mathf.Clamp(Mathf.Min(b.size.x, b.size.z) * 0.06f, 0.22f, 0.5f);
                float trunkHeight = height * 0.55f;
                cap.direction = 1;
                cap.radius = radius / Mathf.Max(0.01f, trunk.transform.lossyScale.x);
                cap.height = trunkHeight / Mathf.Max(0.01f, trunk.transform.lossyScale.y);
                cap.center = new Vector3(0f, cap.height * 0.5f, 0f);
                added++;
            }
            if (added > 0)
                Debug.Log($"[Mist Isles] Added solid trunks to {added} palm trees.");
        }
    }
}
