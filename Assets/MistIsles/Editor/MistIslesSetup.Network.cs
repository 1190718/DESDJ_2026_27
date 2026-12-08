using System.Collections.Generic;
using System.Linq;
using System.Text;
using MistIsles.World;
using Unity.AI.Navigation;
using UnityEditor;
using UnityEngine;
using UnityEngine.AI;

namespace MistIsles.EditorTools
{
    /// <summary>
    /// Ladders between an island's terraces, and where the raft lands.
    ///
    /// Whispering Pines (and the higher parts of Drowned Isle) are built from stacked rock cliffs.
    /// Their walkable ground (the baked NavMesh) is split into dozens of terraces at different
    /// heights with cliffs between them, so most of the island could not be reached on foot and the
    /// raft's landing ended up on top of a 37 m plateau nobody could climb to.
    ///
    /// This reads the baked NavMesh of one island and:
    ///   1. splits it into its separate pieces and joins the pieces a step or a jump apart (terraces);
    ///   2. finds where a terrace sits right above another one (a cliff face up to 16 m) with room
    ///      to climb, and keeps the cheapest set of those that joins every terrace it can
    ///      (a minimum spanning tree: short climbs first);
    ///   3. puts a ladder (<see cref="ClimbSpot"/>) and a NavMesh link on each of them, and a link
    ///      on each small step, so paths over the NavMesh (camp placement, the raft's "can I land
    ///      here" test) know the terraces are joined;
    ///   4. picks the landing: low ground on the joined network, next to open water, as close as
    ///      possible to where the raft comes from.
    /// </summary>
    public static partial class MistIslesSetup
    {
        private const float StepRise = 0.9f;        // the player can jump up this much
        private const float StepGap = 1.6f;
        private const float MaxLadderRise = 16f;
        private const float MinTerraceArea = 40f;    // smaller pieces (rock tops) get no ladder
        private const string LadderMaterialPath = Gen + "/Materials/Ladder_Wood.mat";

        /// <summary>Landings found by <see cref="BuildIslandNetwork"/>, by island object name.</summary>
        private static readonly Dictionary<string, Vector3> NetworkLandings = new Dictionary<string, Vector3>();

        /// <summary>
        /// Which network every NavMesh triangle of an island belongs to, by island name. The setup's
        /// "can the player walk from here to there" test uses it as well as the NavMesh path: paths
        /// over the new links are not always found while editing, and the camps of Whispering Pines
        /// all ended up on the beach.
        /// </summary>
        private class IslandNet
        {
            public readonly List<Vector3> centres = new List<Vector3>();
            public readonly List<int> ids = new List<int>();
            public readonly Dictionary<long, List<int>> grid = new Dictionary<long, List<int>>();
        }

        private static readonly Dictionary<string, IslandNet> IslandNets = new Dictionary<string, IslandNet>();

        /// <summary>True if both points are on the same ladder network of an island (or the same piece of it).</summary>
        private static bool SameNetwork(Vector3 a, Vector3 b)
        {
            foreach (KeyValuePair<string, IslandNet> kv in IslandNets)
            {
                int na = NetworkOf(kv.Value, a);
                if (na == int.MinValue)
                    continue;
                return na == NetworkOf(kv.Value, b);
            }
            return false;
        }

        private static int NetworkOf(IslandNet net, Vector3 p)
        {
            int best = int.MinValue;
            float bestD = float.MaxValue;
            foreach (int i in Near(net.grid, p, 2f, 1))
            {
                Vector3 c = net.centres[i];
                if (Mathf.Abs(c.y - p.y) > 1.5f)
                    continue;
                float d = Flat(c - p).sqrMagnitude;
                if (d < bestD && d <= 2.5f * 2.5f)
                {
                    bestD = d;
                    best = net.ids[i];
                }
            }
            return best;
        }

        private struct EdgePoint
        {
            public Vector3 p;
            public int comp;
        }

        private struct LadderCandidate
        {
            public int low, high;   // terrace (group) ids
            public Vector3 a, b;    // lower and upper NavMesh edge points
            public float score;
        }

        /// <summary>
        /// Joins the island's terraces with ladders and returns where the raft should land
        /// (null if the island has no NavMesh). <paramref name="approachFrom"/> is where the raft
        /// comes from.
        /// </summary>
        private static Vector3? BuildIslandNetwork(GameObject island, Bounds area, Vector3 approachFrom, StringBuilder log)
        {
            if (island == null)
                return null;
            Physics.SyncTransforms();
            float waterY = WaterLevel();
            Transform climbs = Child(island.transform, "MistIsles_Climbs");
            ClearChildren(climbs);

            // ---- 1. the island's NavMesh triangles, welded across tile borders
            NavMeshTriangulation nav = NavMesh.CalculateTriangulation();
            Vector3[] V = nav.vertices;
            int[] I = nav.indices;
            var tris = new List<int>();
            for (int t = 0; t + 2 < I.Length; t += 3)
            {
                Vector3 c = (V[I[t]] + V[I[t + 1]] + V[I[t + 2]]) / 3f;
                if (c.x >= area.min.x && c.x <= area.max.x && c.z >= area.min.z && c.z <= area.max.z && c.y >= area.min.y && c.y <= area.max.y)
                    tris.Add(t);
            }
            if (tris.Count == 0)
            {
                log.AppendLine($"  {island.name}: no NavMesh found; no ladders, landing not changed.");
                return null;
            }

            var canonOf = new Dictionary<int, int>();
            var buckets = new Dictionary<long, List<int>>();
            var canonPos = new List<Vector3>();
            int Canon(int vi)
            {
                if (canonOf.TryGetValue(vi, out int id))
                    return id;
                Vector3 p = V[vi];
                long key = ((long)Mathf.RoundToInt(p.x * 20f) << 32) ^ (uint)Mathf.RoundToInt(p.z * 20f);
                if (!buckets.TryGetValue(key, out List<int> list))
                    buckets[key] = list = new List<int>();
                foreach (int other in list)
                    if (Mathf.Abs(canonPos[other].y - p.y) < 0.6f)
                    {
                        canonOf[vi] = other;
                        return other;
                    }
                id = canonPos.Count;
                canonPos.Add(p);
                list.Add(id);
                canonOf[vi] = id;
                return id;
            }

            int n = tris.Count;
            var triParent = Enumerable.Range(0, n).ToArray();
            var tv = new int[n * 3];
            var firstTri = new Dictionary<int, int>();
            for (int k = 0; k < n; k++)
                for (int j = 0; j < 3; j++)
                {
                    int c = Canon(I[tris[k] + j]);
                    tv[k * 3 + j] = c;
                    if (firstTri.TryGetValue(c, out int other))
                        SetUnion(triParent, k, other);
                    else
                        firstTri[c] = k;
                }

            // pieces of NavMesh (components)
            var compOfRoot = new Dictionary<int, int>();
            var triComp = new int[n];
            var compArea = new List<float>();
            for (int k = 0; k < n; k++)
            {
                int r = SetRoot(triParent, k);
                if (!compOfRoot.TryGetValue(r, out int comp))
                {
                    comp = compArea.Count;
                    compOfRoot[r] = comp;
                    compArea.Add(0f);
                }
                triComp[k] = comp;
                Vector3 a = canonPos[tv[k * 3]], b = canonPos[tv[k * 3 + 1]], c = canonPos[tv[k * 3 + 2]];
                compArea[comp] += Mathf.Abs((b.x - a.x) * (c.z - a.z) - (c.x - a.x) * (b.z - a.z)) * 0.5f;
            }
            int comps = compArea.Count;

            // ---- outline of every piece, sampled every half metre
            var edgeUse = new Dictionary<long, int>();
            for (int k = 0; k < n; k++)
                for (int j = 0; j < 3; j++)
                {
                    long e = EdgeKey(tv[k * 3 + j], tv[k * 3 + (j + 1) % 3]);
                    edgeUse[e] = edgeUse.TryGetValue(e, out int u) ? u + 1 : 1;
                }
            var points = new List<EdgePoint>();
            for (int k = 0; k < n; k++)
                for (int j = 0; j < 3; j++)
                {
                    int v0 = tv[k * 3 + j], v1 = tv[k * 3 + (j + 1) % 3];
                    if (edgeUse[EdgeKey(v0, v1)] != 1)
                        continue;
                    Vector3 a = canonPos[v0], b = canonPos[v1];
                    int steps = Mathf.Max(1, Mathf.CeilToInt(Flat(b - a).magnitude / 0.5f));
                    for (int s = 0; s < steps; s++)
                        points.Add(new EdgePoint { p = Vector3.Lerp(a, b, s / (float)steps), comp = triComp[k] });
                }
            var grid = new Dictionary<long, List<int>>();
            for (int i = 0; i < points.Count; i++)
            {
                long key = Cell(points[i].p, 2f);
                if (!grid.TryGetValue(key, out List<int> l))
                    grid[key] = l = new List<int>();
                l.Add(i);
            }

            // ---- 2a. pieces a step or a jump apart are one terrace
            var steps2 = new Dictionary<long, (float score, Vector3 a, Vector3 b)>();
            for (int i = 0; i < points.Count; i++)
            {
                EdgePoint q = points[i];
                foreach (int j in Near(grid, q.p, 2f, 1))
                {
                    EdgePoint r = points[j];
                    if (r.comp <= q.comp)
                        continue;
                    float d = Flat(r.p - q.p).magnitude;
                    float dy = Mathf.Abs(r.p.y - q.p.y);
                    if (d > StepGap || dy > StepRise)
                        continue;
                    long key = ((long)q.comp << 32) | (uint)r.comp;
                    float score = dy + d * 0.3f;
                    if (!steps2.TryGetValue(key, out var best) || score < best.score)
                        steps2[key] = (score, q.p, r.p);
                }
            }
            var groupParent = Enumerable.Range(0, comps).ToArray();
            foreach (long key in steps2.Keys)
                SetUnion(groupParent, (int)(key >> 32), (int)(key & 0xffffffff));
            var groupArea = new Dictionary<int, float>();
            for (int c = 0; c < comps; c++)
            {
                int g = SetRoot(groupParent, c);
                groupArea[g] = (groupArea.TryGetValue(g, out float a) ? a : 0f) + compArea[c];
            }
            bool Big(int comp) => groupArea[SetRoot(groupParent, comp)] >= MinTerraceArea;

            // ---- 2b. ladder spots: an edge of one terrace right below an edge of a higher one
            var perPair = new Dictionary<long, List<LadderCandidate>>();
            for (int i = 0; i < points.Count; i++)
            {
                EdgePoint q = points[i];
                if (!Big(q.comp))
                    continue;
                int gq = SetRoot(groupParent, q.comp);
                foreach (int j in Near(grid, q.p, 2f, 3))
                {
                    EdgePoint r = points[j];
                    float rise = r.p.y - q.p.y;
                    if (rise <= StepRise || rise > MaxLadderRise || !Big(r.comp))
                        continue;
                    int gr = SetRoot(groupParent, r.comp);
                    if (gr == gq)
                        continue;
                    float gap = Flat(r.p - q.p).magnitude;
                    if (gap > Mathf.Min(6f, 1.2f + 0.45f * rise))
                        continue;
                    long key = gq < gr ? ((long)gq << 32) | (uint)gr : ((long)gr << 32) | (uint)gq;
                    if (!perPair.TryGetValue(key, out List<LadderCandidate> list))
                        perPair[key] = list = new List<LadderCandidate>();
                    list.Add(new LadderCandidate { low = gq, high = gr, a = q.p, b = r.p, score = rise + gap * 1.5f });
                }
            }
            var candidates = new List<LadderCandidate>();
            foreach (List<LadderCandidate> list in perPair.Values)
            {
                // the best few spots of each pair of terraces, at least 2 m apart
                var kept = new List<LadderCandidate>();
                foreach (LadderCandidate c in list.OrderBy(c => c.score))
                {
                    if (kept.Any(k => Flat(k.a - c.a).magnitude < 2f))
                        continue;
                    kept.Add(c);
                    if (kept.Count >= 10)
                        break;
                }
                candidates.AddRange(kept);
            }

            // ---- 2c. cheapest set of ladders that joins the terraces (only spots with room to climb)
            var netParent = new Dictionary<int, int>();
            int NetRoot(int g)
            {
                if (!netParent.ContainsKey(g))
                    netParent[g] = g;
                while (netParent[g] != g)
                {
                    netParent[g] = netParent[netParent[g]];
                    g = netParent[g];
                }
                return g;
            }
            var planned = new List<(int group, (Vector3 bottom, Vector3 upper, Vector3 top, Vector3 foot, Vector3 head) l)>();
            int rejected = 0;
            foreach (LadderCandidate c in candidates.OrderBy(c => c.score))
            {
                int ra = NetRoot(c.low), rb = NetRoot(c.high);
                if (ra == rb)
                    continue;
                if (!PlanLadder(c.a, c.b, out var ladder))
                {
                    rejected++;
                    continue;
                }
                netParent[ra] = rb;
                planned.Add((c.low, ladder));
            }

            // the joined network with the most ground is the island
            var netArea = new Dictionary<int, float>();
            foreach (var kv in groupArea)
            {
                if (kv.Value < MinTerraceArea)
                    continue;
                int r = NetRoot(kv.Key);
                netArea[r] = (netArea.TryGetValue(r, out float a) ? a : 0f) + kv.Value;
            }
            if (netArea.Count == 0)
            {
                log.AppendLine($"  {island.name}: its NavMesh pieces are all tiny; no ladders, landing not changed.");
                return null;
            }
            int main = netArea.OrderByDescending(kv => kv.Value).First().Key;
            bool InMain(int comp)
            {
                int g = SetRoot(groupParent, comp);
                return groupArea[g] >= MinTerraceArea && NetRoot(g) == main;
            }
            // keep only the ladders of the main network (others join pieces that stay cut off)
            var ladders = planned.Where(x => NetRoot(x.group) == main).Select(x => x.l).ToList();

            // remember which network each triangle is on (for the setup's reachability test)
            var islandNet = new IslandNet();
            for (int k = 0; k < n; k++)
            {
                int g = SetRoot(groupParent, triComp[k]);
                Vector3 centre = (canonPos[tv[k * 3]] + canonPos[tv[k * 3 + 1]] + canonPos[tv[k * 3 + 2]]) / 3f;
                long cell = Cell(centre, 2f);
                if (!islandNet.grid.TryGetValue(cell, out List<int> l))
                    islandNet.grid[cell] = l = new List<int>();
                l.Add(islandNet.centres.Count);
                islandNet.centres.Add(centre);
                // terraces on the main network share its id; anything else only reaches its own terrace
                islandNet.ids.Add(groupArea[g] >= MinTerraceArea && NetRoot(g) == main ? int.MaxValue : g);
            }
            IslandNets[island.name] = islandNet;

            // ---- 3. ladders and links in the scene
            Material wood = LadderMaterial();
            int index = 0;
            foreach (var l in ladders)
            {
                var go = new GameObject($"Ladder_{++index:00}");
                Undo.RegisterCreatedObjectUndo(go, "Ladder");
                go.transform.SetParent(climbs, false);
                go.transform.position = l.bottom;
                go.AddComponent<ClimbSpot>().Configure(l.bottom, l.upper, l.top, l.foot, l.head, wood);
                AddLink(go, l.bottom, l.top, ClimbSpot.LinkArea);
            }
            int stepLinks = 0;
            foreach (var kv in steps2)
            {
                int ca = (int)(kv.Key >> 32), cb = (int)(kv.Key & 0xffffffff);
                if (!InMain(ca) || !InMain(cb))
                    continue;
                var go = new GameObject($"Step_{++stepLinks:00}");
                Undo.RegisterCreatedObjectUndo(go, "Step");
                go.transform.SetParent(climbs, false);
                go.transform.position = kv.Value.a;
                AddLink(go, kv.Value.a, kv.Value.b, 0);
            }

            // ---- 4. the landing: low ground of the network beside open water, nearest the raft's way in
            Vector3? landing = null;
            float bestScore = float.MaxValue;
            // low ground of the network (triangle centres: beaches can run on under the sea,
            // so their outline is not always at the water line)
            var shoreCandidates = new List<Vector3>();
            for (int k = 0; k < n; k++)
            {
                Vector3 centre = (canonPos[tv[k * 3]] + canonPos[tv[k * 3 + 1]] + canonPos[tv[k * 3 + 2]]) / 3f;
                float height = centre.y - waterY;
                if (height >= 0.1f && height <= 2.3f && InMain(triComp[k]))
                    shoreCandidates.Add(centre);
            }
            // nearest first: the score is never below the distance, so stop once that is worse
            foreach (Vector3 p in shoreCandidates.OrderBy(p => Flat(p - approachFrom).sqrMagnitude))
            {
                float distance = Flat(p - approachFrom).magnitude;
                if (distance >= bestScore)
                    break;
                var q = new EdgePoint { p = p };
                float height = q.p.y - waterY;
                float offshore = OpenWaterBeside(q.p, waterY);
                if (offshore < 0f)
                    continue;
                float score = distance + offshore * 2f + height * 3f;
                if (score < bestScore)
                {
                    bestScore = score;
                    landing = q.p;
                }
            }
            if (landing != null && NavMesh.SamplePosition(landing.Value, out NavMeshHit onMesh, 1f, NavMesh.AllAreas))
                landing = onMesh.position;

            float mainArea = netArea[main];
            float total = groupArea.Values.Sum();
            log.AppendLine($"  {island.name}: walkable ground in {comps} pieces; {ladders.Count} ladders and {stepLinks} step links join " +
                           $"{mainArea:0} of {total:0} m² into one network ({rejected} ladder spots skipped: no room to climb).");
            if (landing != null)
            {
                NetworkLandings[island.name] = landing.Value + Vector3.up * 0.1f;
                log.AppendLine($"  {island.name}: raft landing on low ground at {landing.Value} ({landing.Value.y - waterY:0.0} m above the sea).");
                return landing.Value + Vector3.up * 0.1f;
            }
            log.AppendLine($"  WARNING: {island.name} has no low ground beside open water on its network; the landing was not changed.");
            return null;
        }

        /// <summary>
        /// The ladder between a lower edge point <paramref name="a"/> and an upper one
        /// <paramref name="b"/>, if the player has room to climb it (no rock in the way of the body
        /// along the ladder and over the edge).
        /// </summary>
        private static bool PlanLadder(Vector3 a, Vector3 b, out (Vector3 bottom, Vector3 upper, Vector3 top, Vector3 foot, Vector3 head) ladder)
        {
            ladder = default;
            Vector3 face = Flat(b - a);
            float run = face.magnitude;
            if (run > 0.05f)
                face /= run;
            else
            {
                // straight above each other: face the nearest rock
                face = Vector3.forward;
                float bestDist = float.MaxValue;
                for (int i = 0; i < 8; i++)
                {
                    Vector3 d = Quaternion.Euler(0f, i * 45f, 0f) * Vector3.forward;
                    if (Physics.Raycast(a + Vector3.up * 1f, d, out RaycastHit hit, 2f, SolidMask, QueryTriggerInteraction.Ignore) && hit.distance < bestDist)
                    {
                        bestDist = hit.distance;
                        face = d;
                    }
                }
            }

            const float radius = 0.22f;
            foreach (float back in new[] { 0f, 0.35f })
            {
                Vector3 bottom = a - face * back;
                if (!NavMesh.SamplePosition(bottom, out NavMeshHit standHit, 0.6f, NavMesh.AllAreas))
                    continue;
                bottom = standHit.position;
                // the ladder leans from just in front of the player up to the cliff's edge
                Vector3 foot = new Vector3(bottom.x, a.y, bottom.z) + face * 0.38f;
                Vector3 edgeXZ = Flat(b) - face * 0.45f;
                if (Vector3.Dot(edgeXZ - Flat(foot), face) < 0.05f)
                    edgeXZ = Flat(foot) + face * 0.05f;
                Vector3 head = new Vector3(edgeXZ.x, b.y + 0.35f, edgeXZ.z);
                Vector3 upper = head - face * 0.38f + Vector3.up * 0.1f;
                upper.y = b.y + 0.15f;

                bool clear = true;
                // the body (feet +0.5 to +1.6 m) along the ladder, then over the edge
                for (int s = 0; s <= 6 && clear; s++)
                {
                    Vector3 p = Vector3.Lerp(bottom, upper, s / 6f);
                    if (Physics.CheckCapsule(p + Vector3.up * 0.5f, p + Vector3.up * 1.6f, radius, SolidMask, QueryTriggerInteraction.Ignore))
                        clear = false;
                }
                for (int s = 1; s <= 4 && clear; s++)
                {
                    Vector3 p = Vector3.Lerp(upper, b, s / 4f);
                    if (Physics.CheckCapsule(p + Vector3.up * 0.5f, p + Vector3.up * 1.6f, radius, SolidMask, QueryTriggerInteraction.Ignore))
                        clear = false;
                }
                if (!clear)
                    continue;
                ladder = (bottom + Vector3.up * 0.02f, upper, b + Vector3.up * 0.02f, foot, head);
                return true;
            }
            return false;
        }

        private static int SolidMask => ~((1 << WaterLayer) | (1 << IgnoreRaycastLayer) | (1 << UILayer));

        /// <summary>
        /// How far out from this shore point the raft finds open water (a spot with nothing sticking
        /// out of the sea and room for the whole raft further out), or -1 if there is none within 6 m.
        /// </summary>
        private static float OpenWaterBeside(Vector3 shore, float waterY)
        {
            float best = -1f;
            for (int i = 0; i < 12; i++)
            {
                Vector3 d = Quaternion.Euler(0f, i * 30f, 0f) * Vector3.forward;
                for (float k = 2f; k <= 6f; k += 0.5f)
                {
                    Vector3 p = shore + d * k;
                    if (!RaftColumnClear(p, waterY))
                        continue;
                    bool room = true;
                    for (float extra = 1.5f; extra <= 4.5f && room; extra += 1.5f)
                        room = RaftColumnClear(p + d * extra, waterY);
                    if (room && (best < 0f || k < best))
                        best = k;
                    break;
                }
            }
            return best;
        }

        /// <summary>Nothing solid between 0.45 m and 2.6 m above the sea here (the raft's own test).</summary>
        private static bool RaftColumnClear(Vector3 p, float waterY)
        {
            float bottom = waterY + 0.45f, top = waterY + 2.6f;
            var centre = new Vector3(p.x, (bottom + top) * 0.5f, p.z);
            foreach (Collider c in Physics.OverlapBox(centre, new Vector3(0.6f, (top - bottom) * 0.5f, 0.6f), Quaternion.identity, SolidMask, QueryTriggerInteraction.Ignore))
                if (c.gameObject.name != "Ocean" && !c.CompareTag("Player") && !UnderMistIsles(c.transform))
                    return false;
            return !Physics.Raycast(new Vector3(p.x, top, p.z), Vector3.down, top - bottom, SolidMask, QueryTriggerInteraction.Ignore);
        }

        private static void AddLink(GameObject go, Vector3 from, Vector3 to, int area)
        {
            var link = go.AddComponent<NavMeshLink>();
            link.startPoint = go.transform.InverseTransformPoint(from);
            link.endPoint = go.transform.InverseTransformPoint(to);
            link.width = 0.6f;
            link.bidirectional = true;
            link.area = area;
            link.UpdateLink();
        }

        private static Material LadderMaterial()
        {
            Material mat = LitMaterial("Ladder_Wood", new Color(0.47f, 0.32f, 0.19f), Color.black);
            mat.SetFloat("_Smoothness", 0.15f);
            EditorUtility.SetDirty(mat);
            return mat;
        }

        /// <summary>True if <paramref name="p"/> is joined (over the NavMesh and its links) to <paramref name="to"/>.</summary>
        private static bool OnNetwork(Vector3 p, Vector3 to)
        {
            Vector3? a = NearestNavMeshPoint(p, 3f);
            Vector3? b = NearestNavMeshPoint(to, 3f);
            return a != null && b != null && Reachable(a.Value, b.Value);
        }

        private static long EdgeKey(int a, int b) => a < b ? ((long)a << 32) | (uint)b : ((long)b << 32) | (uint)a;

        private static long Cell(Vector3 p, float size) => ((long)Mathf.FloorToInt(p.x / size) << 32) ^ (uint)Mathf.FloorToInt(p.z / size);

        private static IEnumerable<int> Near(Dictionary<long, List<int>> grid, Vector3 p, float size, int cells)
        {
            int cx = Mathf.FloorToInt(p.x / size), cz = Mathf.FloorToInt(p.z / size);
            for (int dx = -cells; dx <= cells; dx++)
                for (int dz = -cells; dz <= cells; dz++)
                    if (grid.TryGetValue(((long)(cx + dx) << 32) ^ (uint)(cz + dz), out List<int> l))
                        foreach (int i in l)
                            yield return i;
        }

        private static int SetRoot(int[] parent, int x)
        {
            while (parent[x] != x)
            {
                parent[x] = parent[parent[x]];
                x = parent[x];
            }
            return x;
        }

        private static void SetUnion(int[] parent, int a, int b)
        {
            a = SetRoot(parent, a);
            b = SetRoot(parent, b);
            if (a != b)
                parent[a] = b;
        }
    }
}
