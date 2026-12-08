using System.Collections;
using MistIsles.Bosses.Kraken;
using MistIsles.Core;
using MistIsles.Player;
using MistIsles.Rules;
using MistIsles.UI;
using MistIsles.World;
using StarterAssets;
using UnityEngine;

namespace MistIsles.Guardian
{
    /// <summary>
    /// Connects the Kraken boss (Assets/MistIsles/Bosses/Kraken) to the island systems, so the
    /// Drowned Isle works like the other islands: it sleeps until the rule card is answered,
    /// its health shows in the boss bar, its hits go through the player's Health, and on the
    /// player's death it is replaced by a fresh, sleeping kraken.
    ///
    /// The kraken itself already obeys the Drowned Isle rule (water protects the player and is
    /// its weakness: slams that land in water get stuck and stun it). Shallow water is any
    /// KrakenWaterZone: the coast in front of it and the island's puddles.
    /// </summary>
    public class KrakenGuardian : IslandGuardian
    {
        [SerializeField] private string displayName = "The Kraken";
        [SerializeField] private GameObject krakenPrefab;
        [SerializeField] private IslandRule rule;

        private KrakenBoss boss;
        private Health bar;
        private bool awake;
        private bool defeated;
        private bool blockedToastShown;
        private bool stunToastShown;

        public override string DisplayName => displayName;
        public KrakenBoss Boss => boss;

        public void Configure(GameObject prefab) => krakenPrefab = prefab;

        public override void SetRule(IslandRule newRule) => rule = newRule;

        private void Awake()
        {
            // The boss bar reads a Health. This one only mirrors the kraken's own health; it sits on
            // its own object so no sword ever finds it.
            var barGo = new GameObject("KrakenHealthBar");
            barGo.transform.SetParent(transform, false);
            bar = barGo.AddComponent<Health>();
            Spawn();
        }

        private void Start()
        {
            Transform p = PlayerLocator.Player;
            if (p != null && p.GetComponent<PlayerKrakenReceiver>() == null)
                p.gameObject.AddComponent<PlayerKrakenReceiver>();
        }

        private void Spawn()
        {
            if (krakenPrefab == null)
            {
                Debug.LogWarning("[Mist Isles] KrakenGuardian has no kraken prefab. Run Tools > Mist Isles > Kraken > Setup Kraken Assets, then the island 3 setup.", this);
                return;
            }
            // Not parented under the island: a resized island would stretch the kraken (and its reach).
            Vector3 at = OpenWaterSpot(out Quaternion facing);
            GameObject go = Instantiate(krakenPrefab, at, facing);
            go.name = "Kraken";
            boss = go.GetComponent<KrakenBoss>();
            if (boss == null)
            {
                Debug.LogWarning("[Mist Isles] The kraken prefab has no KrakenBoss component.", this);
                return;
            }
            boss.awakenOnStart = false;
            boss.awakenRadius = 0f;

            Transform p = PlayerLocator.Player;
            if (p != null)
            {
                boss.player = p;
                // while grabbed, nothing of ours may move or clamp the player
                boss.disableOnPlayerWhileGrabbed = new Behaviour[]
                {
                    p.GetComponent<ThirdPersonController>(), p.GetComponent<PlayerGroundingAssist>(),
                    p.GetComponent<PlayerBoundary>(), p.GetComponent<PlayerCombat>(),
                };
            }
            bar.SetMax(Mathf.Max(1, boss.maxHealth), refill: true);
            boss.onHealthChanged01.AddListener(SyncBar);
            boss.onDefeated.AddListener(OnKrakenDefeated);
            boss.onStunned.AddListener(OnStunned);
            boss.onWeakPointBlocked.AddListener(OnBlocked);
            boss.onWeakPointHit.AddListener(() => AudioManager.Play(Sfx.HitFlesh, boss.transform.position, 0.05f, 1.3f));
            boss.onSlamImpact.AddListener(at => AudioManager.Play(Sfx.GuardianSlam, at, 0.05f, 0.8f));
            boss.onRoar.AddListener(() => AudioManager.Play(Sfx.GuardianRoar, boss.transform.position, 0f));
            // asleep it does not exist: nothing of it shows under the sand or the water until the fight
            go.SetActive(false);
        }

        /// <summary>
        /// Where the kraken rises: its own spot if the water there is open, otherwise the first open
        /// spot further out to sea (away from the island's middle). It rises from under the water,
        /// so a rock above it means it comes up inside the rock.
        /// </summary>
        private Vector3 OpenWaterSpot(out Quaternion facing)
        {
            Vector3 start = transform.position;
            facing = transform.rotation;
            IslandController island = GetComponentInParent<IslandController>();
            Vector3 centre = island != null ? island.Area.center : start - transform.forward * 10f;
            Vector3 outward = start - centre;
            outward.y = 0f;
            outward = outward.sqrMagnitude > 0.01f ? outward.normalized : -transform.forward;
            for (float d = 0f; d <= 30f; d += 1f)
            {
                Vector3 p = start + outward * d;
                if (!OpenWater(p))
                    continue;
                if (d > 0f)
                {
                    facing = Quaternion.LookRotation(-outward);
                    Debug.Log($"[Mist Isles] The kraken's spot was inside rock; it rises {d:0} m further out at {p}. Move 'KrakenGuardian' in the scene to choose another spot.", this);
                }
                return p;
            }
            return start;
        }

        /// <summary>No solid scenery in the column the kraken's body rises through.</summary>
        private static bool OpenWater(Vector3 p)
        {
            const float radius = 3.5f;
            Collider[] hits = Physics.OverlapCapsule(p + Vector3.up * (radius - 0.5f), p + Vector3.up * 8f, radius,
                                                     Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore);
            Transform player = PlayerLocator.Player;
            foreach (Collider c in hits)
            {
                if (c.gameObject.layer == 4 || c.gameObject.name == "Ocean")
                    continue;
                if (player != null && c.transform.IsChildOf(player))
                    continue;
                if (c.attachedRigidbody != null && !c.attachedRigidbody.isKinematic)
                    continue;
                return false;
            }
            return true;
        }

        public override void Awaken()
        {
            if (boss == null || awake || defeated)
                return;
            awake = true;
            StartCoroutine(Rise());
            AudioManager.PlayMusic(MusicTrack.Guardian);
            GameHUD.ShowBoss(displayName, bar, () => boss != null && boss.State == KrakenState.Stunned);
            GameHUD.Toast("The sea boils. Something huge rises from the deep!", GameHUD.Danger, 3.5f);
        }

        /// <summary>Shows the kraken and wakes it a frame later, once its Start has put it in the hidden pose.</summary>
        private IEnumerator Rise()
        {
            if (boss == null)
                yield break;
            boss.gameObject.SetActive(true);
            yield return null;
            if (boss != null && awake && !defeated)
                boss.Awaken();
        }

        public override void ResetToDormant()
        {
            if (defeated)
                return;
            StopAllCoroutines();
            if (boss != null)
            {
                Destroy(boss.gameObject);
                boss = null;
            }
            // a kraken destroyed in the middle of a grab cannot give the player back: do it here
            RestorePlayer();
            if (awake)
            {
                GameHUD.HideBoss();
                AudioManager.PlayMusic(MusicTrack.Island);
            }
            awake = false;
            stunToastShown = false;
            Spawn();
        }

        private static void RestorePlayer()
        {
            Transform p = PlayerLocator.Player;
            if (p == null)
                return;
            foreach (Behaviour b in new Behaviour[]
                     {
                         p.GetComponent<ThirdPersonController>(), p.GetComponent<PlayerGroundingAssist>(),
                         p.GetComponent<PlayerBoundary>(), p.GetComponent<PlayerCombat>(),
                     })
                if (b != null)
                    b.enabled = true;
            CharacterController cc = p.GetComponent<CharacterController>();
            if (cc != null)
                cc.enabled = true;
        }

        private void SyncBar(float fraction)
        {
            int target = Mathf.RoundToInt(Mathf.Clamp01(fraction) * bar.Max);
            int lost = bar.Current - target;
            if (lost > 0)
                bar.TakeDamage(new DamageInfo(lost, boss != null ? boss.transform.position : transform.position, Vector3.zero, null));
        }

        private void OnStunned()
        {
            if (stunToastShown)
                return;
            stunToastShown = true;
            GameHUD.Toast("Its tentacle is stuck in the water! Strike the glowing crystals!", GameHUD.Good, 3.5f);
        }

        private void OnBlocked()
        {
            AudioManager.Play(Sfx.ShellClang, boss != null ? boss.transform.position : transform.position);
            if (blockedToastShown)
                return;
            blockedToastShown = true;
            GameHUD.Toast("The crystals are out of reach while it thrashes...", GameHUD.Neutral, 3f);
        }

        private void OnKrakenDefeated()
        {
            if (defeated)
                return;
            defeated = true;
            GameHUD.HideBoss();
            AudioManager.PlayMusic(MusicTrack.Island);
            RaiseDefeated();
        }

        private void OnDrawGizmos()
        {
            Gizmos.color = new Color(0.3f, 0.5f, 1f, 0.6f);
            Gizmos.DrawWireSphere(transform.position, 1.5f);
            Gizmos.DrawLine(transform.position, transform.position + transform.forward * 7f);
        }
    }
}
