using System.Collections.Generic;
using UnityEngine;

namespace MistIsles.Rules
{
    /// <summary>
    /// Short sounds that creatures can hear: sword swings and hits, heavy landings, ringing
    /// echo stones. A noise is heard by anything within its radius for a fraction of a second.
    /// The player's footsteps are not events here: PlayerNoise exposes them as a radius that
    /// rules read every frame.
    /// </summary>
    public static class NoiseSystem
    {
        public readonly struct Noise
        {
            public readonly Vector3 Position;
            public readonly float Radius;
            public readonly float Time;
            public readonly bool FromPlayer;
            public readonly GameObject Source;

            public Noise(Vector3 position, float radius, float time, bool fromPlayer, GameObject source)
            {
                Position = position;
                Radius = radius;
                Time = time;
                FromPlayer = fromPlayer;
                Source = source;
            }
        }

        /// <summary>How long a noise stays "in the air".</summary>
        public const float Lifetime = 0.35f;

        private static readonly List<Noise> Recent = new List<Noise>();

        /// <summary>Raised for every noise (the echo guardian listens to this).</summary>
        public static event System.Action<Noise> Emitted;

        public static void Emit(Vector3 position, float radius, bool fromPlayer, GameObject source = null)
        {
            if (radius <= 0f)
                return;
            Prune();
            var n = new Noise(position, radius, UnityEngine.Time.time, fromPlayer, source);
            Recent.Add(n);
            Emitted?.Invoke(n);
        }

        /// <summary>The loudest noise (largest radius) that reaches this point and is newer than 'after'.</summary>
        public static bool Hear(Vector3 listener, float after, float sensitivity, out Noise heard)
        {
            Prune();
            heard = default;
            bool found = false;
            float best = 0f;
            foreach (Noise n in Recent)
            {
                if (n.Time <= after)
                    continue;
                float reach = n.Radius * sensitivity;
                Vector3 d = n.Position - listener;
                if (d.sqrMagnitude > reach * reach || n.Radius <= best)
                    continue;
                best = n.Radius;
                heard = n;
                found = true;
            }
            return found;
        }

        private static void Prune()
        {
            float now = UnityEngine.Time.time;
            Recent.RemoveAll(n => now - n.Time > Lifetime);
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics()
        {
            Recent.Clear();
            Emitted = null;
        }
    }
}
