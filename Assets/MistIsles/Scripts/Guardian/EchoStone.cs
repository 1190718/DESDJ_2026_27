using System.Collections;
using MistIsles.Core;
using MistIsles.Rules;
using UnityEngine;

namespace MistIsles.Guardian
{
    /// <summary>
    /// A standing stone in the Echo Warden's arena. Hitting it with the sword makes it ring:
    /// a loud noise that every creature within range hears, the warden included. The warden
    /// charges at the sound and, since the stone is hard, crashes into it and is stunned.
    /// It needs a few seconds to stop humming before it can ring again (the band goes dark).
    /// Sword hits never hurt it: its Health blocks everything and turns the block into a ring.
    /// </summary>
    [RequireComponent(typeof(Health))]
    public class EchoStone : MonoBehaviour
    {
        [SerializeField] private float ringRadius = 45f;
        [SerializeField] private float cooldown = 4f;
        [Tooltip("The glowing band; its emission shows whether the stone can ring.")]
        [SerializeField] private Renderer band;
        [Tooltip("Unlit transparent material for the expanding sound ring (the sword-slash material).")]
        [SerializeField] private Material ringMaterial;
        [SerializeField] private Color glow = new Color(0.45f, 0.85f, 1f);

        private Health health;
        private float readyAt;
        private MaterialPropertyBlock block;

        public bool Ready => Time.time >= readyAt;

        public void Configure(Renderer glowBand, Material soundRing)
        {
            band = glowBand;
            ringMaterial = soundRing;
        }

        private void Awake()
        {
            health = GetComponent<Health>();
            health.DamageFilter = _ => false;
            health.Blocked += _ => Ring();
            block = new MaterialPropertyBlock();
            SetGlow(1f);
        }

        public void Ring()
        {
            if (!Ready)
            {
                AudioManager.Play(Sfx.ShellClang, transform.position, 0.05f, 0.35f);
                return;
            }
            readyAt = Time.time + cooldown;
            AudioManager.Play(Sfx.ShellClang, transform.position, 0f, 1f);
            AudioManager.Play(Sfx.GuardianArmorOpen, transform.position, 0.02f, 0.8f);
            NoiseSystem.Emit(transform.position, ringRadius, false, gameObject);
            StartCoroutine(Pulse());
            if (ringMaterial != null)
                StartCoroutine(SoundRing());
        }

        private IEnumerator Pulse()
        {
            for (float t = 0f; t < cooldown; t += Time.deltaTime)
            {
                float k = t / cooldown;
                // flash, then dark, then slowly back
                SetGlow(t < 0.25f ? 4f : Mathf.Lerp(0.05f, 1f, k * k));
                yield return null;
            }
            SetGlow(1f);
        }

        private void SetGlow(float intensity)
        {
            if (band == null)
                return;
            band.GetPropertyBlock(block);
            block.SetColor("_EmissionColor", glow * intensity);
            block.SetColor("_BaseColor", Color.Lerp(new Color(0.15f, 0.2f, 0.25f), glow, Mathf.Clamp01(intensity)));
            band.SetPropertyBlock(block);
        }

        /// <summary>A flat ring that spreads out over the ground: you can see the sound travel.</summary>
        private IEnumerator SoundRing()
        {
            var go = new GameObject("SoundRing");
            go.transform.position = transform.position + Vector3.up * 0.4f;
            LineRenderer line = go.AddComponent<LineRenderer>();
            line.sharedMaterial = ringMaterial;
            line.loop = true;
            line.useWorldSpace = false;
            line.positionCount = 48;
            line.widthMultiplier = 0.25f;
            line.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            const float seconds = 1.2f;
            float maxR = Mathf.Min(ringRadius, 20f);
            for (float t = 0f; t < seconds; t += Time.deltaTime)
            {
                float k = t / seconds;
                float r = Mathf.Lerp(0.8f, maxR, 1f - (1f - k) * (1f - k));
                for (int i = 0; i < 48; i++)
                {
                    float a = i * Mathf.PI * 2f / 48f;
                    line.SetPosition(i, new Vector3(Mathf.Cos(a) * r, 0f, Mathf.Sin(a) * r));
                }
                Color c = glow;
                c.a = 0.8f * (1f - k);
                line.startColor = c;
                line.endColor = c;
                yield return null;
            }
            Destroy(go);
        }
    }
}
