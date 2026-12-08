using UnityEngine;

namespace MistIsles.Core
{
    /// <summary>
    /// Finds and caches the player: the PlayerArmature, the object that carries the
    /// CharacterController.
    ///
    /// More than one object can be tagged "Player": in GameScene the hero model under the
    /// PlayerArmature (MaleCharacterPBR) carries the tag too. Unity returns either of them from
    /// FindGameObjectWithTag, so a plain lookup sometimes got the model. Then the raft moved only
    /// the model while the real player (and the camera that follows it) stayed behind, and
    /// stepping ashore left the camera in the sea. The object with the CharacterController wins.
    /// </summary>
    public static class PlayerLocator
    {
        private static Transform cached;
        private static Health cachedHealth;

        public static Transform Player
        {
            get
            {
                if (cached == null || !cached.gameObject.activeInHierarchy)
                {
                    cached = Find();
                    cachedHealth = null;
                }
                return cached;
            }
        }

        /// <summary>The active "Player"-tagged object that moves the character (has the CharacterController).</summary>
        public static Transform Find()
        {
            Transform fallback = null;
            foreach (GameObject go in GameObject.FindGameObjectsWithTag("Player"))
            {
                if (go == null || !go.activeInHierarchy)
                    continue;
                CharacterController cc = go.GetComponentInParent<CharacterController>();
                if (cc != null)
                    return cc.transform;
                if (fallback == null)
                    fallback = go.transform;
            }
            return fallback;
        }

        public static Health Health
        {
            get
            {
                if (cachedHealth == null && Player != null)
                    cachedHealth = Player.GetComponent<Health>();
                return cachedHealth;
            }
        }

        public static bool IsAlive => Player != null && (Health == null || !Health.IsDead);

        /// <summary>Roughly the player's chest, used for line-of-sight checks.</summary>
        public static Vector3 AimPoint => Player != null ? Player.position + Vector3.up * 1.1f : Vector3.zero;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics()
        {
            cached = null;
            cachedHealth = null;
        }
    }
}
