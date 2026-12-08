using System.Collections;
using MistIsles.Core;
using MistIsles.UI;
using StarterAssets;
using UnityEngine;
using UnityEngine.InputSystem;

namespace MistIsles.World
{
    /// <summary>
    /// A ladder up a cliff between two terraces of an island.
    ///
    /// The bigger islands are built from stacked rock cliffs: their walkable ground is split into
    /// terraces the player cannot walk between. The setup finds where a terrace sits right above
    /// another one and puts a ladder there (plus a NavMesh link, so the setup and the raft know the
    /// terraces are connected). Standing at either end, E climbs up or down.
    ///
    /// While climbing, the character controller is off and the player is moved along the ladder:
    /// up (or down) the cliff face, then onto the upper terrace. The ladder itself is built when the
    /// game starts (rails and rungs, no collider), so the scene only stores its end points; in the
    /// scene view it shows as a yellow line.
    /// </summary>
    public class ClimbSpot : MonoBehaviour
    {
        /// <summary>NavMesh area of the ladder links ("Jump"). Creatures leave it out of their paths.</summary>
        public const int LinkArea = 2;

        [Tooltip("Where the player stands at the foot of the ladder.")]
        [SerializeField] private Vector3 bottom;
        [Tooltip("Where the player's feet are at the top of the ladder.")]
        [SerializeField] private Vector3 upper;
        [Tooltip("Where the player stands on the upper terrace.")]
        [SerializeField] private Vector3 top;
        [Tooltip("The ladder's feet and its top end (the model is built between them).")]
        [SerializeField] private Vector3 ladderFoot;
        [SerializeField] private Vector3 ladderHead;
        [SerializeField] private Material ladderMaterial;
        [Tooltip("How close (horizontally) the player must stand to an end of the ladder.")]
        [SerializeField] private float reach = 1.8f;
        [Tooltip("Metres per second along the ladder.")]
        [SerializeField] private float climbSpeed = 2.6f;

        private static readonly int GroundedId = Animator.StringToHash("Grounded");
        private static readonly int FreeFallId = Animator.StringToHash("FreeFall");
        private static readonly int JumpId = Animator.StringToHash("Jump");
        private static readonly int SpeedId = Animator.StringToHash("Speed");

        /// <summary>True while the player is on a ladder (combat, raft and ledge climbing wait).</summary>
        public static bool PlayerClimbing { get; private set; }

        private static ClimbSpot promptOwner;
        private string shownPrompt;
        private InputAction interact;

        public Vector3 Bottom => bottom;
        public Vector3 Top => top;

        public void Configure(Vector3 bottomPoint, Vector3 upperPoint, Vector3 topPoint, Vector3 foot, Vector3 head, Material material)
        {
            bottom = bottomPoint;
            upper = upperPoint;
            top = topPoint;
            ladderFoot = foot;
            ladderHead = head;
            ladderMaterial = material;
        }

        private void Start() => BuildLadder();

        /// <summary>Two rails and rungs between the ladder's foot and head, as one mesh.</summary>
        private void BuildLadder()
        {
            Vector3 along = ladderHead - ladderFoot;
            float length = along.magnitude;
            if (length < 0.5f)
                return;
            Vector3 dir = along / length;
            Vector3 side = Vector3.Cross(Vector3.up, dir);
            if (side.sqrMagnitude < 0.001f)
                side = Vector3.Cross(Vector3.forward, dir);
            side.Normalize();
            Vector3 normal = Vector3.Cross(dir, side).normalized;

            var verts = new System.Collections.Generic.List<Vector3>();
            var norms = new System.Collections.Generic.List<Vector3>();
            var tris = new System.Collections.Generic.List<int>();
            const float halfWidth = 0.27f;
            foreach (float s in new[] { -halfWidth, halfWidth })
                AddBox(verts, norms, tris, ladderFoot + side * s + along * 0.5f, side, normal, dir, new Vector3(0.035f, 0.035f, length * 0.5f));
            for (float d = 0.3f; d < length - 0.1f; d += 0.32f)
                AddBox(verts, norms, tris, ladderFoot + dir * d, side, normal, dir, new Vector3(halfWidth, 0.025f, 0.03f));

            // vertices are in world space: the child stays at the world origin, unrotated
            var go = new GameObject("Ladder");
            go.transform.SetParent(transform, true);
            var mesh = new Mesh { name = "Ladder" };
            mesh.SetVertices(verts);
            mesh.SetNormals(norms);
            mesh.SetTriangles(tris, 0);
            mesh.RecalculateBounds();
            go.AddComponent<MeshFilter>().sharedMesh = mesh;
            var r = go.AddComponent<MeshRenderer>();
            if (ladderMaterial != null)
                r.sharedMaterial = ladderMaterial;
        }

        private static void AddBox(System.Collections.Generic.List<Vector3> v, System.Collections.Generic.List<Vector3> n, System.Collections.Generic.List<int> t,
                                   Vector3 centre, Vector3 x, Vector3 y, Vector3 z, Vector3 half)
        {
            Vector3[] axes = { x, y, z };
            for (int a = 0; a < 3; a++)
                for (int sign = -1; sign <= 1; sign += 2)
                {
                    Vector3 nrm = axes[a] * sign;
                    Vector3 u = axes[(a + 1) % 3] * half[(a + 1) % 3];
                    Vector3 w = axes[(a + 2) % 3] * half[(a + 2) % 3];
                    Vector3 c = centre + nrm * half[a];
                    int b = v.Count;
                    v.Add(c - u - w); v.Add(c + u - w); v.Add(c + u + w); v.Add(c - u + w);
                    for (int k = 0; k < 4; k++)
                        n.Add(nrm);
                    // Unity draws clockwise triangles (seen from outside) as front faces
                    if (Vector3.Dot(Vector3.Cross(u, w), nrm) > 0f)
                    {
                        t.Add(b); t.Add(b + 1); t.Add(b + 2);
                        t.Add(b); t.Add(b + 2); t.Add(b + 3);
                    }
                    else
                    {
                        t.Add(b); t.Add(b + 2); t.Add(b + 1);
                        t.Add(b); t.Add(b + 3); t.Add(b + 2);
                    }
                }
        }

        private void Awake()
        {
            interact = new InputAction("MistIslesClimb", InputActionType.Button);
            interact.AddBinding("<Keyboard>/e");
            interact.AddBinding("<Gamepad>/buttonNorth");
        }

        private void OnEnable() => interact.Enable();

        private void OnDisable()
        {
            interact.Disable();
            ClearPrompt();
        }

        private void OnDestroy() => interact.Dispose();

        private void Update()
        {
            if (PlayerClimbing)
                return;
            Transform p = PlayerLocator.Player;
            if (p == null || !PlayerLocator.IsAlive || GamePause.IsPaused || RaftTravel.PlayerAboard)
            {
                ClearPrompt();
                return;
            }
            bool atBottom = Near(p.position, bottom);
            bool atTop = !atBottom && Near(p.position, top);
            if (!atBottom && !atTop)
            {
                ClearPrompt();
                return;
            }
            ShowPrompt(atBottom ? "Press E to climb the ladder" : "Press E to climb down");
            if (interact.WasPressedThisFrame())
                StartCoroutine(Climb(p, atBottom));
        }

        private bool Near(Vector3 player, Vector3 end)
        {
            Vector3 d = player - end;
            return Mathf.Abs(d.y) <= 1.3f && new Vector2(d.x, d.z).magnitude <= reach;
        }

        private void ShowPrompt(string text)
        {
            if (promptOwner == this && shownPrompt == text)
                return;
            promptOwner = this;
            shownPrompt = text;
            GameHUD.SetPrompt(text);
        }

        private void ClearPrompt()
        {
            if (promptOwner != this)
                return;
            promptOwner = null;
            shownPrompt = null;
            GameHUD.SetPrompt(null);
        }

        private IEnumerator Climb(Transform player, bool up)
        {
            PlayerClimbing = true;
            ClearPrompt();

            var controller = player.GetComponent<CharacterController>();
            var tpc = player.GetComponent<ThirdPersonController>();
            var inputs = player.GetComponent<StarterAssetsInputs>();
            Animator animator = player.GetComponentInChildren<Animator>();
            if (tpc != null)
                tpc.enabled = false;
            if (controller != null)
                controller.enabled = false;
            if (inputs != null)
            {
                inputs.JumpInput(false);
                inputs.SprintInput(false);
            }

            Vector3 toWall = top - bottom;
            toWall.y = 0f;
            Quaternion facing = toWall.sqrMagnitude > 0.01f ? Quaternion.LookRotation(toWall.normalized) : player.rotation;
            // the foot of the ladder, the top of the ladder, the upper terrace
            Vector3 foot = bottom;
            Vector3 edge = upper;
            Vector3 land = top + Vector3.up * 0.03f;
            Vector3[] path = up ? new[] { foot, edge, land } : new[] { edge, foot };
            if (!up)
                yield return Move(player, player.position, land, facing, 0.25f, animator, false);

            Vector3 from = player.position;
            foreach (Vector3 to in path)
            {
                bool onLadder = (to == edge && up) || (to == foot && !up);
                float seconds = Mathf.Max(0.15f, Vector3.Distance(from, to) / (onLadder ? climbSpeed : climbSpeed * 1.4f));
                yield return Move(player, from, to, facing, seconds, animator, onLadder);
                from = to;
            }

            player.SetPositionAndRotation(up ? land : foot, facing);
            if (controller != null)
                controller.enabled = true;
            if (tpc != null)
            {
                tpc.enabled = true;
                tpc.Grounded = true;
            }
            if (animator.CanPlay())
            {
                animator.SetBool(FreeFallId, false);
                animator.SetBool(JumpId, false);
                animator.SetBool(GroundedId, true);
            }
            PlayerClimbing = false;
        }

        private static IEnumerator Move(Transform player, Vector3 from, Vector3 to, Quaternion facing, float seconds, Animator animator, bool onLadder)
        {
            for (float t = 0f; t < seconds; t += Time.deltaTime)
            {
                if (GamePause.IsPaused)
                {
                    yield return null;
                    t -= Time.deltaTime;
                    continue;
                }
                player.SetPositionAndRotation(Vector3.Lerp(from, to, Mathf.SmoothStep(0f, 1f, t / seconds)), facing);
                if (animator.CanPlay())
                {
                    // there is no climbing clip: hanging (the in-air pose) on the ladder, walking off it
                    animator.SetBool(GroundedId, !onLadder);
                    animator.SetBool(FreeFallId, onLadder);
                    animator.SetFloat(SpeedId, onLadder ? 0f : 2f);
                }
                yield return null;
            }
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics()
        {
            PlayerClimbing = false;
            promptOwner = null;
        }

        private void OnDrawGizmos()
        {
            Gizmos.color = new Color(0.95f, 0.75f, 0.3f);
            Gizmos.DrawLine(ladderFoot, ladderHead);
            Gizmos.DrawLine(bottom, upper);
            Gizmos.DrawLine(upper, top);
            Gizmos.DrawWireSphere(bottom, 0.3f);
            Gizmos.DrawWireSphere(top, 0.3f);
        }
    }
}
