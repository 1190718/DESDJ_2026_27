using System.Collections;
using System.Collections.Generic;
using MistIsles.Core;
using MistIsles.Enemies;
using MistIsles.Rules;
using MistIsles.UI;
using MistIsles.World;
using UnityEngine;
using UnityEngine.AI;

namespace MistIsles.Guardian
{
    /// <summary>
    /// Whispering Pines' guardian, the Echo Warden. Like the island's creatures it is blind and
    /// hunts by sound, and that is how it is beaten:
    ///  - It listens. Any noise it hears (the player's sprint, a sword swing, a heavy landing, a
    ///    ringing echo stone) makes it rear up and charge in a straight line at the sound.
    ///  - If the charge runs into something hard (an echo stone, a rock, a tree) it is stunned
    ///    for a few seconds and its hide can be cut. Otherwise it slams the ground where the
    ///    sound was, which hurts anyone there.
    ///  - Close and noisy players get a swipe instead of a charge.
    ///  - Phase 2 (half health): it charges faster, recovers sooner and calls two creatures.
    /// The way to win is to stay quiet, ring a stone (hit it with the sword) from the side and
    /// strike while it is dazed. It sleeps underground until the rule card is answered.
    /// </summary>
    [RequireComponent(typeof(NavMeshAgent))]
    [RequireComponent(typeof(Health))]
    public class EchoGuardian : IslandGuardian
    {
        public enum Phase { Dormant, Emerging, Listening, Telegraph, Charging, Stunned, Recovering, Dead }

        [SerializeField] private string displayName = "Echo Warden";
        [SerializeField] private IslandRule rule;

        [Header("Emerge")]
        [SerializeField] private float buryDepth = 5f;
        [SerializeField] private float emergeSeconds = 3f;

        [Header("Hearing")]
        [Tooltip("Multiplies how far noises carry for the warden (it hears better than the creatures).")]
        [SerializeField] private float hearingSensitivity = 1.15f;
        [Tooltip("Even a silent player is noticed this close.")]
        [SerializeField] private float touchRange = 2f;
        [SerializeField] private float wanderRadius = 7f;
        [SerializeField] private float wanderSpeed = 1.3f;

        [Header("Charge")]
        [SerializeField] private float telegraph = 0.7f;
        [SerializeField] private float chargeSpeed = 11f;
        [SerializeField] private float maxChargeDistance = 26f;
        [SerializeField] private int chargeDamage = 25;
        [SerializeField] private float slamRadius = 3.5f;
        [SerializeField] private int slamDamage = 22;
        [SerializeField] private float recoverSeconds = 1.2f;
        [Tooltip("Body radius used to detect what the charge runs into.")]
        [SerializeField] private float bodyRadius = 1.1f;

        [Header("Swipe (close and noisy)")]
        [SerializeField] private float swipeRange = 3.6f;
        [SerializeField] private int swipeDamage = 18;
        [SerializeField] private float swipeCooldown = 1.6f;

        [Header("Stun")]
        [SerializeField] private float stunSeconds = 3.8f;
        [SerializeField] private float stunSecondsPhaseTwo = 2.8f;

        [Header("Phase 2")]
        [SerializeField] private float phaseTwoSpeedMultiplier = 1.25f;
        [SerializeField] private GameObject minionPrefab;
        [SerializeField] private int minionCount = 2;

        private static readonly int SpeedId = Animator.StringToHash("Speed");
        private static readonly int AttackId = Animator.StringToHash("Attack");
        private static readonly int HitId = Animator.StringToHash("Hit");
        private static readonly int DieId = Animator.StringToHash("Die");

        private NavMeshAgent agent;
        private NavMeshPath wanderPath;
        private Health health;
        private Animator animator;
        private Renderer[] renderers;
        private Collider[] colliders;
        private Vector3 restPosition;
        private Quaternion restRotation;
        private readonly HashSet<int> animParams = new HashSet<int>();

        private Vector3 heardAt;
        private bool heardSomething;
        private float nextSwipe;
        private float nextWander;
        private float stateTime;
        private bool phaseTwo;
        private bool blockToastShown;
        private bool stunToastShown;
        private readonly List<GameObject> minions = new List<GameObject>();
        private Transform stars;

        public Phase Current { get; private set; } = Phase.Dormant;
        public bool Vulnerable => Current == Phase.Stunned;
        public override string DisplayName => displayName;

        public override void SetRule(IslandRule newRule) => rule = newRule;

        private void Awake()
        {
            agent = GetComponent<NavMeshAgent>();
            // it never takes the ladders: it stays on its own ground
            agent.areaMask &= ~(1 << ClimbSpot.LinkArea);
            health = GetComponent<Health>();
            animator = GetComponentInChildren<Animator>();
            renderers = GetComponentsInChildren<Renderer>(true);
            colliders = GetComponentsInChildren<Collider>(true);
            if (animator != null && animator.runtimeAnimatorController != null)
                foreach (AnimatorControllerParameter p in animator.parameters)
                    animParams.Add(p.nameHash);

            health.DamageFilter = _ => Vulnerable;
            health.Blocked += OnBlocked;
            health.Damaged += OnDamaged;
            health.Died += OnDied;

            restPosition = transform.position;
            restRotation = transform.rotation;
            BuildStars();
            SetDormant();
        }

        private void OnEnable() => NoiseSystem.Emitted += OnNoise;
        private void OnDisable() => NoiseSystem.Emitted -= OnNoise;

        // ------------------------------------------------------------------ lifecycle

        public override void ResetToDormant()
        {
            if (Current == Phase.Dead)
                return;
            bool wasAwake = Current != Phase.Dormant;
            StopAllCoroutines();
            foreach (GameObject m in minions)
                if (m != null)
                    Destroy(m);
            minions.Clear();
            phaseTwo = false;
            heardSomething = false;
            blockToastShown = false;
            health.ResetHealth();
            if (animator != null)
            {
                animator.speed = 1f;
                animator.Rebind();
            }
            if (wasAwake)
            {
                GameHUD.HideBoss();
                AudioManager.PlayMusic(MusicTrack.Island);
            }
            SetDormant();
        }

        private void SetDormant()
        {
            Current = Phase.Dormant;
            agent.enabled = false;
            foreach (Collider c in colliders)
                c.enabled = false;
            foreach (Renderer r in renderers)
                r.enabled = false;
            ShowStars(false);
            transform.SetPositionAndRotation(restPosition + Vector3.down * buryDepth, restRotation);
        }

        public override void Awaken()
        {
            if (Current == Phase.Dormant)
                StartCoroutine(Emerge());
        }

        private IEnumerator Emerge()
        {
            Current = Phase.Emerging;
            foreach (Renderer r in renderers)
                r.enabled = true;
            ShowStars(false);
            AudioManager.PlayMusic(MusicTrack.Guardian);
            AudioManager.Play(Sfx.GuardianSlam, restPosition, 0f);
            GameHUD.Toast($"The {displayName} claws its way out of the earth. It cannot see you... yet.", GameHUD.Danger, 3.5f);
            Vector3 from = restPosition + Vector3.down * buryDepth;
            for (float t = 0f; t < emergeSeconds; t += Time.deltaTime)
            {
                float k = Mathf.SmoothStep(0f, 1f, t / emergeSeconds);
                transform.position = Vector3.Lerp(from, restPosition, k) + Random.insideUnitSphere * 0.08f * (1f - k);
                yield return null;
            }
            transform.position = restPosition;
            foreach (Collider c in colliders)
                c.enabled = true;
            agent.enabled = true;
            agent.Warp(restPosition);
            AudioManager.Play(Sfx.GuardianRoar, restPosition, 0f);
            GameHUD.ShowBoss(displayName, health, () => Vulnerable);
            Enter(Phase.Listening);
        }

        // ------------------------------------------------------------------ hearing

        private void OnNoise(NoiseSystem.Noise n)
        {
            if (Current != Phase.Listening && Current != Phase.Recovering)
                return;
            float reach = n.Radius * hearingSensitivity;
            if ((n.Position - transform.position).sqrMagnitude > reach * reach)
                return;
            Hear(n.Position);
        }

        private void Hear(Vector3 at)
        {
            heardAt = at;
            heardSomething = true;
        }

        /// <summary>Footsteps are a radius, not events: check them every frame.</summary>
        private void ListenToFootsteps()
        {
            Transform p = PlayerLocator.Player;
            if (p == null || !PlayerLocator.IsAlive)
                return;
            // a crouching player makes no sound at all
            if (PlayerNoise.Instance != null && PlayerNoise.Instance.Silent)
                return;
            float d = FlatDistance(p.position);
            float footsteps = PlayerNoise.Instance != null ? PlayerNoise.Instance.Radius * hearingSensitivity : 0f;
            if (d <= Mathf.Max(touchRange, footsteps))
                Hear(p.position);
        }

        // ------------------------------------------------------------------ per frame

        private void Update()
        {
            AnimateStars();
            if (Current == Phase.Dormant || Current == Phase.Emerging || Current == Phase.Dead || !agent.isOnNavMesh)
                return;
            stateTime += Time.deltaTime;

            switch (Current)
            {
                case Phase.Listening: TickListening(); break;
                case Phase.Recovering:
                    agent.ResetPath();
                    if (stateTime >= recoverSeconds)
                        Enter(Phase.Listening);
                    break;
                case Phase.Stunned:
                    if (stateTime >= (phaseTwo ? stunSecondsPhaseTwo : stunSeconds))
                    {
                        ShowStars(false);
                        AudioManager.Play(Sfx.GuardianRoar, transform.position, 0.05f, 0.7f);
                        Enter(Phase.Recovering);
                    }
                    break;
            }

            if (animator != null && animParams.Contains(SpeedId))
            {
                float speed = Current == Phase.Charging ? 1f : agent.velocity.magnitude / Mathf.Max(0.1f, chargeSpeed * 0.3f);
                animator.SetFloat(SpeedId, Mathf.Clamp01(speed));
            }
        }

        private void TickListening()
        {
            ListenToFootsteps();
            if (heardSomething)
            {
                heardSomething = false;
                Transform p = PlayerLocator.Player;
                bool playerClose = p != null && FlatDistance(p.position) <= swipeRange && FlatDistance(heardAt) <= swipeRange + 1f;
                if (playerClose)
                {
                    if (Time.time >= nextSwipe)
                        StartCoroutine(Swipe());
                    return;
                }
                StartCoroutine(Charge(heardAt));
                return;
            }

            // wander slowly around the arena, head low, listening
            agent.speed = wanderSpeed;
            bool arrived = !agent.pathPending && agent.remainingDistance <= agent.stoppingDistance + 0.5f;
            // a spot it cannot get to (another terrace) left it pressed against the edge: pick again
            bool stuck = agent.hasPath && agent.velocity.sqrMagnitude < 0.01f && Time.time >= nextWander + 2f;
            if (Time.time >= nextWander && (arrived || stuck))
            {
                nextWander = Time.time + Random.Range(2f, 4f);
                if (WanderSpot(out Vector3 spot))
                    agent.SetDestination(spot);
                else
                    agent.ResetPath();
            }
        }

        /// <summary>A random spot near its resting place that it can walk to (same ground, no ladders).</summary>
        private bool WanderSpot(out Vector3 spot)
        {
            if (wanderPath == null)
                wanderPath = new NavMeshPath();
            for (int i = 0; i < 8; i++)
            {
                Vector2 r = Random.insideUnitCircle * wanderRadius;
                if (!NavMesh.SamplePosition(restPosition + new Vector3(r.x, 0f, r.y), out NavMeshHit hit, 2f, agent.areaMask)
                    || Mathf.Abs(hit.position.y - restPosition.y) > 1.5f)
                    continue;
                if (agent.CalculatePath(hit.position, wanderPath) && wanderPath.status == NavMeshPathStatus.PathComplete)
                {
                    spot = hit.position;
                    return true;
                }
            }
            spot = restPosition;
            return false;
        }

        private IEnumerator Swipe()
        {
            Enter(Phase.Telegraph);
            agent.ResetPath();
            nextSwipe = Time.time + swipeCooldown;
            Trigger(AttackId);
            float t = 0f;
            while (t < 0.45f)
            {
                Face(PlayerPos(), 400f);
                t += Time.deltaTime;
                yield return null;
            }
            AudioManager.Play(Sfx.CrabAttack, transform.position, 0.05f, 1f);
            HitPlayerWithin(swipeRange + 0.4f, swipeDamage, 75f);
            yield return new WaitForSeconds(0.5f);
            Enter(Phase.Recovering);
        }

        // ------------------------------------------------------------------ charge

        private IEnumerator Charge(Vector3 target)
        {
            Enter(Phase.Telegraph);
            agent.ResetPath();
            AudioManager.Play(Sfx.GuardianRoar, transform.position, 0.05f, 0.9f);
            float wind = phaseTwo ? telegraph * 0.7f : telegraph;
            for (float t = 0f; t < wind; t += Time.deltaTime)
            {
                Face(target, 360f);
                // rear back a little so the player can read the charge coming
                yield return null;
            }

            Vector3 dir = target - transform.position;
            dir.y = 0f;
            if (dir.sqrMagnitude < 0.01f)
                dir = transform.forward;
            dir.Normalize();
            transform.rotation = Quaternion.LookRotation(dir);
            float distance = Mathf.Min(maxChargeDistance, FlatDistance(target) + 2f);
            float speed = chargeSpeed * (phaseTwo ? phaseTwoSpeedMultiplier : 1f);

            Enter(Phase.Charging);
            Trigger(AttackId);
            float travelled = 0f;
            int stuckFrames = 0;
            bool hitPlayer = false;
            while (travelled < distance && Current == Phase.Charging)
            {
                float step = speed * Time.deltaTime;
                if (RanIntoSomething(dir, step + 0.4f))
                {
                    Crash();
                    yield break;
                }
                Vector3 before = transform.position;
                agent.Move(dir * step);
                float moved = Vector3.Distance(Flat(before), Flat(transform.position));
                travelled += moved;
                // the NavMesh ends (a tree, a rock, a cliff): that is something hard too
                stuckFrames = moved < step * 0.35f ? stuckFrames + 1 : 0;
                if (stuckFrames >= 3)
                {
                    Crash();
                    yield break;
                }
                if (!hitPlayer && PlayerWithin(bodyRadius + 0.7f))
                {
                    hitPlayer = true;
                    HitPlayerWithin(bodyRadius + 0.9f, chargeDamage, 360f);
                }
                yield return null;
            }
            if (Current != Phase.Charging)
                yield break;
            // reached the sound: slam the ground there
            AudioManager.Play(Sfx.GuardianSlam, transform.position, 0.05f, 0.9f);
            if (!hitPlayer)
                HitPlayerWithin(slamRadius, slamDamage, 360f);
            Enter(Phase.Recovering);
        }

        private bool RanIntoSomething(Vector3 dir, float distance)
        {
            Vector3 chest = transform.position + Vector3.up * (bodyRadius + 0.3f);
            foreach (RaycastHit hit in Physics.SphereCastAll(chest, bodyRadius * 0.8f, dir, distance, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore))
            {
                Collider c = hit.collider;
                if (c.transform.IsChildOf(transform) || c.GetComponentInParent<CharacterController>() != null)
                    continue;
                if (c.GetComponentInParent<EchoStone>() != null)
                    return true;
                if (c.GetComponentInParent<Health>() != null || c.GetComponentInParent<NavMeshAgent>() != null)
                    continue; // creatures are knocked aside, not walls
                if (hit.normal.y > 0.6f || hit.point == Vector3.zero)
                    continue; // ground, or a collider we started inside
                return true;
            }
            return false;
        }

        private void Crash()
        {
            Enter(Phase.Stunned);
            agent.ResetPath();
            Trigger(HitId);
            AudioManager.Play(Sfx.GuardianSlam, transform.position, 0.05f, 1.1f);
            AudioManager.Play(Sfx.GuardianArmorOpen, transform.position, 0f);
            ShowStars(true);
            NoiseSystem.Emit(transform.position, 14f, false, gameObject);
            if (!stunToastShown)
            {
                stunToastShown = true;
                GameHUD.Toast($"The {displayName} crashed and is dazed. Strike now!", GameHUD.Good, 3f);
            }
        }

        // ------------------------------------------------------------------ damage

        private void OnBlocked(DamageInfo info)
        {
            AudioManager.Play(Sfx.ShellClang, info.Point);
            // the clang is loud: it knows exactly where you are
            Hear(PlayerPos());
            if (!blockToastShown)
            {
                blockToastShown = true;
                GameHUD.Toast("Its hide is too thick. Maybe it can be made to hurt itself...", GameHUD.Neutral, 3f);
            }
        }

        private void OnDamaged(DamageInfo info)
        {
            AudioManager.Play(Sfx.HitFlesh, info.Point, 0.05f, 1.2f);
            if (!phaseTwo && health.Current <= health.Max / 2)
                EnterPhaseTwo();
        }

        private void EnterPhaseTwo()
        {
            phaseTwo = true;
            AudioManager.Play(Sfx.GuardianRoar, transform.position, 0f);
            GameHUD.Toast($"The {displayName} howls. The forest answers!", GameHUD.Danger, 3f);
            if (minionPrefab == null)
                return;
            for (int i = 0; i < minionCount; i++)
            {
                Vector3 offset = Quaternion.Euler(0f, i * 360f / minionCount + 30f, 0f) * Vector3.forward * 6f;
                if (!NavMesh.SamplePosition(transform.position + offset, out NavMeshHit hit, 5f, NavMesh.AllAreas))
                    continue;
                GameObject m = Instantiate(minionPrefab, hit.position, Quaternion.identity, transform.parent);
                minions.Add(m);
                EnemyBrain brain = m.GetComponent<EnemyBrain>();
                if (brain != null)
                    brain.SetRule(rule);
            }
        }

        private void OnDied()
        {
            Current = Phase.Dead;
            StopAllCoroutines();
            ShowStars(false);
            if (agent.isOnNavMesh)
                agent.isStopped = true;
            agent.enabled = false;
            if (animator != null)
            {
                animator.speed = 1f;
                Trigger(DieId);
            }
            AudioManager.Play(Sfx.GuardianRoar, transform.position, 0f, 0.8f);
            AudioManager.PlayMusic(MusicTrack.Island);
            GameHUD.HideBoss();
            RaiseDefeated();
        }

        // ------------------------------------------------------------------ helpers

        private void Enter(Phase next)
        {
            Current = next;
            stateTime = 0f;
        }

        private void Trigger(int id)
        {
            if (animator != null && animParams.Contains(id))
                animator.SetTrigger(id);
        }

        private void Face(Vector3 point, float degreesPerSecond)
        {
            Vector3 to = point - transform.position;
            to.y = 0f;
            if (to.sqrMagnitude > 0.01f)
                transform.rotation = Quaternion.RotateTowards(transform.rotation, Quaternion.LookRotation(to), degreesPerSecond * Time.deltaTime);
        }

        private bool PlayerWithin(float radius)
        {
            Transform p = PlayerLocator.Player;
            return p != null && PlayerLocator.IsAlive && FlatDistance(p.position) <= radius;
        }

        private void HitPlayerWithin(float radius, int damage, float maxAngle)
        {
            Transform p = PlayerLocator.Player;
            if (p == null || !PlayerLocator.IsAlive)
                return;
            Vector3 to = p.position - transform.position;
            to.y = 0f;
            if (to.magnitude > radius)
                return;
            if (maxAngle < 180f && to.sqrMagnitude > 0.01f && Vector3.Angle(transform.forward, to) > maxAngle)
                return;
            PlayerLocator.Health?.TakeDamage(new DamageInfo(damage, p.position, to.normalized, gameObject));
        }

        private Vector3 PlayerPos()
        {
            Transform p = PlayerLocator.Player;
            return p != null ? p.position : transform.position + transform.forward;
        }

        private float FlatDistance(Vector3 p)
        {
            Vector3 d = p - transform.position;
            d.y = 0f;
            return d.magnitude;
        }

        private static Vector3 Flat(Vector3 v) => new Vector3(v.x, 0f, v.z);

        // ---- "dazed" stars circling over its head while stunned
        private void BuildStars()
        {
            stars = new GameObject("StunStars").transform;
            stars.SetParent(transform, false);
            float top = 2.5f;
            foreach (Renderer r in renderers)
                top = Mathf.Max(top, r.bounds.max.y - transform.position.y);
            stars.localPosition = Vector3.up * (top + 0.4f);
            var block = new MaterialPropertyBlock();
            block.SetColor("_BaseColor", new Color(1f, 0.9f, 0.35f));
            block.SetColor("_Color", new Color(1f, 0.9f, 0.35f));
            for (int i = 0; i < 5; i++)
            {
                GameObject s = GameObject.CreatePrimitive(PrimitiveType.Sphere);
                Destroy(s.GetComponent<Collider>());
                s.name = "Star" + i;
                s.transform.SetParent(stars, false);
                float a = i * Mathf.PI * 2f / 5f;
                s.transform.localPosition = new Vector3(Mathf.Cos(a), 0f, Mathf.Sin(a)) * 0.9f;
                s.transform.localScale = Vector3.one * 0.25f;
                s.GetComponent<Renderer>().SetPropertyBlock(block);
            }
            ShowStars(false);
        }

        private void ShowStars(bool on)
        {
            if (stars != null)
                stars.gameObject.SetActive(on);
        }

        private void AnimateStars()
        {
            if (stars != null && stars.gameObject.activeSelf)
                stars.Rotate(0f, 220f * Time.deltaTime, 0f, Space.Self);
        }

        private void OnDrawGizmosSelected()
        {
            Gizmos.color = new Color(1f, 0.3f, 0.3f, 0.5f);
            Gizmos.DrawWireSphere(transform.position, swipeRange);
            Gizmos.color = new Color(0.4f, 0.8f, 1f, 0.4f);
            Gizmos.DrawWireSphere(Application.isPlaying ? restPosition : transform.position, wanderRadius);
        }
    }
}
