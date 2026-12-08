using System.Collections;
using System.Collections.Generic;
using MistIsles.Core;
using MistIsles.Player;
using MistIsles.UI;
using StarterAssets;
using UnityEngine;
using UnityEngine.AI;
using UnityEngine.InputSystem;

namespace MistIsles.World
{
    /// <summary>
    /// A raft the player boards and steers across the sea.
    ///
    /// Hidden until the island is cleared; then it surfaces where it was placed in the scene.
    ///   Docked  ── E near it ──▶  Aboard  ── E near any shore ──▶  Docked (where you left it)
    ///
    /// Steering works like walking: the raft goes where the camera looks. Hold W to sail in the
    /// camera's direction (A / D / S steer the same way relative to the camera, a gamepad stick too).
    /// The raft turns its bow towards that direction and speeds up as it lines up, so it never slides
    /// sideways. Input is read from the Starter Assets inputs and, as a fallback, straight from the
    /// keyboard / gamepad, so the raft always responds even if the character's input component is
    /// busy or missing. The objective line tells where the destination is (distance and direction).
    ///
    /// What stops it: only something solid that sticks out of the water in the space the raft and
    /// the player occupy (from <see cref="clearance"/> above the water up to <see cref="headroom"/>).
    /// Flat rocks and sand just under or at the water line do not count, and tree tops overhanging
    /// the sea do not either. The island coasts around Still Shore have wide rock slabs right at
    /// the water line: the earlier versions treated them as land and the raft could only crawl
    /// along the coast. When the way ahead is blocked the raft slides along the obstacle instead of
    /// stopping dead, and it can always turn or back away.
    ///
    /// The player stands on the open part of the deck (found from the model's shape, not inside the
    /// hut): the character controller keeps running (so the camera can still be rotated), and after
    /// it has moved each frame the player is put back on the deck (execution order 200, before the
    /// camera's LateUpdate). Walking/jump animation is cancelled, so the character just stands.
    /// Stepping ashore is only offered onto walkable ground (an island's NavMesh) above the water
    /// from which the island's start point can be reached on foot (or by its ladders), so the
    /// player is never put on a ledge cut off by cliffs.
    ///
    /// The raft starts exactly where it was placed in the scene. Only if that spot is not open
    /// water does it move itself out to sea, towards its destination.
    /// </summary>
    [DefaultExecutionOrder(200)]
    public class RaftTravel : MonoBehaviour
    {
        private const int WaterLayer = 4;

        [SerializeField] private Transform destination;
        [SerializeField] private string destinationName = "Whispering Pines";
        [SerializeField] private string homeName = "Still Shore";
        [SerializeField] private GameObject visual;
        [SerializeField] private float interactRadius = 4.5f;

        [Header("Sailing")]
        [SerializeField] private float maxSpeed = 7f;
        [Tooltip("Rowing backwards is slower.")]
        [SerializeField, Range(0f, 1f)] private float reverseFactor = 0.4f;
        [SerializeField] private float acceleration = 4f;
        [SerializeField] private float turnSpeed = 70f;
        [Tooltip("Anything lower than this above the water (flat rocks, sand bars) does not stop the raft.")]
        [SerializeField] private float clearance = 0.45f;
        [Tooltip("Height above the water the raft and player need free. Higher things (tree tops) are ignored.")]
        [SerializeField] private float headroom = 2.6f;
        [Tooltip("Height of the deck above the water, where the player stands. Negative = measured from the model.")]
        [SerializeField] private float deckHeight = -1f;
        [Tooltip("Lay the model flat automatically if it is imported standing on its side.")]
        [SerializeField] private bool autoLevelModel = false;
        [Tooltip("How far around the raft to look for land to step onto.")]
        [SerializeField] private float shoreReach = 5f;
        [Tooltip("Write to the Console what stops the raft (once every 2 s while blocked).")]
        [SerializeField] private bool logBlockers = true;
        [Tooltip("Editor only: show the raft's speed, input and what blocks it at the top of the Game view while aboard.")]
        [SerializeField] private bool debugOverlay = true;

        private static readonly int SpeedId = Animator.StringToHash("Speed");
        private static readonly int JumpId = Animator.StringToHash("Jump");
        private static readonly int GroundedId = Animator.StringToHash("Grounded");
        private static readonly int FreeFallId = Animator.StringToHash("FreeFall");

        /// <summary>True while the player is on a raft (combat and ledge climbing are off).</summary>
        public static bool PlayerAboard { get; private set; }

        private InputAction interact;
        private bool shown;
        private bool aboard;
        private string prompt;
        private float speed;
        private float turnRate;
        private float waterY;
        private bool atFarShore;
        private Vector3? shoreSpot;

        private Transform player;
        private CharacterController playerController;
        private ThirdPersonController tpc;
        private StarterAssetsInputs inputs;
        private Animator playerAnimator;

        // The model is parented under a pivot created at runtime: the pivot moves, turns and bobs
        // on the water, the model keeps its own (import) rotation underneath it.
        private Transform pivot;
        private float yaw;
        private float halfLength = 1.8f, halfWidth = 1.2f, deck = 0.3f;
        // where the player stands, in the pivot's frame (x/z ignore the bobbing tilt)
        private Vector3 standLocal;
        private Coroutine floating;
        private Vector3 floatTarget;
        private Collider lastBlocker;
        private float nextBlockLog;
        private readonly Collider[] overlap = new Collider[16];
        // what the last frame of sailing did, for the trace: 0 idle, 1 straight, 2 slid, 3 blocked
        private int lastMove;
        private float blockedTime;
        private float nextShoreCheck;
        // Unity objects with a native side (NavMeshPath) cannot be created in a field initializer:
        // it throws while the component is built and leaves the fields after it unset. Made on first use.
        private NavMeshPath shorePath;
        private Vector2 lastInput;
#if UNITY_EDITOR
        private System.Text.StringBuilder trace = new System.Text.StringBuilder();
        private float nextTraceFlush;
#endif

        public bool AtFarShore => atFarShore;
        /// <summary>Where the raft is sailing for right now: the landing, or back home.</summary>
        public Vector3 SailingTo => atFarShore || destination == null ? transform.position : destination.position;
        public bool Aboard => aboard;
        public bool Shown => shown;
        public string DestinationName => destinationName;
        /// <summary>Where the raft floats (for the dev teleport).</summary>
        public Vector3 RaftPosition => pivot != null ? pivot.position : transform.position;
        public float WaterLevel => waterY;

        public void Configure(Transform target, string targetName, GameObject raftVisual, string originName = "Still Shore", float speed = 9f)
        {
            maxSpeed = speed;
            destination = target;
            destinationName = targetName;
            homeName = originName;
            visual = raftVisual;
        }

        private void Awake()
        {
            interact = new InputAction("MistIslesInteract", InputActionType.Button);
            interact.AddBinding("<Keyboard>/e");
            interact.AddBinding("<Gamepad>/buttonNorth");

            if (visual != null)
            {
                GameObject ocean = GameObject.Find("Ocean");
                waterY = ocean != null ? ocean.transform.position.y : visual.transform.position.y - 0.15f;
                SetUpPivot();

                // Keep the spot it was placed on. Only if that is not open water, move it out to sea.
                if (!FootprintClear(pivot.position, yaw))
                {
                    Vector3 toSea = destination != null ? destination.position - pivot.position : pivot.forward;
                    if (FindWaterSpot(pivot.position, toSea, out Vector3 spot) || FindWaterSpot(pivot.position, -toSea, out spot))
                    {
                        Debug.Log($"[Mist Isles] {name}: the raft was placed on rock or land; moved it {Flat(spot - pivot.position).magnitude:0.0} m out to open water.");
                        pivot.position = spot;
                    }
                }
            }
            Hide();
        }

        private void OnEnable() => interact.Enable();
        private void OnDisable()
        {
            interact.Disable();
            if (aboard)
                PlayerAboard = false;
#if UNITY_EDITOR
            FlushTrace();
#endif
        }
        private void OnDestroy() => interact.Dispose();

        // ------------------------------------------------------------------ set-up

        /// <summary>
        /// Creates the pivot on the water under the model, facing the way the model points, puts
        /// the model under it (keeping exactly where it was placed), and measures it: length,
        /// width and the open deck spot where the player stands.
        /// </summary>
        private void SetUpPivot()
        {
            Vector3 fwd = visual.transform.forward;
            fwd.y = 0f;
            if (fwd.sqrMagnitude < 0.01f)
                fwd = transform.forward;
            yaw = Quaternion.LookRotation(fwd.normalized).eulerAngles.y;

            pivot = new GameObject("MistIsles_RaftPivot").transform;
            pivot.SetParent(transform, true);
            pivot.SetPositionAndRotation(new Vector3(visual.transform.position.x, waterY + 0.1f, visual.transform.position.z), Quaternion.Euler(0f, yaw, 0f));
            visual.transform.SetParent(pivot, true);

            if (autoLevelModel)
                LevelModel();

            // centre the model on the pivot, bottom slightly under the water line
            Bounds b = ModelBounds();
            Vector3 offset = pivot.position - new Vector3(b.center.x, b.min.y + 0.12f, b.center.z);
            visual.transform.position += offset;

            // size in the pivot's own frame (the model can be turned under it)
            Bounds local = LocalBounds();
            halfLength = Mathf.Clamp(local.extents.z, 0.8f, 4f);
            halfWidth = Mathf.Clamp(local.extents.x, 0.6f, 3f);

            // the model's own colliders would block the player standing on the deck
            foreach (Collider c in visual.GetComponentsInChildren<Collider>(true))
                c.enabled = false;
            standLocal = FindDeckSpot(ModelBounds());
            deck = deckHeight >= 0f ? deckHeight : standLocal.y;
        }

        private void LevelModel()
        {
            Quaternion original = visual.transform.localRotation;
            Quaternion best = original;
            float bestHeight = ModelBounds().size.y;
            float originalHeight = bestHeight;
            foreach (Vector3 e in new[] { new Vector3(-90f, 0f, 0f), new Vector3(90f, 0f, 0f), new Vector3(0f, 0f, 90f), new Vector3(0f, 0f, -90f) })
            {
                visual.transform.localRotation = Quaternion.Euler(e) * original;
                float h = ModelBounds().size.y;
                if (h < bestHeight)
                {
                    bestHeight = h;
                    best = visual.transform.localRotation;
                }
            }
            visual.transform.localRotation = bestHeight < originalHeight * 0.7f ? best : original;
        }

        /// <summary>
        /// Looks down on the model on a grid and keeps the points whose first surface is low (the
        /// deck planks, not the hut roof). The player stands on the one with the most open deck
        /// around it. Falls back to the middle of the raft.
        /// </summary>
        private Vector3 FindDeckSpot(Bounds b)
        {
            var temp = new List<MeshCollider>();
            foreach (MeshFilter mf in visual.GetComponentsInChildren<MeshFilter>(true))
            {
                if (mf.sharedMesh == null || mf.name.Contains("LOD1") || mf.name.Contains("LOD2") || mf.name.Contains("LOD3"))
                    continue;
                MeshCollider mc = mf.gameObject.AddComponent<MeshCollider>();
                mc.sharedMesh = mf.sharedMesh;
                temp.Add(mc);
            }
            Physics.SyncTransforms();

            const float step = 0.3f;
            float top = b.max.y + 1f;
            var deckPoints = new List<Vector3>();
            for (float x = b.min.x; x <= b.max.x; x += step)
                for (float z = b.min.z; z <= b.max.z; z += step)
                {
                    var ray = new Ray(new Vector3(x, top, z), Vector3.down);
                    float best = float.MaxValue;
                    Vector3 hitPoint = Vector3.zero;
                    foreach (MeshCollider mc in temp)
                        if (mc.Raycast(ray, out RaycastHit h, b.size.y + 2f) && h.distance < best)
                        {
                            best = h.distance;
                            hitPoint = h.point;
                        }
                    float rise = hitPoint.y - pivot.position.y;
                    if (best < float.MaxValue && rise > 0.05f && rise < 0.9f)
                        deckPoints.Add(hitPoint);
                }
            foreach (MeshCollider mc in temp)
            {
                mc.enabled = false;
                Destroy(mc);
            }

            if (deckPoints.Count == 0)
                return new Vector3(0f, Mathf.Clamp(b.max.y - pivot.position.y, 0.15f, 0.8f), 0f);
            Vector3 spot = deckPoints[0];
            float bestScore = float.MinValue;
            foreach (Vector3 p in deckPoints)
            {
                int around = 0;
                foreach (Vector3 q in deckPoints)
                    if (Mathf.Abs(q.x - p.x) <= step * 2.1f && Mathf.Abs(q.z - p.z) <= step * 2.1f)
                        around++;
                // prefer roomy spots, then the ones nearer the middle of the raft
                float score = around - Flat(p - pivot.position).magnitude * 0.5f;
                if (score > bestScore)
                {
                    bestScore = score;
                    spot = p;
                }
            }
            Vector3 l = pivot.InverseTransformPoint(spot);
            return new Vector3(l.x, spot.y - pivot.position.y + 0.02f, l.z);
        }

        private Bounds ModelBounds()
        {
            Renderer[] rs = visual.GetComponentsInChildren<Renderer>(true);
            if (rs.Length == 0)
                return new Bounds(visual.transform.position, Vector3.one);
            Bounds b = rs[0].bounds;
            foreach (Renderer r in rs)
                b.Encapsulate(r.bounds);
            return b;
        }

        /// <summary>The model's bounds in the pivot's frame, from its mesh corners.</summary>
        private Bounds LocalBounds()
        {
            bool any = false;
            var result = new Bounds(Vector3.zero, Vector3.zero);
            foreach (MeshFilter mf in visual.GetComponentsInChildren<MeshFilter>(true))
            {
                if (mf.sharedMesh == null)
                    continue;
                Bounds mb = mf.sharedMesh.bounds;
                for (int i = 0; i < 8; i++)
                {
                    Vector3 corner = mb.center + Vector3.Scale(mb.extents, new Vector3((i & 1) == 0 ? -1 : 1, (i & 2) == 0 ? -1 : 1, (i & 4) == 0 ? -1 : 1));
                    Vector3 p = pivot.InverseTransformPoint(mf.transform.TransformPoint(corner));
                    if (!any)
                    {
                        result = new Bounds(p, Vector3.zero);
                        any = true;
                    }
                    else
                        result.Encapsulate(p);
                }
            }
            return any ? result : new Bounds(Vector3.zero, new Vector3(2.4f, 1f, 3.6f));
        }

        public void Hide()
        {
            shown = false;
            if (visual != null)
                visual.SetActive(false);
        }

        public void Show()
        {
            if (shown)
                return;
            shown = true;
            if (visual != null)
                floating = StartCoroutine(FloatIn());
        }

        private IEnumerator FloatIn()
        {
            visual.SetActive(true);
            floatTarget = pivot.position;
            Vector3 start = floatTarget + Vector3.down * 1.5f;
            for (float t = 0f; t < 2.5f; t += Time.deltaTime)
            {
                pivot.position = Vector3.Lerp(start, floatTarget, Mathf.SmoothStep(0f, 1f, t / 2.5f));
                yield return null;
            }
            pivot.position = floatTarget;
            floating = null;
        }

        // ------------------------------------------------------------------ per frame

        private void Update()
        {
            if (!shown || visual == null || pivot == null)
                return;
            if (aboard)
                Sail();
            else
                Docked();
        }

        private void Docked()
        {
            Bob(0f);
            Transform p = PlayerLocator.Player;
            bool near = p != null && !GamePause.IsPaused && PlayerLocator.IsAlive && !ClimbSpot.PlayerClimbing
                        && Vector3.Distance(Flat(p.position), Flat(pivot.position)) <= interactRadius;
            SetPrompt(near ? "Press E to board the raft" : null);
            if (near && interact.WasPressedThisFrame())
                Board(p);
        }

        private void Board(Transform p)
        {
            // the object that moves the character, never a tagged model under it
            CharacterController root = p.GetComponentInParent<CharacterController>();
            if (root != null)
                p = root.transform;
            player = p;
            playerController = p.GetComponent<CharacterController>();
            tpc = p.GetComponent<ThirdPersonController>();
            inputs = p.GetComponent<StarterAssetsInputs>();
            playerAnimator = p.GetComponentInChildren<Animator>();
            if (floating != null)
            {
                // boarded while it was still surfacing: finish at once
                StopCoroutine(floating);
                floating = null;
                pivot.position = floatTarget;
            }
            aboard = true;
            PlayerAboard = true;
            speed = 0f;
            turnRate = 0f;
            AudioManager.Play(Sfx.RaftSplash, pivot.position);
            PlaceOnDeck();
            string to = atFarShore ? homeName : destinationName;
            GameHUD.Toast($"The raft goes where the camera looks: hold W to sail (A / D / S steer the same way). Sail to {to} and press E near its shore to step off.", GameHUD.Neutral, 7f);
            blockedTime = 0f;
#if UNITY_EDITOR
            if (trace == null)
                trace = new System.Text.StringBuilder();
            trace.Clear();
            trace.AppendLine($"# boarded {name} at {pivot.position} yaw {yaw:0.0} | maxSpeed {maxSpeed} accel {acceleration} turn {turnSpeed} " +
                             $"clearance {clearance} headroom {headroom} halfLength {halfLength:0.00} halfWidth {halfWidth:0.00} deck {deck:0.00} " +
                             $"stand {standLocal} water {waterY:0.00} timeScale {Time.timeScale} player {p.name} cc {(playerController != null)} inputs {(inputs != null)}");
            trace.AppendLine("t,frame,dt,x,z,yaw,moveX,moveY,speed,turnRate,move,blocker,shore,playerX,playerY,playerZ,camYaw,paused");
#endif
        }

        private void Sail()
        {
            if (player == null)
            {
                aboard = false;
                PlayerAboard = false;
                return;
            }
            if (GamePause.IsPaused)
            {
                PlaceOnDeck();
                return;
            }

            float dt = Time.deltaTime;
            Vector2 move = ReadMove();
            lastInput = move;

            // where the player wants to go: the input turned by the camera, like walking
            Vector3 wanted = CameraRelative(move);
            float amount = Mathf.Clamp01(wanted.magnitude);
            float targetSpeed = 0f;
            float turnSide = 0f;
            if (amount > 0.1f)
            {
                Vector3 dir = wanted / wanted.magnitude;
                float targetYaw = Mathf.Atan2(dir.x, dir.z) * Mathf.Rad2Deg;
                turnSide = Mathf.Sign(Mathf.DeltaAngle(yaw, targetYaw));
                float newYaw = Mathf.MoveTowardsAngle(yaw, targetYaw, Mathf.Max(turnSpeed, 90f) * dt);
                turnRate = Mathf.DeltaAngle(yaw, newYaw) / Mathf.Max(dt, 0.0001f);
                yaw = Mathf.Repeat(newYaw, 360f);
                // the bow turns towards the wanted direction; the raft speeds up as it lines up
                Vector3 bow = Quaternion.Euler(0f, yaw, 0f) * Vector3.forward;
                float align = Vector3.Dot(bow, dir);
                targetSpeed = maxSpeed * amount * Mathf.Clamp01((align + 0.3f) / 1.3f);
            }
            else
                turnRate = 0f;
            Vector3 heading = Quaternion.Euler(0f, yaw, 0f) * Vector3.forward;
            speed = Mathf.MoveTowards(speed, targetSpeed, (targetSpeed < speed ? acceleration * 1.5f : acceleration) * dt);

            float distance = speed * dt;
            lastMove = 0;
            if (distance > 0.0001f)
            {
                if (TryMove(heading, distance, turnSide))
                    blockedTime = 0f;
                else
                {
                    speed = 0f; // nothing open ahead or to the sides: stop (turning still works)
                    lastMove = 3;
                    blockedTime += dt;
                    LogBlocker();
                }
            }
            else if (amount <= 0.1f)
                blockedTime = 0f;

            pivot.position = new Vector3(pivot.position.x, waterY + 0.1f, pivot.position.z);
            Bob(Mathf.Abs(speed));
            PlaceOnDeck();

            if (Time.time >= nextShoreCheck)
            {
                nextShoreCheck = Time.time + 0.12f;
                shoreSpot = FindShore();
            }
            IslandController shoreIsland = shoreSpot.HasValue ? IslandController.At(shoreSpot.Value) : null;
            if (shoreIsland != null && shoreIsland.Locked)
            {
                string before = shoreIsland.RequiredIsland != null ? shoreIsland.RequiredIsland.IslandName : "the previous island";
                SetPrompt($"The mist keeps you off {shoreIsland.IslandName}. Free {before} first.");
                shoreSpot = null;
            }
            else if (shoreSpot.HasValue)
                SetPrompt("Press E to step ashore");
            else
                SetPrompt(blockedTime > 0.6f ? "Something blocks the raft. Look another way and hold W." : null);
            // stepping ashore first: nothing after it (the editor trace) can keep the player aboard
            Vector3? stepTo = shoreSpot;
            if (stepTo.HasValue && interact.WasPressedThisFrame())
            {
                Disembark(stepTo.Value);
                return;
            }
#if UNITY_EDITOR
            Trace(move);
#endif
        }

#if UNITY_EDITOR
        /// <summary>
        /// Editor only: one line per frame while aboard, written to Logs/RaftTrace.csv in the
        /// project, so a bad crossing can be read back exactly (input, position, speed, what blocked).
        /// </summary>
        private void Trace(Vector2 move)
        {
            if (trace == null)
                trace = new System.Text.StringBuilder();
            Camera cam = Camera.main;
            float camYaw = cam != null ? cam.transform.eulerAngles.y : 0f;
            string blocker = lastMove >= 2 && lastBlocker != null ? lastBlocker.name.Replace(',', ' ') : "";
            Vector3 pp = player != null ? player.position : Vector3.zero;
            trace.Append(Time.time.ToString("0.000")).Append(',').Append(Time.frameCount).Append(',').Append(Time.deltaTime.ToString("0.0000")).Append(',')
                 .Append(pivot.position.x.ToString("0.00")).Append(',').Append(pivot.position.z.ToString("0.00")).Append(',').Append(yaw.ToString("0.0")).Append(',')
                 .Append(move.x.ToString("0.00")).Append(',').Append(move.y.ToString("0.00")).Append(',').Append(speed.ToString("0.00")).Append(',')
                 .Append(turnRate.ToString("0.0")).Append(',').Append(lastMove).Append(',').Append(blocker).Append(',').Append(shoreSpot.HasValue ? 1 : 0).Append(',')
                 .Append(pp.x.ToString("0.00")).Append(',').Append(pp.y.ToString("0.00")).Append(',').Append(pp.z.ToString("0.00")).Append(',')
                 .Append(camYaw.ToString("0.0")).Append(',').Append(GamePause.IsPaused ? 1 : 0).AppendLine();
            if (Time.unscaledTime >= nextTraceFlush)
                FlushTrace();
        }

        private GUIStyle overlayStyle;

        /// <summary>Editor only: the raft's live state at the top of the Game view while aboard.</summary>
        private void OnGUI()
        {
            if (!debugOverlay || !aboard || pivot == null)
                return;
            if (overlayStyle == null)
                overlayStyle = new GUIStyle(GUI.skin.box) { fontSize = 14, alignment = TextAnchor.MiddleLeft };
            string state = lastMove == 1 ? "moving" : lastMove == 2 ? "sliding along an obstacle" : lastMove == 3 ? "BLOCKED" : "still";
            string blocker = lastMove >= 2 && lastBlocker != null ? $" by '{lastBlocker.name}'" : "";
            string text = $" [dev] raft {state}{blocker} | speed {speed:0.0}/{maxSpeed:0} | input ({lastInput.x:0.0}, {lastInput.y:0.0}) | heading {yaw:0}° | at ({pivot.position.x:0}, {pivot.position.z:0}) | trace: Logs/RaftTrace.csv";
            GUI.Box(new Rect(10f, Screen.height - 40f, Mathf.Min(Screen.width - 20f, 980f), 30f), text, overlayStyle);
        }

        private void FlushTrace()
        {
            nextTraceFlush = Time.unscaledTime + 1f;
            if (trace == null || trace.Length == 0)
                return;
            try
            {
                string path = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(Application.dataPath) ?? ".", "Logs", "RaftTrace.csv");
                System.IO.File.WriteAllText(path, trace.ToString());
            }
            catch (System.Exception e)
            {
                Debug.LogWarning("[Mist Isles] Could not write the raft trace: " + e.Message);
            }
        }
#endif

        /// <summary>
        /// The movement input: the Starter Assets move value, or, if that is empty, the keyboard
        /// (WASD / arrows) and the gamepad's left stick read directly.
        /// </summary>
        private Vector2 ReadMove()
        {
            Vector2 m = inputs != null ? inputs.move : Vector2.zero;
            Keyboard k = Keyboard.current;
            if (k != null)
            {
                float x = (k.dKey.isPressed || k.rightArrowKey.isPressed ? 1f : 0f) - (k.aKey.isPressed || k.leftArrowKey.isPressed ? 1f : 0f);
                float y = (k.wKey.isPressed || k.upArrowKey.isPressed ? 1f : 0f) - (k.sKey.isPressed || k.downArrowKey.isPressed ? 1f : 0f);
                var kv = new Vector2(x, y);
                if (kv.sqrMagnitude > m.sqrMagnitude)
                    m = kv;
            }
            Gamepad g = Gamepad.current;
            if (g != null)
            {
                Vector2 gv = g.leftStick.ReadValue();
                if (gv.sqrMagnitude > m.sqrMagnitude)
                    m = gv;
            }
            return Vector2.ClampMagnitude(m, 1f);
        }

        /// <summary>The input as a flat world direction, relative to where the camera looks.</summary>
        private Vector3 CameraRelative(Vector2 move)
        {
            Transform cam = Camera.main != null ? Camera.main.transform : player;
            Vector3 fwd = cam != null ? cam.forward : Vector3.forward;
            fwd.y = 0f;
            if (fwd.sqrMagnitude < 0.0001f)
                fwd = Quaternion.Euler(0f, yaw, 0f) * Vector3.forward;
            fwd.Normalize();
            Vector3 right = Vector3.Cross(Vector3.up, fwd);
            return fwd * move.y + right * move.x;
        }

        /// <summary>
        /// "Whispering Pines: 80 m, ahead to the left": where the raft is heading for, relative to
        /// the camera (the way the player steers). Shown in the objective while aboard.
        /// </summary>
        public string NavigationHint
        {
            get
            {
                Vector3 target = atFarShore ? transform.position : destination != null ? destination.position : transform.position;
                string targetName = atFarShore ? homeName : destinationName;
                Vector3 from = pivot != null ? pivot.position : transform.position;
                Vector3 to = Flat(target - from);
                float distance = to.magnitude;
                Transform cam = Camera.main != null ? Camera.main.transform : null;
                Vector3 look = cam != null ? Flat(cam.forward) : Quaternion.Euler(0f, yaw, 0f) * Vector3.forward;
                if (distance < 1f || look.sqrMagnitude < 0.0001f)
                    return targetName;
                float a = Vector3.SignedAngle(look.normalized, to / distance, Vector3.up);
                string where = Mathf.Abs(a) < 25f ? "straight ahead"
                    : Mathf.Abs(a) < 70f ? (a > 0f ? "ahead to the right" : "ahead to the left")
                    : Mathf.Abs(a) < 115f ? (a > 0f ? "to your right" : "to your left")
                    : "behind you";
                return $"{targetName}: {distance:0} m, {where}";
            }
        }

        /// <summary>
        /// Moves straight on if the way is clear; otherwise slides along the obstacle (tries
        /// 30° and 60° to either side, the side the player is steering to first, a bit slower).
        /// </summary>
        private bool TryMove(Vector3 travel, float distance, float preferSide)
        {
            Vector3 from = pivot.position;
            if (OpenWater(from + travel * distance, travel))
            {
                pivot.position = from + travel * distance;
                lastMove = 1;
                return true;
            }
            float first = preferSide >= 0f ? 1f : -1f;
            foreach (float angle in new[] { 30f * first, -30f * first, 60f * first, -60f * first })
            {
                Vector3 dir = Quaternion.Euler(0f, angle, 0f) * travel;
                float d = distance * Mathf.Cos(angle * Mathf.Deg2Rad);
                if (OpenWater(from + dir * d, dir))
                {
                    pivot.position = from + dir * d;
                    speed *= 0.97f;
                    lastMove = 2;
                    return true;
                }
            }
            return false;
        }

        private void LogBlocker()
        {
            if (!logBlockers || lastBlocker == null || Time.time < nextBlockLog)
                return;
            nextBlockLog = Time.time + 2f;
            Transform t = lastBlocker.transform;
            string path = t.name;
            for (Transform p = t.parent; p != null && path.Length < 120; p = p.parent)
                path = p.name + "/" + path;
            Debug.Log($"[Mist Isles] Raft stopped by '{path}' ({lastBlocker.GetType().Name}, top at {lastBlocker.bounds.max.y - waterY:0.00} m above the water) near {pivot.position}.");
        }

        private void Disembark(Vector3 at)
        {
            aboard = false;
            PlayerAboard = false;
            speed = 0f;
            turnRate = 0f;
            SetPrompt(null);
            AudioManager.Play(Sfx.RaftSplash, pivot.position);

            Vector3 face = Flat(at) - Flat(pivot.position);
            Quaternion rot = face.sqrMagnitude > 0.01f ? Quaternion.LookRotation(face.normalized) : player.rotation;
            PlayerRespawn mover = player.GetComponent<PlayerRespawn>();
            if (mover != null)
            {
                mover.Teleport(at, rot);
                mover.SetFallback(at, rot);
            }
            else
                player.SetPositionAndRotation(at, rot);

            // which side of the crossing are we on (for the objective text)
            float toHome = Vector3.Distance(Flat(at), Flat(transform.position));
            float toDest = destination != null ? Vector3.Distance(Flat(at), Flat(destination.position)) : float.MaxValue;
            bool arrived = toDest < toHome;
            if (arrived != atFarShore)
                GameHUD.Banner(arrived ? destinationName : homeName, arrived ? "Uncharted shore. Your raft waits on the water." : "Back home");
            atFarShore = arrived;
            player = null;
#if UNITY_EDITOR
            trace?.AppendLine($"# stepped ashore at {at}");
            FlushTrace();
#endif
        }

        /// <summary>Stand the player on the deck after the character controller has run this frame.</summary>
        private void PlaceOnDeck()
        {
            Quaternion rot = Quaternion.Euler(0f, yaw, 0f);
            Vector3 standAt = new Vector3(pivot.position.x, waterY + 0.1f + deck, pivot.position.z)
                              + rot * new Vector3(standLocal.x, 0f, standLocal.z);
            if (playerController != null)
                playerController.enabled = false;
            player.SetPositionAndRotation(standAt, rot);
            if (playerController != null)
                playerController.enabled = true;

            if (tpc != null)
                tpc.Grounded = true;
            if (inputs != null)
            {
                inputs.JumpInput(false);
                inputs.SprintInput(false);
            }
            if (playerAnimator != null)
            {
                playerAnimator.SetFloat(SpeedId, 0f);
                playerAnimator.SetBool(JumpId, false);
                playerAnimator.SetBool(FreeFallId, false);
                playerAnimator.SetBool(GroundedId, true);
            }
        }

        /// <summary>Gentle rocking on top of the steering yaw (the yaw itself is kept separately).</summary>
        private void Bob(float currentSpeed)
        {
            float k = 1f + currentSpeed * 0.15f;
            pivot.rotation = Quaternion.Euler(Mathf.Sin(Time.time * 0.9f) * 2f * k, yaw, Mathf.Sin(Time.time * 0.7f) * 3f * k);
        }

        private void SetPrompt(string text)
        {
            if (text == prompt)
                return;
            prompt = text;
            GameHUD.SetPrompt(text);
        }

        // ------------------------------------------------------------------ water / shore tests

        private static Vector3 Flat(Vector3 v) => new Vector3(v.x, 0f, v.z);

        private bool IsMine(Collider c)
        {
            Transform t = c.transform;
            return (pivot != null && t.IsChildOf(pivot))
                   || (PlayerLocator.Player != null && t.IsChildOf(PlayerLocator.Player));
        }

        private static bool IsWater(Collider c) => c.gameObject.layer == WaterLayer || c.gameObject.name == "Ocean";

        /// <summary>
        /// Is the column above this point free for the raft? Something blocks only if it occupies
        /// the space from <see cref="clearance"/> to <see cref="headroom"/> above the water:
        /// ground or rock sticking out of the sea, a cliff face, a tree trunk. Rock slabs and sand
        /// at or under the water line, and tree tops high above, do not.
        /// </summary>
        private bool Clear(Vector3 p)
        {
            float bottom = waterY + clearance, top = waterY + headroom;
            var centre = new Vector3(p.x, (bottom + top) * 0.5f, p.z);
            var half = new Vector3(0.3f, (top - bottom) * 0.5f, 0.3f);
            int n = Physics.OverlapBoxNonAlloc(centre, half, overlap, Quaternion.identity, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore);
            for (int i = 0; i < n; i++)
            {
                Collider c = overlap[i];
                if (c == null || IsMine(c) || IsWater(c))
                    continue;
                lastBlocker = c;
                return false;
            }
            // Gentle slopes can pass between the box's faces on a coarse mesh: also look down
            // from the top of the band for ground inside it.
            if (Physics.Raycast(new Vector3(p.x, top, p.z), Vector3.down, out RaycastHit hit, top - bottom,
                                Physics.DefaultRaycastLayers & ~(1 << WaterLayer), QueryTriggerInteraction.Ignore)
                && !IsMine(hit.collider))
            {
                lastBlocker = hit.collider;
                return false;
            }
            return true;
        }

        /// <summary>
        /// The leading edge of the raft (in the direction it is travelling) is clear. The raft's
        /// own position is not tested, so a raft that drifted against something can always back off.
        /// </summary>
        private bool OpenWater(Vector3 c, Vector3 travel)
        {
            travel.y = 0f;
            travel.Normalize();
            Vector3 side = Vector3.Cross(Vector3.up, travel);
            float ahead = (Mathf.Abs(Vector3.Dot(travel, pivot.forward)) > 0.5f ? halfLength : halfWidth) + 0.15f;
            float across = Mathf.Abs(Vector3.Dot(travel, pivot.forward)) > 0.5f ? halfWidth : halfLength;
            return Clear(c + travel * ahead)
                   && Clear(c + travel * ahead + side * across * 0.85f)
                   && Clear(c + travel * ahead - side * across * 0.85f);
        }

        /// <summary>The whole raft footprint at this spot is clear.</summary>
        private bool FootprintClear(Vector3 c, float heading)
        {
            Quaternion r = Quaternion.Euler(0f, heading, 0f);
            for (int ix = -1; ix <= 1; ix++)
                for (int iz = -1; iz <= 1; iz++)
                    if (!Clear(c + r * new Vector3(ix * halfWidth, 0f, iz * halfLength)))
                        return false;
            return true;
        }

        /// <summary>First thing straight below a point (ignoring the raft and the player).</summary>
        private bool GroundBelow(Vector3 xz, float fromY, out RaycastHit ground)
        {
            ground = default;
            RaycastHit[] hits = Physics.RaycastAll(new Vector3(xz.x, fromY, xz.z), Vector3.down, 80f, Physics.DefaultRaycastLayers | (1 << WaterLayer), QueryTriggerInteraction.Ignore);
            float best = float.MaxValue;
            bool found = false;
            foreach (RaycastHit h in hits)
            {
                if (IsMine(h.collider) || h.distance >= best)
                    continue;
                best = h.distance;
                ground = h;
                found = true;
            }
            return found;
        }

        /// <summary>
        /// The nearest walkable land within reach of the raft, if any. Walkable means on an island's
        /// NavMesh and connected to that island's start point (on foot or by its ladders), so a rock
        /// ledge at the foot of a cliff is never offered. Close to the landing spot the raft sails
        /// for, stepping off is always offered there.
        /// </summary>
        private Vector3? FindShore()
        {
            Vector3 c = pivot.position;
            Vector3? best = null;
            float bestDist = float.MaxValue;

            if (!atFarShore && destination != null && Flat(destination.position - c).magnitude <= 16f
                && GroundBelow(destination.position + Vector3.up * 2f, destination.position.y + 2f, out RaycastHit landingGround)
                && !IsWater(landingGround.collider))
                return landingGround.point + Vector3.up * 0.1f;

            for (int i = 0; i < 16; i++)
            {
                Vector3 dir = Quaternion.Euler(0f, i * 22.5f, 0f) * Vector3.forward;
                for (float d = 1.5f; d <= shoreReach + halfLength; d += 0.5f)
                {
                    Vector3 p = c + dir * d;
                    if (!GroundBelow(p, waterY + 6f, out RaycastHit h))
                        continue;
                    if (IsWater(h.collider))
                        continue;
                    float rise = h.point.y - waterY;
                    if (rise < 0.05f)
                        continue; // a slab under the water, not a shore yet
                    if (h.normal.y < 0.7f || rise > 3.5f)
                        break; // a cliff in this direction
                    if (d >= bestDist)
                        break;
                    // only ground the player can walk on and leave: an island's NavMesh that leads inland
                    if (!NavMesh.SamplePosition(h.point, out NavMeshHit nav, 1.2f, NavMesh.AllAreas) || !LeadsInland(nav.position))
                        break;
                    bestDist = d;
                    best = nav.position + Vector3.up * 0.05f;
                    break;
                }
            }
            return best;
        }

        /// <summary>
        /// From this spot the island's start point (where its raft lands, or its respawn point) can
        /// be reached over the NavMesh, ladders included. Only checked on islands whose terraces the
        /// setup joined with ladders (they have a MistIsles_Climbs object); elsewhere small steps
        /// split the NavMesh without cutting anything off, so any walkable ground is fine.
        /// </summary>
        private bool LeadsInland(Vector3 spot)
        {
            IslandController island = IslandController.At(spot);
            Transform start = island != null ? island.RespawnPoint : null;
            Transform climbs = island != null ? island.transform.Find("MistIsles_Climbs") : null;
            if (start == null || climbs == null || climbs.childCount == 0)
                return true;
            if (!NavMesh.SamplePosition(start.position, out NavMeshHit s, 3f, NavMesh.AllAreas))
                return true;
            if (shorePath == null)
                shorePath = new NavMeshPath();
            return NavMesh.CalculatePath(spot, s.position, NavMesh.AllAreas, shorePath) && shorePath.status == NavMeshPathStatus.PathComplete;
        }

        /// <summary>
        /// Walks from a point out to sea and returns the first spot where the raft's whole footprint
        /// is clear. The spot is on the water surface.
        /// </summary>
        private bool FindWaterSpot(Vector3 from, Vector3 towards, out Vector3 spot)
        {
            spot = Vector3.zero;
            towards.y = 0f;
            if (towards.sqrMagnitude < 0.01f)
                return false;
            Vector3 dir = towards.normalized;
            for (float d = 1f; d <= 40f; d += 0.5f)
            {
                Vector3 c = from + dir * d;
                if (FootprintClear(c, yaw))
                {
                    Vector3 c2 = c + dir * 0.5f;
                    spot = new Vector3(c2.x, waterY + 0.1f, c2.z);
                    return true;
                }
            }
            return false;
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics() => PlayerAboard = false;

        private void OnDrawGizmosSelected()
        {
            Gizmos.color = Color.cyan;
            Gizmos.DrawWireSphere(pivot != null ? pivot.position : transform.position, interactRadius);
            if (destination != null)
                Gizmos.DrawLine(transform.position, destination.position);
        }
    }
}
