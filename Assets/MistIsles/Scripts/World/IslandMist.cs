using System.Collections;
using MistIsles.Core;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace MistIsles.World
{
    /// <summary>
    /// The visible sign that an island is still "unsolved": a sea mist while the player is on it.
    ///
    /// Three layers, all faded out by Lift() when the guardian falls:
    ///  - a local post-processing volume: softer contrast, muted colours, a faint cool tint
    ///    (real coastal mist scatters light, so it brightens shadows instead of darkening);
    ///  - exponential-squared fog in a pale sky colour, so the far shore fades away;
    ///  - drifting mist banks: large soft billboards around the player that move with the wind,
    ///    fade when the camera gets close and wrap around upwind, so the mist visibly moves.
    ///
    /// Fog is a global setting, and every island has its own mist. Only the mist the player is in
    /// writes it; the original scene fog is captured once and restored when no mist is active.
    /// The volume needs a trigger collider covering the island (the setup tool adds one).
    /// </summary>
    [RequireComponent(typeof(Volume))]
    public class IslandMist : MonoBehaviour
    {
        [Header("Colour grading inside the mist")]
        [SerializeField, Range(-100f, 0f)] private float mistSaturation = -22f;
        [Tooltip("Mist scatters light: slightly brighter, not darker.")]
        [SerializeField] private float mistExposure = 0.12f;
        [SerializeField, Range(-100f, 0f)] private float mistContrast = -18f;
        [SerializeField] private Color mistTint = new Color(0.96f, 0.98f, 1f);
        [SerializeField] private float blendDistance = 12f;

        [Header("Fog")]
        [Tooltip("Exponential squared: clear up close, thick far away (about 1/density metres of visibility).")]
        [SerializeField] private float mistFogDensity = 0.022f;
        [SerializeField] private Color mistFogColor = new Color(0.78f, 0.85f, 0.9f);
        [SerializeField] private float liftSeconds = 4f;
        [SerializeField] private IslandController island;

        [Header("Drifting mist banks")]
        [SerializeField, Range(0, 80)] private int bankCount = 40;
        [SerializeField] private float bankRadius = 30f;
        [SerializeField] private Vector2 bankSize = new Vector2(7f, 15f);
        [SerializeField, Range(0f, 1f)] private float bankOpacity = 0.26f;
        [SerializeField] private Vector3 wind = new Vector3(1.1f, 0f, 0.45f);
        [Tooltip("Banks closer to the camera than this fade out, so the view never fills with white.")]
        [SerializeField] private float nearFade = 5f;
        [Tooltip("Unlit alpha-blended material (built by the setup tool). Banks are skipped without it.")]
        [SerializeField] private Material bankMaterial;

        private static IslandMist fogOwner;
        private static bool originalCaptured;
        private static bool originalFog;
        private static float originalDensity;
        private static Color originalColor;
        private static FogMode originalMode;

        private Volume volume;
        private bool lifted;
        private float liftFade = 1f;
        private float weight;

        private Transform[] banks;
        private float[] bankAlpha;
        private MaterialPropertyBlock block;
        private static Texture2D bankTexture;

        public void SetBankMaterial(Material m) => bankMaterial = m;

        private void Awake()
        {
            volume = GetComponent<Volume>();
            volume.isGlobal = false;
            volume.blendDistance = blendDistance;
            volume.priority = 10f;
            volume.weight = 1f;

            var profile = ScriptableObject.CreateInstance<VolumeProfile>();
            ColorAdjustments ca = profile.Add<ColorAdjustments>(true);
            ca.saturation.Override(mistSaturation);
            ca.postExposure.Override(mistExposure);
            ca.contrast.Override(mistContrast);
            ca.colorFilter.Override(mistTint);
            volume.sharedProfile = profile;

            if (island == null)
                island = GetComponentInParent<IslandController>();

            if (!originalCaptured)
            {
                originalCaptured = true;
                originalFog = RenderSettings.fog;
                originalDensity = RenderSettings.fogDensity;
                originalColor = RenderSettings.fogColor;
                originalMode = RenderSettings.fogMode;
            }
            BuildBanks();
        }

        private void Update()
        {
            Transform p = PlayerLocator.Player;
            bool playerHere = p != null && island != null && island.Area.Contains(p.position);
            float target = !lifted && playerHere ? 1f : 0f;
            weight = Mathf.MoveTowards(weight, target, Time.deltaTime / 2f);

            if (weight > 0.001f)
                fogOwner = this;
            if (fogOwner == this)
            {
                ApplyFog(weight * liftFade);
                if (weight <= 0.001f)
                    fogOwner = null;
            }
            UpdateBanks(p);
        }

        private static void ApplyFog(float w)
        {
            if (w <= 0.001f)
            {
                RestoreFog();
                return;
            }
            RenderSettings.fog = true;
            RenderSettings.fogMode = FogMode.ExponentialSquared;
            float baseDensity = originalFog ? originalDensity : 0f;
            RenderSettings.fogDensity = Mathf.Lerp(baseDensity, fogOwner.mistFogDensity, w);
            RenderSettings.fogColor = Color.Lerp(originalColor, fogOwner.mistFogColor, w);
        }

        private static void RestoreFog()
        {
            if (!originalCaptured)
                return;
            RenderSettings.fog = originalFog;
            RenderSettings.fogDensity = originalDensity;
            RenderSettings.fogColor = originalColor;
            RenderSettings.fogMode = originalMode;
        }

        public void Lift()
        {
            if (lifted)
                return;
            lifted = true;
            StartCoroutine(FadeOut());
        }

        private IEnumerator FadeOut()
        {
            for (float t = 0f; t < liftSeconds; t += Time.deltaTime)
            {
                liftFade = 1f - t / liftSeconds;
                volume.weight = liftFade;
                yield return null;
            }
            liftFade = 0f;
            volume.weight = 0f;
        }

        private void OnDisable()
        {
            if (fogOwner == this)
            {
                fogOwner = null;
                RestoreFog();
            }
        }

        // ------------------------------------------------------------------ mist banks

        private void BuildBanks()
        {
            if (bankMaterial == null || bankCount <= 0)
                return;
            if (bankTexture == null)
                bankTexture = MakeBankTexture(128);
            block = new MaterialPropertyBlock();
            block.SetTexture("_MainTex", bankTexture);
            block.SetTexture("_BaseMap", bankTexture);

            var root = new GameObject("MistBanks").transform;
            root.SetParent(transform, false);
            banks = new Transform[bankCount];
            bankAlpha = new float[bankCount];
            Vector3 c = island != null ? island.Area.center : transform.position;
            for (int i = 0; i < bankCount; i++)
            {
                GameObject q = GameObject.CreatePrimitive(PrimitiveType.Quad);
                Destroy(q.GetComponent<Collider>());
                q.name = "Bank" + i;
                q.layer = 2; // Ignore Raycast
                q.transform.SetParent(root, false);
                float size = Random.Range(bankSize.x, bankSize.y);
                q.transform.localScale = new Vector3(size * 1.6f, size, 1f);
                Vector2 r = Random.insideUnitCircle * bankRadius;
                q.transform.position = new Vector3(c.x + r.x, c.y, c.z + r.y);
                Renderer rend = q.GetComponent<Renderer>();
                rend.sharedMaterial = bankMaterial;
                rend.shadowCastingMode = ShadowCastingMode.Off;
                rend.receiveShadows = false;
                banks[i] = q.transform;
            }
        }

        private void UpdateBanks(Transform player)
        {
            if (banks == null)
                return;
            Camera cam = Camera.main;
            float globalAlpha = weight * liftFade * bankOpacity;
            bool visible = globalAlpha > 0.002f && cam != null && player != null;
            for (int i = 0; i < banks.Length; i++)
            {
                Transform b = banks[i];
                if (b.gameObject.activeSelf != visible)
                    b.gameObject.SetActive(visible);
                if (!visible)
                    continue;

                // drift, and wrap around the player so the banks are always nearby
                Vector3 pos = b.position + wind * Time.deltaTime;
                Vector3 rel = pos - player.position;
                rel.y = 0f;
                if (rel.magnitude > bankRadius)
                {
                    Vector3 upwind = wind.sqrMagnitude > 0.001f ? -wind.normalized : Random.onUnitSphere;
                    upwind.y = 0f;
                    Vector2 jitter = Random.insideUnitCircle * bankRadius * 0.5f;
                    pos = player.position + upwind.normalized * bankRadius * 0.9f + new Vector3(jitter.x, 0f, jitter.y);
                    bankAlpha[i] = 0f;
                }
                // float low over the ground or sea, a little above the player's eyes
                pos.y = player.position.y + 1.2f + Mathf.Sin(i * 1.7f) * 1.5f;
                b.position = pos;

                Vector3 toCam = cam.transform.position - pos;
                toCam.y = 0f;
                if (toCam.sqrMagnitude > 0.01f)
                    b.rotation = Quaternion.LookRotation(-toCam.normalized, Vector3.up);

                float camDist = Vector3.Distance(cam.transform.position, pos);
                float near = Mathf.Clamp01((camDist - nearFade) / nearFade);
                bankAlpha[i] = Mathf.MoveTowards(bankAlpha[i], 1f, Time.deltaTime * 0.5f);
                float a = globalAlpha * near * bankAlpha[i];
                Color tint = mistFogColor;
                tint.a = a;
                block.SetColor("_Color", tint);
                block.SetColor("_BaseColor", tint);
                b.GetComponent<Renderer>().SetPropertyBlock(block);
            }
        }

        /// <summary>A soft, cloudy round blot: layered Perlin noise inside a radial falloff.</summary>
        private static Texture2D MakeBankTexture(int size)
        {
            var tex = new Texture2D(size, size, TextureFormat.RGBA32, false) { wrapMode = TextureWrapMode.Clamp, name = "MistBank" };
            var px = new Color32[size * size];
            float seed = Random.value * 100f;
            for (int y = 0; y < size; y++)
                for (int x = 0; x < size; x++)
                {
                    float u = (x + 0.5f) / size * 2f - 1f, v = (y + 0.5f) / size * 2f - 1f;
                    float r = Mathf.Sqrt(u * u + v * v);
                    float fall = Mathf.Clamp01(1f - r);
                    fall = fall * fall * (3f - 2f * fall);
                    float n = 0.55f * Mathf.PerlinNoise(seed + x * 0.035f, seed + y * 0.035f)
                            + 0.3f * Mathf.PerlinNoise(seed + 40f + x * 0.08f, seed + 40f + y * 0.08f)
                            + 0.15f * Mathf.PerlinNoise(seed + 80f + x * 0.17f, seed + 80f + y * 0.17f);
                    byte a = (byte)Mathf.Clamp(fall * Mathf.Lerp(0.35f, 1f, n) * 255f, 0f, 255f);
                    px[y * size + x] = new Color32(255, 255, 255, a);
                }
            tex.SetPixels32(px);
            tex.Apply(false, true);
            return tex;
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics()
        {
            fogOwner = null;
            originalCaptured = false;
            bankTexture = null;
        }
    }
}
