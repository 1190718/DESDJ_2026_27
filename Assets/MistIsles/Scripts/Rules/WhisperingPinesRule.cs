using UnityEngine;

namespace MistIsles.Rules
{
    /// <summary>
    /// Whispering Pines: the creatures are blind and hunt by sound.
    /// They never see the player. They notice the player only when the player's own noise
    /// reaches them (walking carries a few metres, sprinting much further, a sword swing or a
    /// heavy landing further still), and they run to where the sound came from. A ringing echo
    /// stone pulls them away. Standing still, walking past at a distance or crouching is safe.
    /// </summary>
    [CreateAssetMenu(fileName = "WhisperingPines_Rule", menuName = "Mist Isles/Rules/Whispering Pines (they hunt by sound)")]
    public class WhisperingPinesRule : IslandRule
    {
        [Tooltip("Even a silent player is noticed this close (breathing, scent).")]
        [SerializeField, Min(0f)] private float touchRange = 1.2f;

        public override float PerceptionMultiplier(in RuleContext ctx) => 0f;

        /// <summary>A crouching player makes no sound: not heard at any distance, not even up close.</summary>
        public override float HearingRange(in RuleContext ctx, float baseRange) =>
            PlayerNoise.Instance != null && PlayerNoise.Instance.Silent ? 0f : Mathf.Max(touchRange, ctx.PlayerNoise);

        public override bool HuntsBySound => true;
    }
}
