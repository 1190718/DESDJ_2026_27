using System;
using MistIsles.Core;
using MistIsles.Rules;
using MistIsles.UI;
using UnityEngine;
using UnityEngine.AI;

namespace MistIsles.Enemies
{
    /// <summary>
    /// Finite state machine for the common creatures, built on NavMeshAgent.
    ///
    ///   Patrol ──notices player──▶ Suspicious ──0.6 s──▶ Chase ──in range, facing──▶ Attack
    ///     ▲  │                          │                  │  ▲                         │
    ///     │  └─hears a noise─▶ Investigate                 │  └────────cooldown─────────┘
    ///     └──────────── Return ◀──lost / leash / gives up──┘
    ///
    /// Every frame the brain asks its island's rule what it may do:
    ///  - AllowsMovement: if not, the agent stops, the animator pauses and the brain's own clock
    ///    stops, so it freezes mid-action (Still Shore).
    ///  - PerceptionMultiplier / HearingRange / HuntsBySound: what it can perceive. Creatures that
    ///    hunt by sound are blind; they go to where a noise came from (Whispering Pines).
    ///  - PlayerProtected: it cannot hurt the player, so it waits at a distance, hisses and gives up
    ///    (Drowned Isle, while the player stands in water).
    /// The rule's CreatureDifficulty makes the creatures of later islands faster and more
    /// persistent, and makes them strike back as soon as they are hit.
    /// </summary>
    [RequireComponent(typeof(NavMeshAgent))]
    [RequireComponent(typeof(Health))]
    public class EnemyBrain : MonoBehaviour
    {
        public enum State { Patrol, Suspicious, Chase, Attack, Return, Dead, Investigate }

        [Header("Island rule (set by IslandController)")]
        [SerializeField] private IslandRule rule;

        [Header("Perception")]
        [SerializeField] private float sightRange = 11f;
        [SerializeField, Range(10f, 360f)] private float sightAngle = 130f;
        [SerializeField] private float hearingRange = 3.5f;
        [SerializeField] private float loseInterestAfter = 3.5f;
        [SerializeField] private float eyeHeight = 0.5f;

        [Header("Movement")]
        [SerializeField] private float patrolRadius = 7f;
        [SerializeField] private float patrolSpeed = 1.6f;
        [SerializeField] private float chaseSpeed = 3.6f;
        [SerializeField] private float leashRange = 20f;
        [SerializeField] private Vector2 patrolPause = new Vector2(1f, 3f);
        [SerializeField] private float turnSpeed = 540f;

        [Header("Attack")]
        [SerializeField] private float attackRange = 1.5f;
        [Tooltip("Damage dealt to the player per hit (player has 100 HP).")]
        [SerializeField] private int attackDamage = 12;
        [SerializeField] private float attackCooldown = 1.4f;
        [SerializeField] private float attackDuration = 0.9f;
        [SerializeField] private float attackHitMoment = 0.45f;
        [Tooltip("An attack only starts when the player is within this angle of the creature's front.")]
        [SerializeField] private float attackStartAngle = 25f;
        [Tooltip("The hit only lands if the player is still within this angle of the front at the hit moment.")]
        [SerializeField] private float attackHitAngle = 70f;

        [Header("Water (Drowned Isle)")]
        [Tooltip("Distance kept from a player who is protected by the rule.")]
        [SerializeField] private float standOffDistance = 3.2f;
        [Tooltip("Seconds of waiting at the water's edge before giving up.")]
        [SerializeField] private float protectedPatience = 5f;

        [Header("Reward")]
        [SerializeField] private GameObject lootPrefab;
        [SerializeField] private int lootCount = 2;
        [SerializeField] private float corpseLifetime = 4f;
        [Tooltip("Height of the small health bar shown over this mob after it is hit.")]
        [SerializeField] private float healthBarHeight = 1.2f;

        private static readonly int SpeedId = Animator.StringToHash("Speed");
        private static readonly int AttackId = Animator.StringToHash("Attack");
        private static readonly int HitId = Animator.StringToHash("Hit");
        private static readonly int DieId = Animator.StringToHash("Die");

        private NavMeshAgent agent;
        private Health health;
        private Animator animator;
        private Vector3 home;

        // The brain's own clock. It only advances while the rule allows movement,
        // so cooldowns and timers pause together with the body.
        private float clock;
        private float stateTime;
        private float lastSeen = float.NegativeInfinity;
        private float nextAttack;
        private float waitUntil;
        private float nextRepath;
        private bool attackLanded;

        // where the player was last perceived (sound hunters go there, not to the real player)
        private Vector3 lastKnown;
        private Vector3 investigateAt;
        private float lastNoiseCheck;
        private float provokedUntil = float.NegativeInfinity;
        private bool protectedNow;
        private float protectedFor;
        private float ignoreProtectedUntil = float.NegativeInfinity;
        private float nextHiss;

        public State Current { get; private set; } = State.Patrol;
        public bool Frozen { get; private set; }
        public IslandRule Rule => rule;
        public event Action<State> StateChanged;
        public event Action<EnemyBrain> Defeated;

        public void SetRule(IslandRule newRule) => rule = newRule;

        // ---- difficulty (from the island's rule)
        private CreatureDifficulty Difficulty => rule != null ? rule.Difficulty : CreatureDifficulty.Normal;
        private float ChaseSpeed => chaseSpeed * Mathf.Max(0.1f, Difficulty.chaseSpeedMultiplier);
        private float LoseInterestAfter => Mathf.Max(loseInterestAfter, Difficulty.loseInterestAfter);
        private float LeashRange => Mathf.Max(leashRange, Difficulty.leashRange);
        private float AttackCooldown => attackCooldown * Mathf.Max(0.1f, Difficulty.attackCooldownMultiplier);
        private int AttackDamage => attackDamage + Difficulty.damageBonus;
        private bool HuntsBySound => rule != null && rule.HuntsBySound;
        private bool Provoked => clock < provokedUntil;

        private void Awake()
        {
            agent = GetComponent<NavMeshAgent>();
            // ladders between cliff terraces are for the player: creatures stay on their own terrace
            agent.areaMask &= ~(1 << MistIsles.World.ClimbSpot.LinkArea);
            health = GetComponent<Health>();
            animator = GetComponentInChildren<Animator>();
            home = transform.position;
            lastKnown = home;
            health.Damaged += OnDamaged;
            health.Died += OnDied;
            // stand on the real ground and drop in on spawn (existing prefabs get it automatically)
            if (GetComponent<MobGrounding>() == null)
                gameObject.AddComponent<MobGrounding>();
        }

        private void Start()
        {
            if (!agent.isOnNavMesh && NavMesh.SamplePosition(transform.position, out NavMeshHit hit, 3f, NavMesh.AllAreas))
                agent.Warp(hit.position);
            home = transform.position;
            lastNoiseCheck = Time.time;
            waitUntil = UnityEngine.Random.Range(0f, patrolPause.y);
            GameHUD.TrackEnemy(health, healthBarHeight);
        }

        /// <summary>Makes the mob hunt the player straight away (used by ambushes and guardian minions).</summary>
        public void Alert()
        {
            if (Current == State.Dead)
                return;
            lastSeen = clock;
            Transform p = PlayerLocator.Player;
            if (p != null)
                lastKnown = p.position;
            provokedUntil = clock + Mathf.Max(2f, Difficulty.provokedMemory);
            Enter(State.Chase);
        }

        /// <summary>Island reset: full health, back at the spawn point, calm.</summary>
        public void ResetToHome()
        {
            if (Current == State.Dead)
                return;
            health.ResetHealth();
            if (agent.isOnNavMesh)
            {
                agent.ResetPath();
                agent.Warp(home);
            }
            lastSeen = float.NegativeInfinity;
            provokedUntil = float.NegativeInfinity;
            nextAttack = 0f;
            Enter(State.Patrol);
        }

        private void Update()
        {
            if (Current == State.Dead || !agent.isOnNavMesh)
                return;

            RuleContext ctx = RuleContext.For(transform);
            SetFrozen(rule != null && !rule.AllowsMovement(ctx));
            if (Frozen)
                return;

            float dt = Time.deltaTime;
            clock += dt;
            stateTime += dt;

            protectedNow = rule != null && rule.PlayerProtected(ctx);
            if (!protectedNow)
                protectedFor = 0f;

            Transform player = PlayerLocator.Player;
            if (player != null && PlayerLocator.IsAlive)
            {
                // being hit tells a creature exactly where you are, whatever its senses
                if (Provoked || CanPerceivePlayer(ctx))
                {
                    lastSeen = clock;
                    lastKnown = player.position;
                }
            }
            if (HuntsBySound)
                ListenForNoises();

            switch (Current)
            {
                case State.Patrol: TickPatrol(); break;
                case State.Suspicious: TickSuspicious(); break;
                case State.Chase: TickChase(); break;
                case State.Attack: TickAttack(); break;
                case State.Return: TickReturn(); break;
                case State.Investigate: TickInvestigate(); break;
            }

            // Close to the player the creature turns itself to face them. Left to the NavMeshAgent it
            // would turn towards its own velocity, so a creature nudged backwards (by the player or
            // by avoidance) ended up biting with its back to the player.
            bool manual = FacingPlayerManually(player);
            agent.updateRotation = !manual;
            // closing in (just outside biting range) the agent no longer turns it: keep turning to the target
            if (manual && Current == State.Chase && player != null)
                FaceTowards(HuntsBySound && !SeesPlayerNow() ? lastKnown : player.position);

            if (animator.CanPlay())
                animator.SetFloat(SpeedId, agent.velocity.magnitude / Mathf.Max(0.01f, ChaseSpeed));
        }

        private bool FacingPlayerManually(Transform player)
        {
            if (Current == State.Attack || Current == State.Suspicious)
                return true;
            return Current == State.Chase && player != null && FlatDistance(player.position) <= attackRange + 2f;
        }

        /// <summary>After the NavMeshAgent has moved: make sure a fighting creature looks at the player.</summary>
        private void LateUpdate()
        {
            if (Current != State.Attack || Frozen || PlayerLocator.Player == null)
                return;
            FaceTowards(PlayerLocator.Player.position, 2f);
        }

        // ------------------------------------------------------------------ states

        private void TickPatrol()
        {
            agent.speed = patrolSpeed;
            if (SeesPlayerNow() && !IgnoringProtectedPlayer())
            {
                Enter(State.Suspicious);
                return;
            }
            if (!agent.pathPending && agent.remainingDistance <= agent.stoppingDistance + 0.2f)
            {
                if (waitUntil <= 0f)
                    waitUntil = clock + UnityEngine.Random.Range(patrolPause.x, patrolPause.y);
                else if (clock >= waitUntil)
                {
                    waitUntil = 0f;
                    if (RandomPointNear(home, patrolRadius, out Vector3 p))
                        agent.SetDestination(p);
                }
            }
        }

        private void TickSuspicious()
        {
            agent.ResetPath();
            FaceTowards(HuntsBySound ? lastKnown : PlayerPosition());
            // creatures of the harder islands make up their mind faster
            if (stateTime >= (Difficulty.counterAttack ? 0.35f : 0.6f))
                Enter(SeesPlayerNow() ? State.Chase : State.Patrol);
        }

        private void TickChase()
        {
            agent.speed = ChaseSpeed;
            Transform player = PlayerLocator.Player;
            if (player == null || !PlayerLocator.IsAlive || clock - lastSeen > LoseInterestAfter
                || Vector3.Distance(transform.position, home) > LeashRange)
            {
                Enter(State.Return);
                return;
            }

            if (protectedNow)
            {
                HoldAtTheEdge(player.position);
                return;
            }

            // Sound hunters run to the last thing they heard; they only track the real player
            // while they keep hearing them (or were just hit).
            bool tracking = !HuntsBySound || SeesPlayerNow();
            Vector3 target = tracking ? player.position : lastKnown;
            float dist = FlatDistance(target);
            if (tracking && dist <= attackRange)
            {
                agent.ResetPath();
                FaceTowards(target);
                if (clock >= nextAttack && AngleTo(target) <= attackStartAngle)
                    Enter(State.Attack);
                return;
            }
            if (!tracking && dist <= 1.2f)
            {
                // arrived where the sound was and heard nothing more: sniff around
                investigateAt = target;
                Enter(State.Investigate);
                return;
            }
            if (clock >= nextRepath)
            {
                nextRepath = clock + 0.2f;
                agent.SetDestination(target);
            }
        }

        /// <summary>Drowned Isle: wait outside the water, facing the player, then give up.</summary>
        private void HoldAtTheEdge(Vector3 playerPos)
        {
            protectedFor += Time.deltaTime;
            Vector3 away = transform.position - playerPos;
            away.y = 0f;
            if (away.sqrMagnitude < 0.01f)
                away = -transform.forward;
            Vector3 spot = playerPos + away.normalized * standOffDistance;
            if (FlatDistance(spot) > 0.6f)
            {
                if (clock >= nextRepath)
                {
                    nextRepath = clock + 0.25f;
                    agent.SetDestination(spot);
                }
            }
            else
                agent.ResetPath();
            FaceTowards(playerPos);
            if (clock >= nextHiss)
            {
                nextHiss = clock + UnityEngine.Random.Range(1.6f, 2.6f);
                AudioManager.Play(Sfx.CrabClick, transform.position, 0.15f, 0.7f);
            }
            if (protectedFor >= protectedPatience)
            {
                ignoreProtectedUntil = clock + 4f;
                provokedUntil = float.NegativeInfinity;
                Enter(State.Return);
            }
        }

        private bool IgnoringProtectedPlayer() => protectedNow && clock < ignoreProtectedUntil;

        private void TickAttack()
        {
            Vector3 target = PlayerPosition();
            FaceTowards(target);
            if (!attackLanded && stateTime >= attackHitMoment)
            {
                attackLanded = true;
                Transform player = PlayerLocator.Player;
                // the bite misses if the player stepped aside, out of reach or into the water
                if (player != null && !protectedNow && FlatDistance(player.position) <= attackRange + 0.5f
                    && AngleTo(player.position) <= attackHitAngle)
                {
                    Vector3 dir = (player.position - transform.position).normalized;
                    PlayerLocator.Health?.TakeDamage(new DamageInfo(AttackDamage, player.position, dir, gameObject));
                }
            }
            if (stateTime >= attackDuration)
            {
                nextAttack = clock + AttackCooldown;
                Enter(State.Chase);
            }
        }

        private void TickReturn()
        {
            agent.speed = patrolSpeed * 1.4f;
            if (stateTime < 0.05f)
                agent.SetDestination(home);
            if (SeesPlayerNow() && !IgnoringProtectedPlayer() && Vector3.Distance(transform.position, home) < LeashRange * 0.5f)
            {
                Enter(State.Chase);
                return;
            }
            if (!agent.pathPending && agent.remainingDistance <= agent.stoppingDistance + 0.3f)
            {
                health.ResetHealth();
                Enter(State.Patrol);
            }
        }

        /// <summary>Walks to where a noise came from, sniffs around, then goes home.</summary>
        private void TickInvestigate()
        {
            if (SeesPlayerNow())
            {
                Enter(State.Chase);
                return;
            }
            agent.speed = Mathf.Max(patrolSpeed * 1.8f, ChaseSpeed * 0.7f);
            if (stateTime < 0.05f || clock >= nextRepath)
            {
                nextRepath = clock + 0.4f;
                agent.SetDestination(investigateAt);
            }
            bool there = !agent.pathPending && agent.remainingDistance <= agent.stoppingDistance + 0.6f;
            if (there)
            {
                // sniff: turn slowly on the spot
                transform.Rotate(0f, 90f * Time.deltaTime, 0f);
                if (waitUntil <= 0f)
                    waitUntil = clock + 2.2f;
                else if (clock >= waitUntil)
                {
                    waitUntil = 0f;
                    Enter(State.Return);
                }
            }
            if (stateTime > 15f || Vector3.Distance(transform.position, home) > LeashRange)
                Enter(State.Return);
        }

        private void Enter(State next)
        {
            if (Current == State.Dead)
                return;
            Current = next;
            stateTime = 0f;
            switch (next)
            {
                case State.Suspicious:
                    AudioManager.Play(Sfx.CrabClick, transform.position);
                    break;
                case State.Attack:
                    attackLanded = false;
                    agent.ResetPath();
                    agent.velocity = Vector3.zero;
                    if (animator.CanPlay())
                        animator.SetTrigger(AttackId);
                    AudioManager.Play(Sfx.CrabAttack, transform.position);
                    break;
                case State.Patrol:
                case State.Investigate:
                    waitUntil = 0f;
                    break;
            }
            StateChanged?.Invoke(next);
        }

        // ------------------------------------------------------------------ rule freeze

        private void SetFrozen(bool frozen)
        {
            if (frozen == Frozen)
                return;
            Frozen = frozen;
            agent.isStopped = frozen;
            if (frozen)
                agent.velocity = Vector3.zero;
            if (animator != null)
                animator.speed = frozen ? 0f : 1f;
        }

        // ------------------------------------------------------------------ perception

        private bool SeesPlayerNow() => clock - lastSeen < 0.05f;

        private bool CanPerceivePlayer(in RuleContext ctx)
        {
            Transform player = PlayerLocator.Player;
            if (player == null || !PlayerLocator.IsAlive)
                return false;

            Vector3 to = player.position - transform.position;
            float dist = to.magnitude;
            float hear = rule != null ? rule.HearingRange(ctx, hearingRange) : hearingRange;
            if (dist <= hear)
                return true;

            float range = sightRange * (rule != null ? rule.PerceptionMultiplier(ctx) : 1f);
            if (range <= 0f || dist > range)
                return false;
            to.y = 0f;
            if (Vector3.Angle(transform.forward, to) > sightAngle * 0.5f)
                return false;

            Vector3 eye = transform.position + Vector3.up * eyeHeight;
            Vector3 target = PlayerLocator.AimPoint;
            if (Physics.Linecast(eye, target, out RaycastHit hit, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore))
                return hit.transform.IsChildOf(player) || hit.transform.IsChildOf(transform);
            return true;
        }

        /// <summary>Sound hunters react to short noises: the player's swings and landings, ringing stones.</summary>
        private void ListenForNoises()
        {
            if (!NoiseSystem.Hear(transform.position, lastNoiseCheck, 1f, out NoiseSystem.Noise n))
                return;
            lastNoiseCheck = n.Time;
            if (n.FromPlayer)
            {
                lastSeen = clock;
                lastKnown = n.Position;
                if (Current == State.Patrol || Current == State.Return || Current == State.Investigate)
                    Enter(State.Suspicious);
                return;
            }
            // something else made a noise (an echo stone): go and see, unless already hunting
            if (Current == State.Chase || Current == State.Attack)
                return;
            investigateAt = n.Position;
            if (Current != State.Investigate)
            {
                AudioManager.Play(Sfx.CrabClick, transform.position, 0.1f, 0.8f);
                Enter(State.Investigate);
            }
            else
                nextRepath = 0f;
        }

        // ------------------------------------------------------------------ damage

        private void OnDamaged(DamageInfo info)
        {
            if (Current == State.Dead)
                return;
            AudioManager.Play(Sfx.HitFlesh, transform.position);
            if (animator.CanPlay() && !Frozen)
                animator.SetTrigger(HitId);
            Vector3 push = info.Direction;
            push.y = 0f;
            if (push.sqrMagnitude > 0.001f && agent.isOnNavMesh)
                agent.Move(push.normalized * 0.45f);

            lastSeen = clock;
            Transform player = PlayerLocator.Player;
            if (player != null)
                lastKnown = player.position;
            provokedUntil = clock + Difficulty.provokedMemory;

            // hard islands: strike back at once if the player is in reach
            if (Difficulty.counterAttack && player != null && !Frozen && !protectedNow
                && FlatDistance(player.position) <= attackRange + 0.6f && Current != State.Attack)
            {
                nextAttack = clock;
                Enter(State.Chase);
                return;
            }
            if (Current == State.Patrol || Current == State.Suspicious || Current == State.Return || Current == State.Investigate)
                Enter(State.Chase);
        }

        private void OnDied()
        {
            Current = State.Dead;
            StateChanged?.Invoke(State.Dead);
            if (agent.isOnNavMesh)
                agent.isStopped = true;
            agent.enabled = false;
            foreach (Collider c in GetComponentsInChildren<Collider>())
                c.enabled = false;
            if (animator != null)
                animator.speed = 1f;
            if (animator.CanPlay())
                animator.SetTrigger(DieId);
            AudioManager.Play(Sfx.CrabDie, transform.position);
            GameStats.CrabsDefeated++;
            DropLoot();
            Defeated?.Invoke(this);
            Destroy(gameObject, corpseLifetime);
        }

        private void DropLoot()
        {
            if (lootPrefab == null)
                return;
            for (int i = 0; i < lootCount; i++)
            {
                Vector2 r = UnityEngine.Random.insideUnitCircle * 0.8f;
                Instantiate(lootPrefab, transform.position + new Vector3(r.x, 0.4f, r.y), Quaternion.identity);
            }
        }

        // ------------------------------------------------------------------ helpers

        private Vector3 PlayerPosition()
        {
            Transform player = PlayerLocator.Player;
            return player != null ? player.position : transform.position + transform.forward;
        }

        private void FaceTowards(Vector3 point, float speedMultiplier = 1f)
        {
            Vector3 to = point - transform.position;
            to.y = 0f;
            if (to.sqrMagnitude < 0.001f)
                return;
            transform.rotation = Quaternion.RotateTowards(transform.rotation, Quaternion.LookRotation(to), turnSpeed * speedMultiplier * Time.deltaTime);
        }

        private float AngleTo(Vector3 point)
        {
            Vector3 to = point - transform.position;
            to.y = 0f;
            return to.sqrMagnitude < 0.001f ? 0f : Vector3.Angle(transform.forward, to);
        }

        private float FlatDistance(Vector3 p)
        {
            Vector3 d = p - transform.position;
            d.y = 0f;
            return d.magnitude;
        }

        private static bool RandomPointNear(Vector3 centre, float radius, out Vector3 point)
        {
            for (int i = 0; i < 8; i++)
            {
                Vector2 r = UnityEngine.Random.insideUnitCircle * radius;
                if (NavMesh.SamplePosition(centre + new Vector3(r.x, 0f, r.y), out NavMeshHit hit, 2f, NavMesh.AllAreas))
                {
                    point = hit.position;
                    return true;
                }
            }
            point = centre;
            return false;
        }

        private void OnDrawGizmosSelected()
        {
            Vector3 h = Application.isPlaying ? home : transform.position;
            Gizmos.color = new Color(0.3f, 0.8f, 1f, 0.6f);
            Gizmos.DrawWireSphere(h, patrolRadius);
            Gizmos.color = new Color(1f, 0.8f, 0.2f, 0.6f);
            Gizmos.DrawWireSphere(transform.position, sightRange);
            Gizmos.color = new Color(1f, 0.3f, 0.3f, 0.6f);
            Gizmos.DrawWireSphere(transform.position, attackRange);
        }
    }
}
