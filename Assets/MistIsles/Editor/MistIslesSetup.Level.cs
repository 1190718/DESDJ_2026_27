using System.Collections.Generic;
using System.Linq;
using System.Text;
using MistIsles.Guardian;
using UnityEditor;
using UnityEngine;
using UnityEngine.AI;

namespace MistIsles.EditorTools
{
    /// <summary>
    /// Whispering Pines' top, where the Echo Warden fights.
    ///
    /// The warden sleeps on a plateau about 2.4 m below the flowery plateau next to it, with a
    /// steep jagged step and a gorge between the two. It charges in a straight line at what it
    /// hears, so it kept running into that step, was stunned at the bottom of it where the player
    /// (up on the flowers) could not reach it, and looked stuck there.
    ///
    /// This covers the warden's plateau, the flowers and the step and gorge between them with one
    /// flat surface just above the highest of them, so the whole top is level. It is a single
    /// surface on purpose: two surfaces at almost the same height flicker (z-fighting). Its outline
    /// is cut at 45 degrees (marching squares on a 0.5 m grid), it uses the island's palette colours
    /// and rock-coloured walls close its open sides. The island's own model is not changed. Trees,
    /// rocks and plants standing under it are lifted onto it.
    /// Run on every island 2 setup before the NavMesh is baked; running it again gives the same top.
    /// </summary>
    public static partial class MistIslesSetup
    {
        private const string LevelledTopName = "MistIsles_LevelledTop";
        private const string LevelledTopMeshPath = Gen + "/Meshes/WhisperingPines_LevelledTop.asset";
        private const float LevelCell = 0.5f;

        /// <summary>Height of island 2's levelled top, NaN when it was not levelled.</summary>
        private static float levelledTopY = float.NaN;

        private static void LevelEchoTop(GameObject island, StringBuilder log)
        {
            levelledTopY = float.NaN;
            Transform old = island.transform.Find(LevelledTopName);
            if (old != null)
                Undo.DestroyObjectImmediate(old.gameObject);
            // the echo stones are rebuilt after the bake: old ones would leave holes in the new NavMesh
            Transform stones = island.transform.Find("MistIsles_EchoStones");
            if (stones != null)
                ClearChildren(stones);
            Physics.SyncTransforms();

            Transform guardianParent = island.transform.Find("MistIsles_Guardian");
            IslandGuardian warden = guardianParent != null ? guardianParent.GetComponentInChildren<IslandGuardian>(true) : null;
            if (warden == null)
            {
                log.AppendLine("  Top not levelled: no Echo Warden yet. Run the setup once more to level its plateau.");
                return;
            }
            Vector3 anchor = warden.transform.position;
            MeshCollider ground = GroundUnder(island, anchor);
            Mesh source = ground != null ? ground.sharedMesh : null;
            if (source == null || !source.isReadable)
            {
                log.AppendLine("  Top not levelled: no readable ground mesh under the Echo Warden.");
                return;
            }

            // ---- the island's triangles in world space
            Transform gt = ground.transform;
            Vector3[] lv = source.vertices;
            Vector2[] uvs = source.uv;
            int[] tri = source.triangles;
            var w = new Vector3[lv.Length];
            for (int i = 0; i < lv.Length; i++)
                w[i] = gt.TransformPoint(lv[i]);
            int count = tri.Length / 3;
            var ny = new float[count];
            var area = new float[count];
            var cy = new float[count];
            var cxz = new Vector2[count];
            for (int t = 0; t < count; t++)
            {
                Vector3 a = w[tri[t * 3]], b = w[tri[t * 3 + 1]], c = w[tri[t * 3 + 2]];
                Vector3 n = Vector3.Cross(b - a, c - a);
                float len = n.magnitude;
                area[t] = len * 0.5f;
                ny[t] = len > 1e-6f ? n.y / len : 0f;
                cy[t] = (a.y + b.y + c.y) / 3f;
                cxz[t] = new Vector2((a.x + b.x + c.x) / 3f, (a.z + b.z + c.z) / 3f);
            }

            // ---- the warden's plateau: flat triangles at its height near it
            int anchorTri = -1;
            float anchorY = float.NegativeInfinity;
            for (int t = 0; t < count; t++)
                if (ny[t] > 0.85f && HeightAt(w[tri[t * 3]], w[tri[t * 3 + 1]], w[tri[t * 3 + 2]], anchor.x, anchor.z, out float y)
                    && y <= anchor.y + 0.6f && y > anchorY)
                {
                    anchorY = y;
                    anchorTri = t;
                }
            if (anchorTri < 0)
            {
                log.AppendLine("  Top not levelled: the Echo Warden does not stand on flat ground.");
                return;
            }
            var plateau = new List<int>();
            float plateauArea = 0f, levelSum = 0f;
            Vector2 centroid = Vector2.zero;
            for (int t = 0; t < count; t++)
            {
                if (ny[t] <= 0.85f || (cxz[t] - new Vector2(anchor.x, anchor.z)).magnitude > 30f)
                    continue;
                float lo = Mathf.Min(w[tri[t * 3]].y, Mathf.Min(w[tri[t * 3 + 1]].y, w[tri[t * 3 + 2]].y));
                float hi = Mathf.Max(w[tri[t * 3]].y, Mathf.Max(w[tri[t * 3 + 1]].y, w[tri[t * 3 + 2]].y));
                if (lo < anchorY - 1.6f || hi > anchorY + 1.2f)
                    continue;
                plateau.Add(t);
                plateauArea += area[t];
                levelSum += area[t] * cy[t];
                centroid += area[t] * cxz[t];
            }
            if (plateauArea < 80f || plateauArea > 3000f)
            {
                log.AppendLine($"  Top not levelled: the warden's plateau is {plateauArea:0} m², not a plateau.");
                return;
            }
            float plateauLevel = levelSum / plateauArea;
            centroid /= plateauArea;

            // ---- the flat ground just above it (the flowers) and the height of the new top: just over
            // the highest of that ground, so the new top is the only surface there (two surfaces at
            // almost the same height flicker)
            var higher = new List<int>();
            var isPlateau = new HashSet<int>(plateau);
            float higherArea = 0f;
            int biggest = -1;
            for (int t = 0; t < count; t++)
                if (!isPlateau.Contains(t) && ny[t] > 0.9f && cy[t] > plateauLevel + 1.2f && cy[t] <= plateauLevel + 4f
                    && (cxz[t] - centroid).magnitude < 30f)
                {
                    higher.Add(t);
                    higherArea += area[t];
                    if (biggest < 0 || area[t] > area[biggest])
                        biggest = t;
                }
            if (higherArea < 60f)
            {
                log.AppendLine("  Top not levelled: no higher plateau next to the warden's.");
                return;
            }
            var tops = new List<float>();
            foreach (int t in higher)
                for (int k = 0; k < 3; k++)
                    tops.Add(w[tri[t * 3 + k]].y);
            tops.Sort();
            float highLevel = tops[tops.Count / 2];
            float topY = Mathf.Min(tops[Mathf.Min(tops.Count - 1, Mathf.FloorToInt(tops.Count * 0.9f))], highLevel + 0.6f) + 0.12f;

            // ---- grid corners over the plateau, the flowers and around them
            float minX = float.MaxValue, maxX = float.MinValue, minZ = float.MaxValue, maxZ = float.MinValue;
            foreach (int t in plateau.Concat(higher))
                for (int k = 0; k < 3; k++)
                {
                    Vector3 v = w[tri[t * 3 + k]];
                    minX = Mathf.Min(minX, v.x); maxX = Mathf.Max(maxX, v.x);
                    minZ = Mathf.Min(minZ, v.z); maxZ = Mathf.Max(maxZ, v.z);
                }
            minX -= 5f; minZ -= 5f; maxX += 5f; maxZ += 5f;
            int nx = Mathf.CeilToInt((maxX - minX) / LevelCell), nz = Mathf.CeilToInt((maxZ - minZ) / LevelCell);
            int cx = nx + 1, cz = nz + 1;
            var height = new float[cx, cz];
            var low = new bool[cx, cz];
            var high = new bool[cx, cz];
            for (int i = 0; i < cx; i++)
                for (int j = 0; j < cz; j++)
                {
                    float x = minX + i * LevelCell, z = minZ + j * LevelCell;
                    float h = ground.Raycast(new Ray(new Vector3(x, topY + 80f, z), Vector3.down), out RaycastHit hit, 200f)
                        ? hit.point.y : float.NegativeInfinity;
                    height[i, j] = h;
                    low[i, j] = h >= plateauLevel - 1.6f && h < highLevel - 0.25f;
                    high[i, j] = h >= highLevel - 0.25f;
                }
            int[,] toLow = GridDistance(low), toHigh = GridDistance(high);
            // a corner is under the new top when the ground there is below it: the warden's plateau,
            // the flowers, the step between them, and the gorge (low, but between the two)
            var candidate = new bool[cx, cz];
            for (int i = 1; i < cx - 1; i++)
                for (int j = 1; j < cz - 1; j++)
                {
                    float h = height[i, j];
                    candidate[i, j] = !float.IsNegativeInfinity(h) && h <= topY - 0.1f && h >= topY - 10f
                                      && (h >= plateauLevel - 1.6f || (toLow[i, j] <= 8 && toHigh[i, j] <= 8));
                }
            // only what joins up with the warden's spot
            var inside = new bool[cx, cz];
            int si = Mathf.Clamp(Mathf.RoundToInt((anchor.x - minX) / LevelCell), 0, cx - 1);
            int sj = Mathf.Clamp(Mathf.RoundToInt((anchor.z - minZ) / LevelCell), 0, cz - 1);
            var queue = new Queue<(int, int)>();
            if (candidate[si, sj])
            {
                inside[si, sj] = true;
                queue.Enqueue((si, sj));
            }
            while (queue.Count > 0)
            {
                var (i, j) = queue.Dequeue();
                for (int di = -1; di <= 1; di++)
                    for (int dj = -1; dj <= 1; dj++)
                    {
                        int a = i + di, b = j + dj;
                        if (a < 0 || b < 0 || a >= cx || b >= cz || inside[a, b] || !candidate[a, b])
                            continue;
                        inside[a, b] = true;
                        queue.Enqueue((a, b));
                    }
            }
            if (!inside[si, sj])
            {
                log.AppendLine("  Top not levelled: the warden's spot is not below the level of the flowers.");
                return;
            }

            // ---- the mesh (island-local): one flat surface (marching squares, so its outline is
            // cut at 45 degrees instead of in steps) and rock walls down its open sides
            Transform it = island.transform;
            var verts = new List<Vector3>();
            var normals = new List<Vector3>();
            var uv = new List<Vector2>();
            var tris = new List<int>();
            Vector2 grassUv = (uvs[tri[biggest * 3]] + uvs[tri[biggest * 3 + 1]] + uvs[tri[biggest * 3 + 2]]) / 3f;
            Vector2 rockUv = RockUv(w, uvs, tri, ny, cy, cxz, centroid, plateauLevel) ?? grassUv;
            float areaCovered = 0f;
            var poly = new List<(Vector3 p, bool corner)>(8);
            for (int i = 0; i < nx; i++)
                for (int j = 0; j < nz; j++)
                {
                    // corners anticlockwise seen from above: BL, BR, TR, TL
                    var cs = new[] { (i, j), (i + 1, j), (i + 1, j + 1), (i, j + 1) };
                    int n = 0;
                    foreach (var (a, b) in cs)
                        if (inside[a, b])
                            n++;
                    if (n == 0)
                        continue;
                    poly.Clear();
                    for (int k = 0; k < 4; k++)
                    {
                        var (a, b) = cs[k];
                        var (c, d) = cs[(k + 1) % 4];
                        Vector3 pa = new Vector3(minX + a * LevelCell, topY, minZ + b * LevelCell);
                        Vector3 pc = new Vector3(minX + c * LevelCell, topY, minZ + d * LevelCell);
                        if (inside[a, b])
                            poly.Add((pa, true));
                        if (inside[a, b] != inside[c, d])
                            poly.Add(((pa + pc) * 0.5f, false));
                    }
                    Vector3 centre = Vector3.zero;
                    foreach (var q in poly)
                        centre += q.p;
                    centre /= poly.Count;
                    for (int k = 1; k + 1 < poly.Count; k++)
                    {
                        AddTri(verts, normals, uv, tris, it, poly[0].p, poly[k + 1].p, poly[k].p, Vector3.up, grassUv, grassUv, grassUv);
                        areaCovered += 0.5f * Mathf.Abs(Vector3.Cross(poly[k].p - poly[0].p, poly[k + 1].p - poly[0].p).y);
                    }
                    if (n == 4)
                        continue;
                    // the cut between two edge midpoints is an open side: a wall down to the ground outside
                    float bottom = float.PositiveInfinity;
                    foreach (var (a, b) in cs)
                        if (!inside[a, b])
                            bottom = Mathf.Min(bottom, height[a, b]);
                    if (bottom >= topY - 0.1f)
                        continue; // higher ground (the hill) outside: no wall needed
                    bottom = Mathf.Max(topY - 10f, bottom - 0.4f);
                    for (int k = 0; k < poly.Count; k++)
                    {
                        var p0 = poly[k];
                        var p1 = poly[(k + 1) % poly.Count];
                        if (p0.corner || p1.corner)
                            continue;
                        Vector3 mid = (p0.p + p1.p) * 0.5f;
                        AddWall(verts, normals, uv, tris, it, p0.p, p1.p, topY, bottom, bottom, mid - centre, rockUv);
                    }
                }

            var mesh = new Mesh { name = "WhisperingPines_LevelledTop" };
            if (verts.Count > 65000)
                mesh.indexFormat = UnityEngine.Rendering.IndexFormat.UInt32;
            mesh.SetVertices(verts);
            mesh.SetNormals(normals);
            mesh.SetUVs(0, uv);
            mesh.SetTriangles(tris, 0);
            mesh.RecalculateBounds();
            EnsureFolder(Gen + "/Meshes");
            AssetDatabase.DeleteAsset(LevelledTopMeshPath);
            AssetDatabase.CreateAsset(mesh, LevelledTopMeshPath);

            var go = new GameObject(LevelledTopName);
            Undo.RegisterCreatedObjectUndo(go, "Levelled top");
            go.transform.SetParent(island.transform, false);
            go.layer = ground.gameObject.layer;
            GameObjectUtility.SetStaticEditorFlags(go, GameObjectUtility.GetStaticEditorFlags(ground.gameObject));
            go.AddComponent<MeshFilter>().sharedMesh = mesh;
            var renderer = go.AddComponent<MeshRenderer>();
            renderer.sharedMaterial = ground.GetComponent<Renderer>() != null ? ground.GetComponent<Renderer>().sharedMaterial : null;
            go.AddComponent<MeshCollider>().sharedMesh = mesh;

            // trees, rocks and plants standing under it go up onto it (also the ones an earlier,
            // lower version of the top had lifted)
            int lifted = 0;
            Transform scenery = island.transform.Find("Scenery");
            var pieces = new List<Transform>();
            if (scenery != null)
                foreach (Transform s in scenery)
                {
                    // a plain group (a patch of flowers): its pieces, one by one
                    bool group = s.childCount > 0 && s.GetComponent<Renderer>() == null && s.GetComponent<LODGroup>() == null;
                    if (group)
                        foreach (Transform c in s)
                            pieces.Add(c);
                    else
                        pieces.Add(s);
                }
            foreach (Transform s in pieces)
            {
                Vector3 p = s.position;
                int i = Mathf.RoundToInt((p.x - minX) / LevelCell), j = Mathf.RoundToInt((p.z - minZ) / LevelCell);
                if (i < 0 || j < 0 || i >= cx || j >= cz || !inside[i, j])
                    continue;
                float h = ground.Raycast(new Ray(new Vector3(p.x, topY + 80f, p.z), Vector3.down), out RaycastHit hit, 200f) ? hit.point.y : float.NegativeInfinity;
                if (p.y >= topY - 0.03f || p.y < h - 1f)
                    continue;
                Undo.RecordObject(s, "Lift scenery");
                s.position = new Vector3(p.x, topY + Mathf.Min(0f, p.y - h), p.z);
                lifted++;
            }
            Physics.SyncTransforms();
            levelledTopY = topY;
            log.AppendLine($"  Echo Warden's plateau ({plateauArea:0} m² at {plateauLevel:0.0} m) and the flowers next to it covered by one flat top at {topY:0.00} m ({areaCovered:0} m²), {lifted} scenery objects lifted.");
        }

        /// <summary>The island's ground (a mesh collider of its scenery) right under a point.</summary>
        private static MeshCollider GroundUnder(GameObject island, Vector3 at)
        {
            RaycastHit[] hits = Physics.RaycastAll(at + Vector3.up * 30f, Vector3.down, 80f, ~0, QueryTriggerInteraction.Ignore);
            System.Array.Sort(hits, (a, b) => a.distance.CompareTo(b.distance));
            foreach (RaycastHit h in hits)
                if (h.collider is MeshCollider mc && mc.sharedMesh != null && mc.transform.IsChildOf(island.transform)
                    && !UnderMistIsles(mc.transform) && h.point.y <= at.y + 0.6f && mc.GetComponent<Renderer>() != null)
                    return mc;
            return null;
        }

        /// <summary>The palette colour of the cliffs just below the plateau (for the skirts).</summary>
        private static Vector2? RockUv(Vector3[] w, Vector2[] uvs, int[] tri, float[] ny, float[] cy, Vector2[] cxz, Vector2 centroid, float level)
        {
            int best = -1;
            float bestD = float.MaxValue;
            for (int t = 0; t < ny.Length; t++)
            {
                if (Mathf.Abs(ny[t]) > 0.35f || cy[t] > level || cy[t] < level - 8f)
                    continue;
                float d = (cxz[t] - centroid).sqrMagnitude;
                if (d < bestD)
                {
                    bestD = d;
                    best = t;
                }
            }
            if (best < 0)
                return null;
            return (uvs[tri[best * 3]] + uvs[tri[best * 3 + 1]] + uvs[tri[best * 3 + 2]]) / 3f;
        }

        private static bool HeightAt(Vector3 a, Vector3 b, Vector3 c, float x, float z, out float y)
        {
            y = 0f;
            float det = (b.z - c.z) * (a.x - c.x) + (c.x - b.x) * (a.z - c.z);
            if (Mathf.Abs(det) < 1e-9f)
                return false;
            float l1 = ((b.z - c.z) * (x - c.x) + (c.x - b.x) * (z - c.z)) / det;
            float l2 = ((c.z - a.z) * (x - c.x) + (a.x - c.x) * (z - c.z)) / det;
            float l3 = 1f - l1 - l2;
            if (l1 < -1e-5f || l2 < -1e-5f || l3 < -1e-5f)
                return false;
            y = l1 * a.y + l2 * b.y + l3 * c.y;
            return true;
        }

        /// <summary>Steps (8 neighbours) from every cell to the nearest marked cell.</summary>
        private static int[,] GridDistance(bool[,] marked)
        {
            int nx = marked.GetLength(0), nz = marked.GetLength(1);
            var d = new int[nx, nz];
            var queue = new Queue<(int, int)>();
            for (int i = 0; i < nx; i++)
                for (int j = 0; j < nz; j++)
                {
                    d[i, j] = marked[i, j] ? 0 : int.MaxValue;
                    if (marked[i, j])
                        queue.Enqueue((i, j));
                }
            while (queue.Count > 0)
            {
                var (i, j) = queue.Dequeue();
                for (int di = -1; di <= 1; di++)
                    for (int dj = -1; dj <= 1; dj++)
                    {
                        int a = i + di, b = j + dj;
                        if (a < 0 || b < 0 || a >= nx || b >= nz || d[a, b] <= d[i, j] + 1)
                            continue;
                        d[a, b] = d[i, j] + 1;
                        queue.Enqueue((a, b));
                    }
            }
            return d;
        }

        private static void AddTri(List<Vector3> verts, List<Vector3> normals, List<Vector2> uv, List<int> tris, Transform space,
                                   Vector3 a, Vector3 b, Vector3 c, Vector3 normal, Vector2 ua, Vector2 ub, Vector2 uc)
        {
            int start = verts.Count;
            verts.Add(space.InverseTransformPoint(a));
            verts.Add(space.InverseTransformPoint(b));
            verts.Add(space.InverseTransformPoint(c));
            Vector3 n = space.InverseTransformDirection(normal);
            normals.Add(n); normals.Add(n); normals.Add(n);
            uv.Add(ua); uv.Add(ub); uv.Add(uc);
            tris.Add(start); tris.Add(start + 1); tris.Add(start + 2);
        }

        /// <summary>A vertical wall under the edge p-q, from <paramref name="top"/> down, facing <paramref name="outward"/>.</summary>
        private static void AddWall(List<Vector3> verts, List<Vector3> normals, List<Vector2> uv, List<int> tris, Transform space,
                                    Vector3 p, Vector3 q, float top, float bottomP, float bottomQ, Vector3 outward, Vector2 rockUv)
        {
            Vector3 pt = new Vector3(p.x, top, p.z), qt = new Vector3(q.x, top, q.z);
            Vector3 pb = new Vector3(p.x, Mathf.Min(bottomP, top - 0.05f), p.z), qb = new Vector3(q.x, Mathf.Min(bottomQ, top - 0.05f), q.z);
            Vector3 n = Vector3.Cross(Vector3.up, q - p);
            n.y = 0f;
            if (n.sqrMagnitude < 1e-8f)
                return;
            n.Normalize();
            if (Vector3.Dot(n, outward) < 0f)
                n = -n;
            // front faces are clockwise seen from outside: pick the order whose normal points out
            if (Vector3.Dot(Vector3.Cross(qt - pt, qb - pt), n) > 0f)
            {
                AddTri(verts, normals, uv, tris, space, pt, qt, qb, n, rockUv, rockUv, rockUv);
                AddTri(verts, normals, uv, tris, space, pt, qb, pb, n, rockUv, rockUv, rockUv);
            }
            else
            {
                AddTri(verts, normals, uv, tris, space, pt, qb, qt, n, rockUv, rockUv, rockUv);
                AddTri(verts, normals, uv, tris, space, pt, pb, qb, n, rockUv, rockUv, rockUv);
            }
        }

        /// <summary>The most open spot of the walkable ground near a point, at about a given height.</summary>
        private static Vector3? OpenSpotNear(Vector3 around, float radius, float y)
        {
            Vector3? best = null;
            float bestRoom = float.MinValue;
            for (float dx = -radius; dx <= radius; dx += 1.5f)
                for (float dz = -radius; dz <= radius; dz += 1.5f)
                {
                    if (dx * dx + dz * dz > radius * radius)
                        continue;
                    var p = new Vector3(around.x + dx, y, around.z + dz);
                    if (!NavMesh.SamplePosition(p, out NavMeshHit hit, 1f, NavMesh.AllAreas) || Mathf.Abs(hit.position.y - y) > 0.8f)
                        continue;
                    if (!NavMesh.FindClosestEdge(hit.position, out NavMeshHit edge, NavMesh.AllAreas))
                        continue;
                    // the roomiest spot; between equals, the one nearer the old spot
                    float room = edge.distance - 0.02f * Flat(hit.position - around).magnitude;
                    if (room > bestRoom)
                    {
                        bestRoom = room;
                        best = hit.position;
                    }
                }
            return best;
        }
    }
}
