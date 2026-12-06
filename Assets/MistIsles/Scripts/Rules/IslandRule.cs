using System;
using MistIsles.Core;
using UnityEngine;

namespace MistIsles.Rules
{
    /// <summary>What a rule can look at when deciding how a creature behaves this frame.</summary>
    public readonly struct RuleContext
    {
        public readonly Vector3 PlayerPosition;
        public readonly float PlayerSpeed;
        public readonly bool PlayerMoving;
        public readonly float PlayerStillTime;
        /// <summary>How far the player's own sounds carry right now (metres; 0 = silent).</summary>
        public readonly float PlayerNoise;
        /// <summary>The player stands in water: a puddle, a shallow-water zone or the sea by the shore.</summary>
        public readonly bool PlayerInWater;
        public readonly Vector3 SelfPosition;

        public RuleContext(Vector3 playerPosition, float playerSpeed, bool playerMoving, float playerStillTime,
                           float playerNoise, bool playerInWater, Vector3 selfPosition)
        {
            PlayerPosition = playerPosition;
            PlayerSpeed = playerSpeed;
            PlayerMoving = playerMoving;
            PlayerStillTime = playerStillTime;
            PlayerNoise = playerNoise;
            PlayerInWater = playerInWater;
            SelfPosition = selfPosition;
        }

        public float DistanceToPlayer => Vector3.Distance(PlayerPosition, SelfPosition);

        public static RuleContext For(Transform self)
        {
            PlayerMotionTracker t = PlayerMotionTracker.Instance;
            Transform p = PlayerLocator.Player;
            return new RuleContext(
                p != null ? p.position : self.position,
                t != null ? t.Speed : 0f,
                t != null && t.IsMoving,
                t != null ? t.StillTime : 0f,
                MistIsles.Rules.PlayerNoise.Instance != null ? MistIsles.Rules.PlayerNoise.Instance.Radius : 0f,
                t != null && t.InWater,
                self.position);
        }
    }

    /// <summary>
    /// How hard an island's creatures fight. Lives on the rule asset because every creature
    /// already receives its island's rule, so islands 2 and 3 can be harder without new wiring.
    /// </summary>
    [Serializable]
    public struct CreatureDifficulty
    {
        [Tooltip("Multiplies each creature's chase speed.")]
        public float chaseSpeedMultiplier;
        [Tooltip("Seconds a creature keeps hunting after it last perceived the player.")]
        public float loseInterestAfter;
        [Tooltip("How far from home a creature follows the player before giving up.")]
        public float leashRange;
        [Tooltip("Multiplies the pause between attacks (lower = attacks more often).")]
        public float attackCooldownMultiplier;
        [Tooltip("Extra damage per hit.")]
        public int damageBonus;
        [Tooltip("After being hit, a creature knows where the player is for this many seconds, whatever the rule says about its senses.")]
        public float provokedMemory;
        [Tooltip("A creature that is hit strikes back at once if the player is in reach, ignoring its attack cooldown.")]
        public bool counterAttack;

        public static CreatureDifficulty Normal => new CreatureDifficulty
        {
            chaseSpeedMultiplier = 1f, loseInterestAfter = 3.5f, leashRange = 20f,
            attackCooldownMultiplier = 1f, damageBonus = 0, provokedMemory = 2f, counterAttack = false,
        };

        public static CreatureDifficulty Hard => new CreatureDifficulty
        {
            chaseSpeedMultiplier = 1.3f, loseInterestAfter = 7f, leashRange = 34f,
            attackCooldownMultiplier = 0.75f, damageBonus = 2, provokedMemory = 6f, counterAttack = true,
        };
    }

    /// <summary>
    /// An island's "invisible system". It is never shown to the player: they only see its
    /// effects on creatures and must deduce it. Each island references one rule asset, and
    /// every enemy on that island asks the rule before it moves, perceives or attacks.
    /// New rules are new subclasses; enemy code does not change.
    /// </summary>
    public abstract class IslandRule : ScriptableObject
    {
        [SerializeField] private string ruleName = "Unnamed rule";
        [Tooltip("Shown when the player buys a hint or answers the card wrongly.")]
        [SerializeField, TextArea(2, 4)] private string hint = "";
        [Tooltip("Shown once the rule is deduced on the Cartographer's Card.")]
        [SerializeField, TextArea(2, 4)] private string revealText = "";
        [SerializeField] private CreatureDifficulty difficulty = CreatureDifficulty.Normal;

        public string RuleName => ruleName;
        public string Hint => hint;
        public string RevealText => revealText;
        public CreatureDifficulty Difficulty => difficulty;

        /// <summary>May the creature move (walk, turn, attack) this frame?</summary>
        public virtual bool AllowsMovement(in RuleContext ctx) => true;

        /// <summary>Multiplier applied to the creature's sight range (0 = blind).</summary>
        public virtual float PerceptionMultiplier(in RuleContext ctx) => 1f;

        /// <summary>Distance at which the creature notices the player without seeing them.</summary>
        public virtual float HearingRange(in RuleContext ctx, float baseRange) => baseRange;

        /// <summary>
        /// Creatures hunt by sound: they react to noises (sword swings, ringing stones, landings)
        /// and go to where a sound came from instead of following the player's real position.
        /// </summary>
        public virtual bool HuntsBySound => false;

        /// <summary>The player cannot be attacked right now (creatures keep their distance).</summary>
        public virtual bool PlayerProtected(in RuleContext ctx) => false;

        public void Configure(string name, string hintText, string reveal)
        {
            ruleName = name;
            hint = hintText;
            revealText = reveal;
        }

        public void SetDifficulty(CreatureDifficulty value) => difficulty = value;

        /// <summary>Assets saved before the difficulty existed load it as all zeros.</summary>
        private void OnEnable()
        {
            if (difficulty.chaseSpeedMultiplier <= 0f)
                difficulty = CreatureDifficulty.Normal;
        }
    }
}
