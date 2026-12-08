using System.Collections.Generic;
using MistIsles.Core;
using MistIsles.Enemies;
using MistIsles.World;
using TMPro;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using UnityEngine.UI;

namespace MistIsles.UI
{
    /// <summary>
    /// Round minimap under the objective, top right. It turns with the camera (up is where the
    /// camera looks) and shows the real island from above, without the mist.
    ///
    /// On it: the player (arrow in the middle), creatures (red), camps that still guard a map
    /// fragment (orange rings), dropped map fragments (parchment), ladders (brown), rafts (teal) and
    /// the current goal, pinned to the edge when it is out of view: the nearest camp while map
    /// fragments are missing, then the gold card, then the guardian, then the raft on to the next
    /// island, and the landing while sailing. Small arrows next to the goal tell whether it is far
    /// above or below (cliffs, terraces).
    ///
    /// GameHUD builds it. A second camera renders the island from above into a texture; fog is
    /// switched off just for that camera, and the mist banks (Ignore Raycast layer) are left out.
    /// The frame is a bevelled stone ring with iron studs and a stone badge for north, drawn into
    /// textures when the game starts (no image files).
    ///
    /// M opens the full map (Minimap.FullMap.cs): north up, drag to move it, mouse wheel to zoom.
    /// </summary>
    public partial class Minimap : MonoBehaviour
    {
        [Tooltip("Diameter of the map on a 1920x1080 screen.")]
        [SerializeField] private float diameter = 250f;
        [Tooltip("Metres from the player to the edge of the map.")]
        [SerializeField] private float range = 55f;
        [SerializeField] private int textureSize = 384;
        [SerializeField] private float cameraHeight = 120f;

        private static readonly Color Frame = new Color(0.11f, 0.11f, 0.12f, 0.96f);
        private static readonly Color BadgeText = new Color(0.93f, 0.89f, 0.80f);
        private static readonly Color Mob = new Color(0.95f, 0.27f, 0.25f);
        private static readonly Color CampColor = new Color(1f, 0.62f, 0.2f);
        private static readonly Color CardColor = new Color(1f, 0.82f, 0.28f);
        private static readonly Color BossColor = new Color(0.78f, 0.3f, 0.95f);
        private static readonly Color RaftColor = new Color(0.25f, 0.88f, 0.78f);
        private static readonly Color LandingColor = new Color(0.45f, 1f, 0.5f);
        private static readonly Color LadderColor = new Color(0.62f, 0.43f, 0.24f);
        private static readonly Color FragmentColor = new Color(0.98f, 0.92f, 0.72f);

        private RectTransform frame, arrow, northLabel;
        private Camera mapCamera;
        private RenderTexture texture;
        private bool savedFog;
        private float radiusPx;

        /// <summary>Where markers go and how the world maps onto it (the round minimap or the full map).</summary>
        private sealed class View
        {
            public RectTransform parent;
            public readonly List<Image> pool = new List<Image>();
            public int used;
            public Vector3 centre;
            public Quaternion toMap = Quaternion.identity;
            public float pxPerMetre = 1f;
            public bool round;
            public float radius;
            public Vector2 half;
        }

        private readonly View mini = new View { round = true };
        private float nextScan;
        private readonly List<(EnemyBrain brain, Health health)> enemies = new List<(EnemyBrain, Health)>();
        private readonly List<(MobCamp camp, IslandController island)> camps = new List<(MobCamp, IslandController)>();
        private readonly List<(MapFragment fragment, bool hidden)> fragments = new List<(MapFragment, bool)>();
        private readonly List<ClimbSpot> ladders = new List<ClimbSpot>();
        private readonly List<RaftTravel> rafts = new List<RaftTravel>();

        private static Sprite disc, ring, hoop, diamond, arrowSprite, chevron, square, stud, badge;
        private static Sprite stoneRing;
        private static float stoneRingInner = -1f;

        // ------------------------------------------------------------------ building

        /// <summary>Builds the map in the HUD canvas, its top right corner at <paramref name="topRight"/>.</summary>
        public void Build(Transform canvas, Vector2 topRight)
        {
            MakeSprites();
            radiusPx = diameter * 0.5f;
            const float border = 16f;
            MakeStoneRing((radiusPx - 2f) / (radiusPx + border));

            frame = UIFactory.Rect("Minimap", canvas, new Vector2(1f, 1f), new Vector2(1f, 1f), topRight, new Vector2(diameter + border * 2f, diameter + border * 2f));
            AddImage(frame, disc, Frame);

            RectTransform maskRt = UIFactory.Rect("Mask", frame, new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), Vector2.zero, new Vector2(diameter, diameter));
            AddImage(maskRt, disc, Color.white);
            maskRt.gameObject.AddComponent<Mask>().showMaskGraphic = false;

            texture = new RenderTexture(textureSize, textureSize, 16, RenderTextureFormat.ARGB32) { name = "MistIsles_Minimap", antiAliasing = 2 };
            RectTransform mapRt = UIFactory.Stretch("Map", maskRt);
            var map = mapRt.gameObject.AddComponent<RawImage>();
            map.texture = texture;
            map.raycastTarget = false;

            // soft dark edge inside the circle
            RectTransform shade = UIFactory.Stretch("Shade", maskRt);
            AddImage(shade, ring, new Color(0f, 0.03f, 0.06f, 0.45f));

            mini.parent = UIFactory.Stretch("Markers", maskRt);
            mini.radius = radiusPx;

            arrow = UIFactory.Rect("Player", maskRt, new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), Vector2.zero, new Vector2(26f, 26f));
            RectTransform arrowShadow = UIFactory.Rect("Shadow", arrow, new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(0f, -1f), new Vector2(32f, 32f));
            AddImage(arrowShadow, arrowSprite, new Color(0f, 0f, 0f, 0.6f));
            RectTransform arrowFill = UIFactory.Stretch("Fill", arrow);
            AddImage(arrowFill, arrowSprite, Color.white);

            // stone rim with iron studs, and the north badge, on top of everything
            RectTransform rim = UIFactory.Stretch("Rim", frame);
            AddImage(rim, stoneRing, Color.white);
            float studRadius = radiusPx + border * 0.5f - 1f;
            for (int i = 0; i < 8; i++)
            {
                float a = (22.5f + i * 45f) * Mathf.Deg2Rad;
                RectTransform s = UIFactory.Rect("Stud", frame, new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f),
                    new Vector2(Mathf.Sin(a), Mathf.Cos(a)) * studRadius, new Vector2(11f, 11f));
                AddImage(s, stud, Color.white);
            }
            northLabel = UIFactory.Rect("North", frame, new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), Vector2.zero, new Vector2(30f, 30f));
            AddImage(northLabel, badge, Color.white);
            TextMeshProUGUI n = UIFactory.Text("N", northLabel, "N", 17, TextAlignmentOptions.Center, BadgeText, FontStyles.Bold);
            n.textWrappingMode = TextWrappingModes.NoWrap;
            n.outlineWidth = 0.25f;
            n.outlineColor = new Color32(20, 20, 22, 255);

            BuildCamera();
            BuildFullMap();
        }

        private static Image AddImage(RectTransform rt, Sprite sprite, Color color)
        {
            var img = rt.gameObject.AddComponent<Image>();
            img.sprite = sprite;
            img.color = color;
            img.raycastTarget = false;
            return img;
        }

        private void BuildCamera()
        {
            var go = new GameObject("MistIsles_MinimapCamera");
            go.transform.SetParent(transform, false);
            mapCamera = go.AddComponent<Camera>();
            mapCamera.orthographic = true;
            mapCamera.orthographicSize = range;
            mapCamera.clearFlags = CameraClearFlags.SolidColor;
            mapCamera.backgroundColor = new Color(0.08f, 0.22f, 0.32f);
            mapCamera.nearClipPlane = 1f;
            mapCamera.farClipPlane = cameraHeight + 150f;
            // no UI, no mist banks (Ignore Raycast)
            mapCamera.cullingMask = ~((1 << 5) | (1 << 2));
            mapCamera.targetTexture = texture;
            mapCamera.depth = -10f;
            mapCamera.allowHDR = false;
            mapCamera.allowMSAA = false;
            UniversalAdditionalCameraData data = mapCamera.GetUniversalAdditionalCameraData();
            if (data != null)
            {
                data.renderPostProcessing = false;
                data.renderShadows = false;
                data.antialiasing = AntialiasingMode.None;
                data.requiresDepthTexture = false;
                data.requiresColorTexture = false;
            }
        }

        private void OnEnable()
        {
            RenderPipelineManager.beginCameraRendering += BeforeRender;
            RenderPipelineManager.endCameraRendering += AfterRender;
        }

        private void OnDisable()
        {
            RenderPipelineManager.beginCameraRendering -= BeforeRender;
            RenderPipelineManager.endCameraRendering -= AfterRender;
        }

        private void OnDestroy()
        {
            if (texture != null)
                texture.Release();
            ReleaseFullMap();
        }

        // the island's mist is fog: none on the map
        private void BeforeRender(ScriptableRenderContext context, Camera cam)
        {
            if (cam != mapCamera)
                return;
            savedFog = RenderSettings.fog;
            RenderSettings.fog = false;
        }

        private void AfterRender(ScriptableRenderContext context, Camera cam)
        {
            if (cam == mapCamera)
                RenderSettings.fog = savedFog;
        }

        // ------------------------------------------------------------------ per frame

        private void LateUpdate()
        {
            if (frame == null)
                return;
            Transform player = PlayerLocator.Player;
            Camera main = Camera.main;
            bool show = player != null && main != null;
            if (show && fullOpen)
            {
                if (frame.gameObject.activeSelf)
                    frame.gameObject.SetActive(false);
                DrawFullMap(player);
                return;
            }
            if (frame.gameObject.activeSelf != show)
                frame.gameObject.SetActive(show);
            if (mapCamera != null)
                mapCamera.enabled = show;
            if (!show)
                return;

            float camYaw = main.transform.eulerAngles.y;
            Vector3 centre = player.position;
            mapCamera.transform.SetPositionAndRotation(centre + Vector3.up * cameraHeight, Quaternion.Euler(90f, camYaw, 0f));
            arrow.localRotation = Quaternion.Euler(0f, 0f, -(player.eulerAngles.y - camYaw));
            Vector3 north = Quaternion.Euler(0f, -camYaw, 0f) * Vector3.forward;
            northLabel.anchoredPosition = new Vector2(north.x, north.z) * (radiusPx + 6f);

            ScanNow();
            mini.centre = centre;
            mini.toMap = Quaternion.Euler(0f, -camYaw, 0f);
            mini.pxPerMetre = radiusPx / range;
            DrawMarkers(mini, centre);
        }

        private void ScanNow()
        {
            if (Time.unscaledTime < nextScan)
                return;
            nextScan = Time.unscaledTime + 0.5f;
            Scan();
        }

        /// <summary>Everything on the map, then hides the markers left over from the last frame.</summary>
        private void DrawMarkers(View v, Vector3 playerPos)
        {
            v.used = 0;
            foreach (ClimbSpot l in ladders)
                if (l != null && l.isActiveAndEnabled)
                {
                    Marker(v, l.Bottom, square, LadderColor, 7f, false);
                    Marker(v, l.Top, square, LadderColor, 7f, false);
                }
            foreach (var (camp, campIsland) in camps)
                if (camp != null && !camp.FirstGroupCleared)
                    Marker(v, camp.transform.position, hoop, CampColor, 17f, false);
            foreach (var (brain, health) in enemies)
                if (brain != null && brain.isActiveAndEnabled && (health == null || !health.IsDead))
                    Marker(v, brain.transform.position, disc, Mob, 9f, false);
            foreach (var (fragment, hidden) in fragments)
                if (fragment != null && fragment.isActiveAndEnabled
                    && (!hidden || Flat(fragment.transform.position - playerPos).magnitude < 18f))
                    Marker(v, fragment.transform.position, square, FragmentColor, 11f, false);
            foreach (RaftTravel r in rafts)
                if (r != null && r.Shown && !r.Aboard)
                    Marker(v, r.RaftPosition, disc, RaftColor, 13f, false);

            Goal(v, IslandController.PlayerIsland, playerPos);
            for (int i = v.used; i < v.pool.Count; i++)
                if (v.pool[i].enabled)
                    v.pool[i].enabled = false;
        }

        /// <summary>The one thing to head for right now, pinned to the edge when out of view.</summary>
        private void Goal(View v, IslandController island, Vector3 playerPos)
        {
            float pulse = 1f + Mathf.Sin(Time.unscaledTime * 4f) * 0.12f;

            if (RaftTravel.PlayerAboard)
            {
                foreach (RaftTravel r in rafts)
                    if (r != null && r.Aboard)
                        GoalMarker(v, r.SailingTo, playerPos, diamond, LandingColor, 20f * pulse);
                return;
            }
            if (island == null)
                return;

            if (island.State == IslandController.IslandState.Unsolved)
            {
                Checkpoint card = island.Card;
                if (card != null && island.CardRevealed)
                {
                    GoalMarker(v, card.transform.position, playerPos, diamond, CardColor, 22f * pulse);
                    return;
                }
                // fragments missing: the nearest camp that still guards one
                Vector3? nearest = null;
                float best = float.MaxValue;
                foreach (var (camp, campIsland) in camps)
                {
                    if (camp == null || camp.FirstGroupCleared || campIsland != island)
                        continue;
                    float d = Flat(camp.transform.position - playerPos).sqrMagnitude;
                    if (d < best)
                    {
                        best = d;
                        nearest = camp.transform.position;
                    }
                }
                if (nearest != null)
                    GoalMarker(v, nearest.Value, playerPos, hoop, CampColor, 20f * pulse);
                return;
            }
            if (island.State == IslandController.IslandState.RuleSolved && island.Guardian != null)
            {
                GoalMarker(v, island.Guardian.transform.position, playerPos, diamond, BossColor, 24f * pulse);
                return;
            }
            if (island.State == IslandController.IslandState.Cleared && island.Raft != null && island.Raft.Shown)
                GoalMarker(v, island.Raft.RaftPosition, playerPos, diamond, RaftColor, 20f * pulse);
        }

        private void GoalMarker(View v, Vector3 world, Vector3 playerPos, Sprite sprite, Color color, float size)
        {
            Vector2 at = Marker(v, world, sprite, color, size, true);
            float dy = world.y - playerPos.y;
            if (Mathf.Abs(dy) > 6f)
            {
                // far above (or below): a small arrow on that side of the marker
                Image c = Take(v);
                c.sprite = chevron;
                c.color = color;
                c.rectTransform.sizeDelta = new Vector2(12f, 12f);
                c.rectTransform.anchoredPosition = at + new Vector2(0f, dy > 0f ? size * 0.5f + 8f : -size * 0.5f - 8f);
                c.rectTransform.localRotation = Quaternion.Euler(0f, 0f, dy > 0f ? 0f : 180f);
            }
        }

        /// <summary>Puts a marker on the map; returns where it went. Out of view: hidden, or pinned to the edge.</summary>
        private Vector2 Marker(View v, Vector3 world, Sprite sprite, Color color, float size, bool pinToEdge)
        {
            Vector2 p = ToMap(v, world);
            float margin = size * 0.5f + 3f;
            if (v.round)
            {
                float edge = v.radius - margin;
                if (p.magnitude > edge)
                {
                    if (!pinToEdge)
                        return p;
                    p = p.normalized * edge;
                }
            }
            else
            {
                Vector2 lim = v.half - new Vector2(margin, margin);
                if (Mathf.Abs(p.x) > lim.x || Mathf.Abs(p.y) > lim.y)
                {
                    if (!pinToEdge)
                        return p;
                    float k = Mathf.Min(Mathf.Abs(p.x) > 0.01f ? lim.x / Mathf.Abs(p.x) : float.MaxValue,
                                        Mathf.Abs(p.y) > 0.01f ? lim.y / Mathf.Abs(p.y) : float.MaxValue);
                    p *= Mathf.Min(1f, k);
                }
            }
            Image img = Take(v);
            img.sprite = sprite;
            img.color = color;
            img.rectTransform.sizeDelta = new Vector2(size, size);
            img.rectTransform.anchoredPosition = p;
            img.rectTransform.localRotation = Quaternion.identity;
            return p;
        }

        private static Vector2 ToMap(View v, Vector3 world)
        {
            Vector3 local = v.toMap * (world - v.centre);
            return new Vector2(local.x, local.z) * v.pxPerMetre;
        }

        private static Image Take(View v)
        {
            if (v.used == v.pool.Count)
            {
                RectTransform rt = UIFactory.Rect("Marker", v.parent, new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), Vector2.zero, new Vector2(10f, 10f));
                v.pool.Add(AddImage(rt, disc, Color.white));
            }
            Image img = v.pool[v.used++];
            img.enabled = true;
            return img;
        }

        private void Scan()
        {
            enemies.Clear();
            foreach (EnemyBrain b in FindObjectsByType<EnemyBrain>(FindObjectsSortMode.None))
                enemies.Add((b, b.GetComponent<Health>()));
            camps.Clear();
            foreach (MobCamp c in FindObjectsByType<MobCamp>(FindObjectsSortMode.None))
                camps.Add((c, c.GetComponentInParent<IslandController>()));
            fragments.Clear();
            foreach (MapFragment f in FindObjectsByType<MapFragment>(FindObjectsSortMode.None))
                fragments.Add((f, f.transform.parent != null && f.transform.parent.name.Contains("HiddenFragment")));
            ladders.Clear();
            ladders.AddRange(FindObjectsByType<ClimbSpot>(FindObjectsSortMode.None));
            rafts.Clear();
            rafts.AddRange(FindObjectsByType<RaftTravel>(FindObjectsSortMode.None));
        }

        private static Vector3 Flat(Vector3 v) => new Vector3(v.x, 0f, v.z);

        // ------------------------------------------------------------------ sprites

        private static void MakeSprites()
        {
            if (disc != null)
                return;
            disc = Shape(64, (x, y) => Edge(1f - Mathf.Sqrt(x * x + y * y), 64));
            ring = Shape(128, (x, y) =>
            {
                float r = Mathf.Sqrt(x * x + y * y);
                return Mathf.Min(Edge(1f - r, 128), Edge(r - 0.9f, 128));
            });
            hoop = Shape(64, (x, y) =>
            {
                float r = Mathf.Sqrt(x * x + y * y);
                return Mathf.Min(Edge(1f - r, 64), Edge(r - 0.62f, 64));
            });
            diamond = Shape(64, (x, y) => Edge(1f - (Mathf.Abs(x) + Mathf.Abs(y)), 64));
            square = Shape(32, (x, y) => Edge(0.8f - Mathf.Max(Mathf.Abs(x), Mathf.Abs(y)), 32));
            arrowSprite = Polygon(64, new[] { new Vector2(0f, 0.95f), new Vector2(0.72f, -0.8f), new Vector2(0f, -0.38f), new Vector2(-0.72f, -0.8f) });
            // iron stud: lit from the top left, dark outline
            stud = Painted(32, (x, y) =>
            {
                float r = Mathf.Sqrt(x * x + y * y);
                float light = Mathf.Clamp01(1f - Mathf.Sqrt((x + 0.35f) * (x + 0.35f) + (y - 0.35f) * (y - 0.35f)) * 0.9f);
                float g = r > 0.78f ? 0.16f : Mathf.Lerp(0.30f, 0.86f, light);
                return new Color(g, g, g * 1.02f, Edge(1f - r, 32));
            });
            // north badge: a small stone disc with a lighter bevelled edge
            badge = Painted(64, (x, y) =>
            {
                float r = Mathf.Sqrt(x * x + y * y);
                float g = r > 0.84f ? Mathf.Lerp(0.62f, 0.40f, (r - 0.84f) / 0.16f) : 0.25f + 0.05f * (y - x) * 0.5f;
                if (r > 0.80f && r <= 0.84f)
                    g = 0.14f;
                return new Color(g, g, g * 1.03f, Edge(1f - r, 64));
            });
            chevron = Polygon(32, new[] { new Vector2(0f, 0.8f), new Vector2(0.85f, -0.5f), new Vector2(-0.85f, -0.5f) });
        }

        private static float Edge(float signedDistance, int size) => Mathf.Clamp01(0.5f + signedDistance * size * 0.5f);

        /// <summary>
        /// The frame: a band of grey stone from <paramref name="inner"/> to the outer edge, raised
        /// in the middle (bevel), lit from the top left, dark seams on both sides and a little grain.
        /// </summary>
        private static void MakeStoneRing(float inner)
        {
            if (stoneRing != null && Mathf.Abs(stoneRingInner - inner) < 0.001f)
                return;
            stoneRingInner = inner;
            const int size = 512;
            stoneRing = Painted(size, (x, y) =>
            {
                float r = Mathf.Sqrt(x * x + y * y);
                float alpha = Mathf.Min(Edge(1f - r, size), Edge(r - inner, size));
                if (alpha <= 0f)
                    return Color.clear;
                float t = Mathf.Clamp01((r - inner) / (1f - inner));
                float bevel = Mathf.Sin(t * Mathf.PI);
                float light = r > 0.001f ? (-x * 0.55f + y * 0.83f) / r : 0f;
                // raised stone, lit from the top left
                float g = 0.36f + 0.24f * bevel + 0.12f * light * (t < 0.5f ? 1f : -0.6f);
                // grain: two octaves of hashed noise, by angle and radius
                float angle = Mathf.Atan2(y, x);
                g += (Noise(angle * 40f, t * 6f) - 0.5f) * 0.10f + (Noise(angle * 140f, t * 20f) - 0.5f) * 0.05f;
                // dark seams at both edges, and a thin groove in the middle of the band
                if (t < 0.07f || t > 0.93f)
                    g *= 0.45f;
                else if (Mathf.Abs(t - 0.5f) < 0.025f)
                    g *= 0.78f;
                g = Mathf.Clamp01(g);
                return new Color(g, g * 0.99f, g * 1.02f, alpha);
            });
        }

        private static float Noise(float x, float y)
        {
            int xi = Mathf.FloorToInt(x), yi = Mathf.FloorToInt(y);
            float fx = x - xi, fy = y - yi;
            float a = Hash(xi, yi), b = Hash(xi + 1, yi), c = Hash(xi, yi + 1), d = Hash(xi + 1, yi + 1);
            fx = fx * fx * (3f - 2f * fx);
            fy = fy * fy * (3f - 2f * fy);
            return Mathf.Lerp(Mathf.Lerp(a, b, fx), Mathf.Lerp(c, d, fx), fy);
        }

        private static float Hash(int x, int y)
        {
            unchecked
            {
                uint h = (uint)(x * 374761393 + y * 668265263);
                h = (h ^ (h >> 13)) * 1274126177u;
                return (h ^ (h >> 16)) / (float)uint.MaxValue;
            }
        }

        /// <summary>A sprite whose colour and transparency come from <paramref name="paint"/> (points from -1 to 1).</summary>
        private static Sprite Painted(int size, System.Func<float, float, Color> paint)
        {
            var tex = new Texture2D(size, size, TextureFormat.RGBA32, false) { filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Clamp };
            var px = new Color32[size * size];
            for (int j = 0; j < size; j++)
                for (int i = 0; i < size; i++)
                {
                    float x = (i + 0.5f) / size * 2f - 1f, y = (j + 0.5f) / size * 2f - 1f;
                    px[j * size + i] = paint(x, y);
                }
            tex.SetPixels32(px);
            tex.Apply();
            return Sprite.Create(tex, new Rect(0, 0, size, size), new Vector2(0.5f, 0.5f), 100f);
        }

        private static Sprite Shape(int size, System.Func<float, float, float> alpha)
        {
            var tex = new Texture2D(size, size, TextureFormat.RGBA32, false) { filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Clamp };
            var px = new Color32[size * size];
            for (int j = 0; j < size; j++)
                for (int i = 0; i < size; i++)
                {
                    float x = (i + 0.5f) / size * 2f - 1f, y = (j + 0.5f) / size * 2f - 1f;
                    px[j * size + i] = new Color32(255, 255, 255, (byte)(Mathf.Clamp01(alpha(x, y)) * 255f));
                }
            tex.SetPixels32(px);
            tex.Apply();
            return Sprite.Create(tex, new Rect(0, 0, size, size), new Vector2(0.5f, 0.5f), 100f);
        }

        /// <summary>A filled polygon (points from -1 to 1), smoothed by sampling 4x4 per pixel.</summary>
        private static Sprite Polygon(int size, Vector2[] pts)
        {
            return Shape(size, (x, y) =>
            {
                float step = 2f / size, hits = 0f;
                for (int a = 0; a < 4; a++)
                    for (int b = 0; b < 4; b++)
                        if (Inside(new Vector2(x + (a - 1.5f) * step / 4f, y + (b - 1.5f) * step / 4f), pts))
                            hits++;
                return hits / 16f;
            });
        }

        private static bool Inside(Vector2 p, Vector2[] poly)
        {
            bool inside = false;
            for (int i = 0, j = poly.Length - 1; i < poly.Length; j = i++)
                if ((poly[i].y > p.y) != (poly[j].y > p.y)
                    && p.x < (poly[j].x - poly[i].x) * (p.y - poly[i].y) / (poly[j].y - poly[i].y) + poly[i].x)
                    inside = !inside;
            return inside;
        }
    }
}
