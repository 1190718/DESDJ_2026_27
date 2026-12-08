using UnityEngine;

namespace MistIsles.Rules
{
    /// <summary>
    /// How loud the player is. Footsteps are a radius that changes every frame (silent when
    /// still, barely audible crouching, a few metres walking, far when sprinting); landings after
    /// a fall are short noises.
    /// Combat noises (swings, hits) are emitted by PlayerCombat through NoiseSystem.
    /// Island rules decide whether creatures care (only Whispering Pines' creatures hunt by sound).
    /// </summary>
    public class PlayerNoise : MonoBehaviour
    {
        public static PlayerNoise Instance { get; private set; }

        [Tooltip("Speed (m/s) above which the player counts as sprinting (walk is 2, sprint 5.3).")]
        [SerializeField] private float sprintSpeed = 3.6f;
        [Tooltip("Footsteps while crouching (Ctrl): sneaking past the blind creatures of Whispering Pines.")]
        [SerializeField] private float crouchRadius = 1.2f;
        [SerializeField] private float walkRadius = 4f;
        [SerializeField] private float sprintRadius = 13f;
        [Tooltip("A landing after at least this long in the air makes a thud.")]
        [SerializeField] private float landingAirTime = 0.35f;
        [SerializeField] private float landingRadius = 9f;
        [Tooltip("Noise of the player's sword swing / of the sword hitting something.")]
        [SerializeField] private float swingRadius = 8f;
        [SerializeField] private float hitRadius = 11f;

        private CharacterController controller;
        private StarterAssets.ThirdPersonController character;
        private float airTime;
        private float radius;

        /// <summary>How far the player's footsteps carry right now (metres).</summary>
        public float Radius => radius;
        public float SwingRadius => swingRadius;
        public float HitRadius => hitRadius;

        private void Awake()
        {
            Instance = this;
            controller = GetComponent<CharacterController>();
            character = GetComponent<StarterAssets.ThirdPersonController>();
        }

        private void OnDestroy()
        {
            if (Instance == this)
                Instance = null;
        }

        private void Update()
        {
            PlayerMotionTracker t = PlayerMotionTracker.Instance;
            float speed = t != null ? t.Speed : 0f;
            bool moving = t != null && t.IsMoving;
            bool aboard = MistIsles.World.RaftTravel.PlayerAboard;
            bool crouching = character != null && character.IsCrouching;
            float target = !moving || aboard ? 0f
                : crouching ? crouchRadius
                : Mathf.Lerp(walkRadius, sprintRadius, Mathf.InverseLerp(2.2f, sprintSpeed + 1f, speed));
            // footsteps fade in a little so a single step does not carry like a sprint
            radius = Mathf.MoveTowards(radius, target, (target > radius ? 30f : 20f) * Time.deltaTime);

            bool grounded = controller == null || controller.isGrounded;
            if (!grounded)
                airTime += Time.deltaTime;
            else
            {
                if (airTime >= landingAirTime && !aboard)
                    NoiseSystem.Emit(transform.position, landingRadius, true, gameObject);
                airTime = 0f;
            }
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics() => Instance = null;
    }
}
