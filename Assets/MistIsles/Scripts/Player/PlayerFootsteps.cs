using MistIsles.Core;
using MistIsles.World;
using StarterAssets;
using UnityEngine;

namespace MistIsles.Player
{
    /// <summary>
    /// Footstep sounds for walking and running, none while crouching. The steps come from the
    /// walk and run animations (their OnFootstep events, forwarded from the hero model by
    /// AnimationEventForwarder), so they match the feet. The Starter Assets controller played
    /// them as 3D sounds at the character, which the camera 10 m away barely heard: here they
    /// play close to the listener, louder when sprinting.
    /// Added at runtime by PlayerGroundingAssist.
    /// </summary>
    public class PlayerFootsteps : MonoBehaviour
    {
        [SerializeField, Range(0f, 1f)] private float walkVolume = 0.32f;
        [SerializeField, Range(0f, 1f)] private float runVolume = 0.55f;
        [SerializeField, Range(0f, 1f)] private float landingVolume = 0.6f;
        [Tooltip("Two events closer than this (blend of walk and run) count as one step.")]
        [SerializeField] private float minStepInterval = 0.14f;

        private ThirdPersonController tpc;
        private AudioClip[] steps;
        private AudioClip landing;
        private AudioSource source;
        private float lastStep = float.NegativeInfinity;
        private int lastClip = -1;

        private void Awake()
        {
            tpc = GetComponent<ThirdPersonController>();
            if (tpc != null)
            {
                steps = tpc.FootstepAudioClips;
                landing = tpc.LandingAudioClip;
                tpc.ExternalFootsteps = true;
            }
            source = gameObject.AddComponent<AudioSource>();
            source.playOnAwake = false;
            source.loop = false;
            source.spatialBlend = 0f;
        }

        // ---- animation events (sent to the player by AnimationEventForwarder)

        public void OnFootstep(AnimationEvent e)
        {
            if (e.animatorClipInfo.weight <= 0.5f || !CanStep())
                return;
            if (Time.time - lastStep < minStepInterval || steps == null || steps.Length == 0)
                return;
            lastStep = Time.time;
            float speed = tpc.CurrentSpeed;
            if (speed < 0.4f)
                return;
            float run = Mathf.InverseLerp(tpc.MoveSpeed, tpc.SprintSpeed, speed);
            Play(NextStep(), Mathf.Lerp(walkVolume, runVolume, run), Random.Range(0.93f, 1.07f));
        }

        public void OnLand(AnimationEvent e)
        {
            if (e.animatorClipInfo.weight <= 0.5f || landing == null || !CanStep())
                return;
            Play(landing, landingVolume, Random.Range(0.95f, 1.05f));
        }

        private bool CanStep()
        {
            return tpc != null && tpc.enabled && tpc.Grounded && !tpc.IsCrouching && !GamePause.IsPaused
                   && !RaftTravel.PlayerAboard && !ClimbSpot.PlayerClimbing;
        }

        private AudioClip NextStep()
        {
            // never the same clip twice in a row
            int i = Random.Range(0, steps.Length);
            if (steps.Length > 1 && i == lastClip)
                i = (i + 1) % steps.Length;
            lastClip = i;
            return steps[i];
        }

        private void Play(AudioClip clip, float volume, float pitch)
        {
            if (clip == null)
                return;
            source.pitch = pitch;
            source.PlayOneShot(clip, volume * AudioManager.EffectsVolume);
        }
    }
}
