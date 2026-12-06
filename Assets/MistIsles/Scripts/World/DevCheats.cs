#if UNITY_EDITOR || DEVELOPMENT_BUILD
using MistIsles.Core;
using MistIsles.Player;
using MistIsles.UI;
using UnityEngine;
using UnityEngine.InputSystem;

namespace MistIsles.World
{
    /// <summary>
    /// Testing shortcuts, only in the Editor and development builds (never in a release build):
    ///   F8  free the island you are on (its raft appears)
    ///   F9  jump next to the nearest raft that is on the water
    /// </summary>
    public class DevCheats : MonoBehaviour
    {
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void Create()
        {
            if (FindAnyObjectByType<DevCheats>() != null)
                return;
            var go = new GameObject("MistIsles_DevCheats");
            go.AddComponent<DevCheats>();
        }

        private void Update()
        {
            Keyboard k = Keyboard.current;
            if (k == null)
                return;
            if (k.f8Key.wasPressedThisFrame)
                FreeIsland();
            if (k.f9Key.wasPressedThisFrame)
                JumpToRaft();
        }

        private static void FreeIsland()
        {
            Transform p = PlayerLocator.Player;
            IslandController island = p != null ? IslandController.At(p.position) : null;
            if (island == null)
                island = IslandController.PlayerIsland;
            if (island == null)
            {
                GameHUD.Toast("[Dev] Not on an island.", GameHUD.Neutral, 2f);
                return;
            }
            island.DevClear();
            GameHUD.Toast($"[Dev] {island.IslandName} freed.", GameHUD.Neutral, 2f);
        }

        private static void JumpToRaft()
        {
            Transform p = PlayerLocator.Player;
            if (p == null)
                return;
            RaftTravel best = null;
            float bestDist = float.MaxValue;
            foreach (RaftTravel r in FindObjectsByType<RaftTravel>(FindObjectsSortMode.None))
            {
                if (!r.Shown)
                    continue;
                float d = Vector3.Distance(p.position, r.RaftPosition);
                if (d < bestDist)
                {
                    bestDist = d;
                    best = r;
                }
            }
            if (best == null)
            {
                GameHUD.Toast("[Dev] No raft on the water yet (F8 frees the island first).", GameHUD.Neutral, 2.5f);
                return;
            }
            Vector3 to = best.RaftPosition - p.position;
            to.y = 0f;
            Vector3 spot = best.RaftPosition - (to.sqrMagnitude > 0.01f ? to.normalized : Vector3.forward) * 2.5f;
            spot.y = best.WaterLevel + 0.2f;
            Quaternion rot = Quaternion.LookRotation(to.sqrMagnitude > 0.01f ? to.normalized : Vector3.forward);
            PlayerRespawn mover = p.GetComponent<PlayerRespawn>();
            if (mover != null)
                mover.Teleport(spot, rot);
            else
                p.SetPositionAndRotation(spot, rot);
        }
    }
}
#endif
