using MistIsles.Core;
using MistIsles.World;
using StarterAssets;
using UnityEngine;

namespace MistIsles.Player
{
    /// <summary>
    /// Fall damage: landing after a drop of more than <see cref="safeHeight"/> metres hurts, more
    /// the further the fall. Landing in the sea never hurts. Jumps, steps and running down slopes
    /// do not count (the landing must also be fast, as after a real fall). Falls that began while
    /// the player was not in control (raft, ladder, a kraken's grab, a respawn) are ignored.
    /// Added at runtime by PlayerGroundingAssist.
    /// </summary>
    public class PlayerFallDamage : MonoBehaviour
    {
        private const int WaterLayer = 4;

        [Tooltip("Drops up to this height (metres) are harmless.")]
        [SerializeField] private float safeHeight = 4.5f;
        [Tooltip("Damage per metre fallen beyond the safe height (the player has 100 health).")]
        [SerializeField] private float damagePerMetre = 8f;
        [Tooltip("A landing slower than this (m/s) is not a fall, whatever the height lost (slopes).")]
        [SerializeField] private float minImpactSpeed = 9f;

        private ThirdPersonController tpc;
        private CharacterController controller;
        private Health health;
        private bool airborne;
        private bool tainted;
        private float peakY;
        private float fastestDown;
        private Vector3 lastPosition;

        private void Awake()
        {
            tpc = GetComponent<ThirdPersonController>();
            controller = GetComponent<CharacterController>();
            health = GetComponent<Health>();
            lastPosition = transform.position;
        }

        private void LateUpdate()
        {
            Vector3 pos = transform.position;
            bool teleported = (pos - lastPosition).sqrMagnitude > 16f;
            lastPosition = pos;
            if (tpc == null || controller == null || health == null)
                return;

            bool inControl = tpc.enabled && controller.enabled && !RaftTravel.PlayerAboard && !ClimbSpot.PlayerClimbing && !health.IsDead;
            if (!tpc.Grounded)
            {
                if (!airborne)
                {
                    airborne = true;
                    tainted = false;
                    peakY = pos.y;
                    fastestDown = 0f;
                }
                peakY = Mathf.Max(peakY, pos.y);
                if (controller.enabled)
                    fastestDown = Mathf.Max(fastestDown, -controller.velocity.y);
                if (!inControl || teleported)
                    tainted = true;
                return;
            }

            if (!airborne)
                return;
            airborne = false;
            float fall = peakY - pos.y;
            if (tainted || !inControl || teleported || fall <= safeHeight || fastestDown < minImpactSpeed || LandedInWater(pos))
                return;
            int damage = Mathf.RoundToInt((fall - safeHeight) * damagePerMetre);
            if (damage > 0)
                health.TakeDamage(new DamageInfo(damage, pos, Vector3.down, null));
        }

        private static bool LandedInWater(Vector3 pos)
        {
            if (!Physics.Raycast(pos + Vector3.up * 0.5f, Vector3.down, out RaycastHit hit, 1.5f, ~0, QueryTriggerInteraction.Collide))
                return false;
            return hit.collider.gameObject.layer == WaterLayer;
        }
    }
}
