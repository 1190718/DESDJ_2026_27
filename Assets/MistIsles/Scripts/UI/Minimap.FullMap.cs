using System.Collections.Generic;
using MistIsles.Core;
using MistIsles.World;
using TMPro;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.UI;

namespace MistIsles.UI
{
    /// <summary>
    /// The full map, on M (D-pad up on a gamepad): the islands from above, north up, with the
    /// same markers as the minimap, the island names and a legend. Drag with the left mouse button
    /// to move it, the mouse wheel zooms in and out around the cursor (left stick and right stick
    /// on a gamepad). The game is paused while it is open; M, Esc or B (East) close it.
    /// It reuses the minimap's camera: while the full map is open the minimap is hidden and the
    /// camera renders into the full map's texture instead.
    /// </summary>
    public partial class Minimap
    {
        private static readonly Vector2 FullFrameSize = new Vector2(1600f, 900f);
        private const float FullBorder = 14f;
        private const float DefaultHalfHeight = 70f;
        private const float MinHalfHeight = 12f;
        private const float ZoomStep = 1.2f;
        private static readonly Color StoneLight = new Color(0.43f, 0.42f, 0.40f, 1f);
        private static readonly Color StoneSeam = new Color(0.12f, 0.12f, 0.13f, 1f);

        public static Minimap Instance { get; private set; }

        private Canvas fullCanvas;
        private RectTransform fullView, fullLabels, fullPlayer;
        private RawImage fullImage;
        private RenderTexture fullTexture;
        private readonly View full = new View { round = false };
        private readonly List<(IslandController island, RectTransform label)> islandLabels = new List<(IslandController, RectTransform)>();
        private bool fullOpen;
        private Vector3 fullCentre;
        private float fullHalfHeight = DefaultHalfHeight;
        private bool dragging;
        private Vector2 dragFrom;

        /// <summary>True while the full map is on screen.</summary>
        public bool FullMapOpen => fullOpen;

        private Vector2 FullViewSize => FullFrameSize - new Vector2(FullBorder, FullBorder) * 2f;

        // ------------------------------------------------------------------ building

        private void BuildFullMap()
        {
            Instance = this;
            fullCanvas = UIFactory.CreateCanvas("FullMap", 40, transform);
            Transform root = fullCanvas.transform;

            RectTransform dim = UIFactory.Stretch("Dim", root);
            AddImage(dim, UIFactory.WhiteSprite, new Color(0.01f, 0.03f, 0.05f, 0.72f));

            Vector2 centre = new Vector2(0.5f, 0.5f);
            RectTransform panel = UIFactory.Rect("Frame", root, centre, centre, Vector2.zero, FullFrameSize);
            UIFactory.AddPanel(panel, StoneLight);
            RectTransform seam = UIFactory.Rect("Seam", panel, centre, centre, Vector2.zero, FullViewSize + new Vector2(6f, 6f));
            UIFactory.AddPanel(seam, StoneSeam, false);

            fullView = UIFactory.Rect("View", panel, centre, centre, Vector2.zero, FullViewSize);
            fullView.gameObject.AddComponent<RectMask2D>();
            RectTransform mapRt = UIFactory.Stretch("Map", fullView);
            fullImage = mapRt.gameObject.AddComponent<RawImage>();
            fullImage.raycastTarget = false;
            fullImage.color = Color.white;

            fullLabels = UIFactory.Stretch("Islands", fullView);
            full.parent = UIFactory.Stretch("Markers", fullView);
            full.half = FullViewSize * 0.5f;

            fullPlayer = UIFactory.Rect("Player", fullView, centre, centre, Vector2.zero, new Vector2(30f, 30f));
            RectTransform shadow = UIFactory.Rect("Shadow", fullPlayer, centre, centre, new Vector2(0f, -1f), new Vector2(37f, 37f));
            AddImage(shadow, arrowSprite, new Color(0f, 0f, 0f, 0.6f));
            AddImage(UIFactory.Stretch("Fill", fullPlayer), arrowSprite, Color.white);

            // title badge on the top edge of the frame
            RectTransform title = UIFactory.Rect("Title", panel, new Vector2(0.5f, 1f), centre, new Vector2(0f, -2f), new Vector2(200f, 46f));
            UIFactory.AddPanel(title, StoneLight);
            RectTransform titleInner = UIFactory.Rect("Inner", title, centre, centre, Vector2.zero, new Vector2(188f, 34f));
            UIFactory.AddPanel(titleInner, new Color(0.22f, 0.22f, 0.23f, 1f));
            TextMeshProUGUI tt = UIFactory.Text("Text", titleInner, "MAP", 24, TextAlignmentOptions.Center, UIFactory.Parchment, FontStyles.Bold);
            tt.characterSpacing = 8f;

            BuildLegend();
            fullCanvas.gameObject.SetActive(false);
        }

        private void BuildLegend()
        {
            RectTransform bar = UIFactory.Rect("Legend", fullView, new Vector2(0.5f, 0f), new Vector2(0.5f, 0f), Vector2.zero, new Vector2(FullViewSize.x, 46f));
            AddImage(bar, UIFactory.WhiteSprite, new Color(0.02f, 0.04f, 0.06f, 0.62f));
            var entries = new (Sprite sprite, Color color, string text, float size)[]
            {
                (arrowSprite, Color.white, "You", 20f), (disc, Mob, "Creature", 12f), (hoop, CampColor, "Camp", 18f),
                (square, FragmentColor, "Map fragment", 14f), (square, LadderColor, "Ladder", 11f),
                (disc, RaftColor, "Raft", 15f), (diamond, CardColor, "Goal", 20f),
            };
            float x = 22f;
            foreach (var (sprite, color, text, size) in entries)
            {
                RectTransform icon = UIFactory.Rect("Icon", bar, new Vector2(0f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(x, 0f), new Vector2(size, size));
                AddImage(icon, sprite, color);
                RectTransform label = UIFactory.Rect(text, bar, new Vector2(0f, 0.5f), new Vector2(0f, 0.5f), new Vector2(x + 16f, 0f), new Vector2(200f, 40f));
                TextMeshProUGUI t = UIFactory.Text("Text", label, text, 20, TextAlignmentOptions.Left, UIFactory.Ink);
                t.textWrappingMode = TextWrappingModes.NoWrap;
                float w = t.GetPreferredValues(text).x;
                label.sizeDelta = new Vector2(w + 4f, 40f);
                x += 16f + w + 30f;
            }
            RectTransform hint = UIFactory.Rect("Hint", bar, new Vector2(1f, 0.5f), new Vector2(1f, 0.5f), new Vector2(-22f, 0f), new Vector2(560f, 40f));
            TextMeshProUGUI h = UIFactory.Text("Text", hint, "Drag to move    Wheel to zoom    M to close", 20, TextAlignmentOptions.Right, UIFactory.InkQuiet);
            h.textWrappingMode = TextWrappingModes.NoWrap;
        }

        // ------------------------------------------------------------------ open / close

        private void Update()
        {
            if (fullCanvas == null)
                return;
            Keyboard kb = Keyboard.current;
            Gamepad pad = Gamepad.current;
            bool toggle = (kb != null && kb.mKey.wasPressedThisFrame) || (pad != null && pad.dpad.up.wasPressedThisFrame);
            bool back = pad != null && pad.buttonEast.wasPressedThisFrame;
            if (fullOpen && (toggle || back))
                CloseFullMap();
            else if (!fullOpen && toggle)
                OpenFullMap();
            if (fullOpen)
                FullMapInput(kb, pad);
        }

        private void OpenFullMap()
        {
            Transform player = PlayerLocator.Player;
            if (fullOpen || mapCamera == null || player == null || !PlayerLocator.IsAlive || GamePause.IsPaused || Camera.main == null)
                return;
            fullOpen = true;
            dragging = false;
            fullCentre = player.position;
            fullHalfHeight = DefaultHalfHeight;
            fullCanvas.gameObject.SetActive(true);
            EnsureFullTexture();
            mapCamera.targetTexture = fullTexture;
            mapCamera.ResetAspect();
            GamePause.Push(GamePause.Map);
        }

        /// <summary>Closes the full map (M again, Esc through the pause menu, or B on a gamepad).</summary>
        public void CloseFullMap()
        {
            if (!fullOpen)
                return;
            fullOpen = false;
            dragging = false;
            fullCanvas.gameObject.SetActive(false);
            if (mapCamera != null)
            {
                mapCamera.targetTexture = texture;
                mapCamera.orthographicSize = range;
                mapCamera.ResetAspect();
            }
            GamePause.Pop(GamePause.Map);
        }

        /// <summary>A texture as sharp as the map is on this screen.</summary>
        private void EnsureFullTexture()
        {
            float scale = Mathf.Max(0.5f, fullCanvas.scaleFactor);
            int w = Mathf.Clamp(Mathf.RoundToInt(FullViewSize.x * scale), 256, 2560);
            int h = Mathf.Clamp(Mathf.RoundToInt(FullViewSize.y * scale), 144, 1440);
            if (fullTexture != null && fullTexture.width == w && fullTexture.height == h)
                return;
            if (fullTexture != null)
                fullTexture.Release();
            fullTexture = new RenderTexture(w, h, 16, RenderTextureFormat.ARGB32) { name = "MistIsles_FullMap", antiAliasing = 2 };
            fullImage.texture = fullTexture;
        }

        // ------------------------------------------------------------------ input

        private void FullMapInput(Keyboard kb, Gamepad pad)
        {
            float pxPerMetre = full.half.y / fullHalfHeight;
            Mouse mouse = Mouse.current;
            if (mouse != null)
            {
                Vector2 screen = mouse.position.ReadValue();
                bool inside = RectTransformUtility.RectangleContainsScreenPoint(fullView, screen, null);
                RectTransformUtility.ScreenPointToLocalPointInRectangle(fullView, screen, null, out Vector2 local);
                if (mouse.leftButton.wasPressedThisFrame && inside)
                {
                    dragging = true;
                    dragFrom = local;
                }
                if (!mouse.leftButton.isPressed)
                    dragging = false;
                if (dragging)
                {
                    Vector2 d = local - dragFrom;
                    fullCentre -= new Vector3(d.x, 0f, d.y) / pxPerMetre;
                    dragFrom = local;
                }
                float scroll = mouse.scroll.ReadValue().y;
                if (inside && Mathf.Abs(scroll) > 0.01f)
                    ZoomAround(local, scroll > 0f ? 1f / ZoomStep : ZoomStep);
            }
            if (kb != null)
            {
                if (kb.equalsKey.wasPressedThisFrame || kb.numpadPlusKey.wasPressedThisFrame)
                    ZoomAround(Vector2.zero, 1f / ZoomStep);
                if (kb.minusKey.wasPressedThisFrame || kb.numpadMinusKey.wasPressedThisFrame)
                    ZoomAround(Vector2.zero, ZoomStep);
            }
            if (pad != null)
            {
                Vector2 move = pad.leftStick.ReadValue();
                if (move.sqrMagnitude > 0.02f)
                    fullCentre += new Vector3(move.x, 0f, move.y) * (fullHalfHeight * 1.4f * Time.unscaledDeltaTime);
                float zoom = pad.rightStick.ReadValue().y;
                if (Mathf.Abs(zoom) > 0.2f)
                    fullHalfHeight = Mathf.Clamp(fullHalfHeight * Mathf.Pow(0.35f, zoom * Time.unscaledDeltaTime), MinHalfHeight, MaxHalfHeight());
            }
            ClampCentre();
        }

        /// <summary>Zooms keeping the world point under <paramref name="local"/> (map pixels from the centre) in place.</summary>
        private void ZoomAround(Vector2 local, float factor)
        {
            float before = full.half.y / fullHalfHeight;
            Vector3 under = fullCentre + new Vector3(local.x, 0f, local.y) / before;
            fullHalfHeight = Mathf.Clamp(fullHalfHeight * factor, MinHalfHeight, MaxHalfHeight());
            float after = full.half.y / fullHalfHeight;
            fullCentre = under - new Vector3(local.x, 0f, local.y) / after;
        }

        private static Bounds WorldBounds()
        {
            IReadOnlyList<IslandController> islands = IslandController.Islands;
            if (islands == null || islands.Count == 0)
                return new Bounds(Vector3.zero, Vector3.one * 400f);
            Bounds b = islands[0].Area;
            for (int i = 1; i < islands.Count; i++)
                if (islands[i] != null)
                    b.Encapsulate(islands[i].Area);
            return b;
        }

        private static float MaxHalfHeight()
        {
            Bounds b = WorldBounds();
            return Mathf.Max(80f, Mathf.Max(b.extents.x * 0.6f, b.extents.z) * 1.15f);
        }

        private void ClampCentre()
        {
            Bounds b = WorldBounds();
            b.Expand(60f);
            fullCentre.x = Mathf.Clamp(fullCentre.x, b.min.x, b.max.x);
            fullCentre.z = Mathf.Clamp(fullCentre.z, b.min.z, b.max.z);
        }

        // ------------------------------------------------------------------ drawing

        private void DrawFullMap(Transform player)
        {
            if (mapCamera == null)
                return;
            mapCamera.enabled = true;
            mapCamera.orthographicSize = fullHalfHeight;
            float height = Mathf.Max(player.position.y, 0f) + cameraHeight;
            mapCamera.transform.SetPositionAndRotation(new Vector3(fullCentre.x, height, fullCentre.z), Quaternion.Euler(90f, 0f, 0f));

            ScanNow();
            full.centre = fullCentre;
            full.toMap = Quaternion.identity;
            full.pxPerMetre = full.half.y / fullHalfHeight;
            DrawMarkers(full, player.position);

            Vector2 p = ToMap(full, player.position);
            bool visible = Mathf.Abs(p.x) <= full.half.x && Mathf.Abs(p.y) <= full.half.y;
            if (fullPlayer.gameObject.activeSelf != visible)
                fullPlayer.gameObject.SetActive(visible);
            fullPlayer.anchoredPosition = p;
            fullPlayer.localRotation = Quaternion.Euler(0f, 0f, -player.eulerAngles.y);

            DrawIslandNames();
        }

        /// <summary>Each island's name over its north side.</summary>
        private void DrawIslandNames()
        {
            IReadOnlyList<IslandController> islands = IslandController.Islands;
            if (islands == null)
                return;
            foreach (IslandController island in islands)
            {
                if (island == null || islandLabels.Exists(l => l.island == island))
                    continue;
                RectTransform rt = UIFactory.Rect("Island", fullLabels, new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), Vector2.zero, new Vector2(420f, 44f));
                TextMeshProUGUI t = UIFactory.Text("Text", rt, island.IslandName, 30, TextAlignmentOptions.Center, UIFactory.Parchment, FontStyles.Bold);
                t.textWrappingMode = TextWrappingModes.NoWrap;
                t.outlineWidth = 0.22f;
                t.outlineColor = new Color32(24, 20, 16, 255);
                islandLabels.Add((island, rt));
            }
            foreach (var (island, label) in islandLabels)
            {
                if (label == null)
                    continue;
                bool show = island != null && island.isActiveAndEnabled;
                if (show)
                {
                    Bounds a = island.Area;
                    Vector2 at = ToMap(full, a.center + Vector3.forward * a.extents.z * 0.8f);
                    show = Mathf.Abs(at.x) < full.half.x + 150f && Mathf.Abs(at.y) < full.half.y + 30f;
                    label.anchoredPosition = at;
                }
                if (label.gameObject.activeSelf != show)
                    label.gameObject.SetActive(show);
            }
        }

        private void ReleaseFullMap()
        {
            if (fullOpen)
                GamePause.Pop(GamePause.Map);
            fullOpen = false;
            if (fullTexture != null)
                fullTexture.Release();
            if (Instance == this)
                Instance = null;
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetInstance() => Instance = null;
    }
}
