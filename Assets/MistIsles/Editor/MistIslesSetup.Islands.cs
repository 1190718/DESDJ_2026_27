using System.Collections.Generic;
using System.Linq;
using System.Text;
using MistIsles.Bosses.Kraken;
using MistIsles.Core;
using MistIsles.Guardian;
using MistIsles.Enemies;
using MistIsles.Rules;
using MistIsles.World;
using Unity.AI.Navigation;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.AI;
using UnityEngine.Rendering;

namespace MistIsles.EditorTools
{
    /// <summary>
    /// Islands 2 and 3, built the same way as Still Shore (camps, hidden fragment, card, mist,
    /// guardian, NavMesh), plus what makes each one different:
    ///   Whispering Pines (Island_02): blind creatures that hunt by sound, the Echo Warden and
    ///     four echo stones around its arena, a raft on to Drowned Isle.
    ///   Drowned Isle (Island_03): puddles all over the island and shallow water along one
    ///     coast, where the Kraken waits offshore.
    /// Both islands use the "Hard" creature difficulty (faster, longer chases, instant counter-attack)
    /// and stay closed by a wall of mist until the island before them is free.
    /// "Spread Islands Apart" moves Island_02 and Island_03 further out to sea (once).
    /// </summary>
    public static partial class MistIslesSetup
    {
        private const string PinesRulePath = Gen + "/Rules/WhisperingPines_Rule.asset";
        private const string DrownedRulePath = Gen + "/Rules/DrownedIsle_Rule.asset";
        private const string EchoWardenPrefabPath = Gen + "/Prefabs/EchoWarden.prefab";
        private const string KrakenPrefabPath = Root + "/Bosses/Kraken/Prefabs/Kraken_Boss.prefab";
        private const string PuddleMaterialPath = Gen + "/Materials/Puddle.mat";
        private const string StoneMaterialPath = Gen + "/Materials/EchoStone.mat";
        private const string StoneBandMaterialPath = Gen + "/Materials/EchoStoneBand.mat";
        private const string MistBankMaterialPath = Gen + "/Materials/MistBank.mat";
        private const string SpreadMarker = "MistIsles_Spread";
        private const string Island2Landing = "MistIsles_Island2_Landing";
        private const string Island3Landing = "MistIsles_Island3_Landing";

        // ================================================================== assets

        private static void BuildIslandAssets()
        {
            BuildPinesRule();
            BuildDrownedRule();
            PuddleMaterial();
            MistBankMaterial();
            LitMaterial("EchoStone", Hex("6E7377"), Color.black);
            LitMaterial("EchoStoneBand", Hex("2B3A40"), Hex("3FE0C8") * 0.6f);
            BuildEchoWardenPrefab();
        }

        private static IslandRule BuildPinesRule()
        {
            var rule = AssetDatabase.LoadAssetAtPath<WhisperingPinesRule>(PinesRulePath);
            if (rule == null)
            {
                rule = ScriptableObject.CreateInstance<WhisperingPinesRule>();
                AssetDatabase.CreateAsset(rule, PinesRulePath);
            }
            rule.Configure(
                "Whispering Pines: they find you only by the noise you make",
                "The creatures never look at you... they turn their heads when you run or swing.",
                "The hidden rule: on Whispering Pines the creatures are blind. They hunt the noise you make. Walk softly!");
            rule.SetDifficulty(CreatureDifficulty.Hard);
            EditorUtility.SetDirty(rule);
            return rule;
        }

        private static IslandRule BuildDrownedRule()
        {
            var rule = AssetDatabase.LoadAssetAtPath<DrownedIsleRule>(DrownedRulePath);
            if (rule == null)
            {
                rule = ScriptableObject.CreateInstance<DrownedIsleRule>();
                AssetDatabase.CreateAsset(rule, DrownedRulePath);
            }
            rule.Configure(
                "Drowned Isle: the water protects you",
                "The creatures stop at the edge of every puddle... why won't they follow you in?",
                "The hidden rule: on Drowned Isle nothing can hurt you while you stand in water. Even the Kraken.");
            rule.SetDifficulty(CreatureDifficulty.Hard);
            EditorUtility.SetDirty(rule);
            return rule;
        }

        private static Material PuddleMaterial()
        {
            var mat = AssetDatabase.LoadAssetAtPath<Material>(PuddleMaterialPath);
            if (mat == null)
            {
                mat = new Material(Shader.Find("Universal Render Pipeline/Lit"));
                AssetDatabase.CreateAsset(mat, PuddleMaterialPath);
            }
            // URP Lit, transparent alpha blend
            mat.SetFloat("_Surface", 1f);
            mat.SetFloat("_Blend", 0f);
            mat.SetFloat("_SrcBlend", (float)BlendMode.SrcAlpha);
            mat.SetFloat("_DstBlend", (float)BlendMode.OneMinusSrcAlpha);
            mat.SetFloat("_ZWrite", 0f);
            mat.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");
            mat.renderQueue = (int)RenderQueue.Transparent;
            mat.SetOverrideTag("RenderType", "Transparent");
            mat.SetColor("_BaseColor", new Color(0.22f, 0.45f, 0.55f, 0.72f));
            mat.SetFloat("_Smoothness", 0.95f);
            mat.SetFloat("_Metallic", 0.1f);
            mat.EnableKeyword("_EMISSION");
            mat.SetColor("_EmissionColor", new Color(0.05f, 0.18f, 0.2f));
            EditorUtility.SetDirty(mat);
            return mat;
        }

        /// <summary>Unlit, alpha-blended (same shader as the sword slash): the drifting mist banks.</summary>
        private static Material MistBankMaterial()
        {
            var mat = AssetDatabase.LoadAssetAtPath<Material>(MistBankMaterialPath);
            if (mat == null)
            {
                EnsureFolder(Gen + "/Materials");
                mat = new Material(Shader.Find("Sprites/Default"));
                AssetDatabase.CreateAsset(mat, MistBankMaterialPath);
            }
            mat.color = Color.white;
            mat.renderQueue = (int)RenderQueue.Transparent + 10;
            EditorUtility.SetDirty(mat);
            return mat;
        }

        /// <summary>
        /// The Echo Warden: the turtle mob, three times bigger, with the guardian brain instead of
        /// the mob brain. Its minions are slimes.
        /// </summary>
        private static void BuildEchoWardenPrefab()
        {
            var turtle = AssetDatabase.LoadAssetAtPath<GameObject>(TurtlePrefabPath);
            var slime = AssetDatabase.LoadAssetAtPath<GameObject>(SlimePrefabPath);
            if (turtle == null)
            {
                Debug.LogWarning("[Mist Isles] Mob_TurtleShell prefab missing: the Echo Warden was not built.");
                return;
            }
            var root = (GameObject)PrefabUtility.InstantiatePrefab(turtle);
            PrefabUtility.UnpackPrefabInstance(root, PrefabUnpackMode.Completely, InteractionMode.AutomatedAction);
            root.name = "EchoWarden";

            foreach (EnemyBrain b in root.GetComponentsInChildren<EnemyBrain>(true))
                Object.DestroyImmediate(b);
            foreach (MobGrounding g in root.GetComponentsInChildren<MobGrounding>(true))
                Object.DestroyImmediate(g);
            foreach (Collider c in root.GetComponents<Collider>())
                Object.DestroyImmediate(c);

            const float scale = 3.2f;
            for (int i = 0; i < root.transform.childCount; i++)
                root.transform.GetChild(i).localScale *= scale;

            NavMeshAgent agent = root.GetComponent<NavMeshAgent>();
            if (agent == null)
                agent = root.AddComponent<NavMeshAgent>();
            agent.radius = 1.2f;
            agent.height = 3f;
            agent.speed = 3f;
            agent.angularSpeed = 300f;
            agent.acceleration = 14f;
            agent.stoppingDistance = 1.5f;

            CapsuleCollider col = root.AddComponent<CapsuleCollider>();
            col.radius = 1.2f;
            col.height = 3.4f;
            col.center = new Vector3(0f, 1.7f, 0f);

            // the unpacked copy can lose the turtle's controller: give the model it back
            Animator anim = root.GetComponentInChildren<Animator>(true);
            if (anim != null && anim.runtimeAnimatorController == null)
                anim.runtimeAnimatorController = AssetDatabase.LoadAssetAtPath<RuntimeAnimatorController>(Gen + "/Animators/Mob_TurtleShell.controller");

            Health health = root.GetComponent<Health>();
            if (health == null)
                health = root.AddComponent<Health>();
            SetField(health, "maxHealth", 150);
            EchoGuardian guardian = root.AddComponent<EchoGuardian>();
            SetField(guardian, "minionPrefab", slime);
            SetField(guardian, "rule", AssetDatabase.LoadAssetAtPath<IslandRule>(PinesRulePath));

            PrefabUtility.SaveAsPrefabAsset(root, EchoWardenPrefabPath);
            Object.DestroyImmediate(root);
        }

        // ================================================================== menus

        [MenuItem("Tools/Mist Isles/Set Up All Islands In Open Scene", priority = 0)]
        public static void SetUpAllIslands()
        {
            var log = new StringBuilder("[Mist Isles] All islands:\n");
            BuildAssets();
            SpreadIslands(log);
            Debug.Log(log.ToString());
            SetUpStillShore();
            SetUpWhisperingPines();
            SetUpDrownedIsle();
            Debug.Log("[Mist Isles] All three islands are set up. Save the scene (Ctrl+S) and press Play.");
        }

        [MenuItem("Tools/Mist Isles/Spread Islands Apart", priority = 10)]
        public static void SpreadIslandsMenu()
        {
            var log = new StringBuilder("[Mist Isles] Spread islands:\n");
            SpreadIslands(log);
            log.AppendLine("Run 'Set Up All Islands' afterwards so rafts, NavMeshes and landings follow the new positions.");
            Debug.Log(log.ToString());
        }

        [MenuItem("Tools/Mist Isles/4. Set Up Whispering Pines (Island 2) In Open Scene", priority = 4)]
        public static void SetUpWhisperingPines()
        {
            if (AssetDatabase.LoadAssetAtPath<GameObject>(EchoWardenPrefabPath) == null || AssetDatabase.LoadAssetAtPath<IslandRule>(PinesRulePath) == null)
                BuildAssets();
            var spec = new IslandSpec
            {
                objectName = "Island_02",
                displayName = "Whispering Pines",
                navLabel = "WhisperingPines",
                rule = AssetDatabase.LoadAssetAtPath<IslandRule>(PinesRulePath),
                previousObject = "Island_01",
                arrivalLanding = Island2Landing,
                nextObject = "Island_03",
                nextName = "Drowned Isle",
                nextLanding = Island3Landing,
                campSpacing = 8f,
            };
            var slime = AssetDatabase.LoadAssetAtPath<GameObject>(SlimePrefabPath);
            var turtle = AssetDatabase.LoadAssetAtPath<GameObject>(TurtlePrefabPath);
            var crab = AssetDatabase.LoadAssetAtPath<GameObject>(CrabPrefabPath);
            spec.camps = new[]
            {
                ("Pine Hollow", new[] { slime, slime, turtle }),
                ("Fallen Log", new[] { turtle, crab, slime }),
                ("Mossy Stones", new[] { slime, turtle, crab }),
                ("Owl Rock", new[] { crab, slime, turtle }),
            };
            spec.ambush = new[] { turtle, slime, crab, slime };
            spec.card = card => SetUpRuleCard(card,
                "The cartographer's card asks:\nWhat hidden rule governs Whispering Pines?",
                new[] { "The creatures only move when you move", "The creatures fear the pine trees", "The creatures find you only by the noise you make", "The creatures only attack in the dark" }, 2,
                "Watch where the creatures go when you run... and when you creep.",
                "Write down the law that governs Whispering Pines. A wrong rule angers the mist.",
                new[] { "The pine trees", "The creatures", "The wind" }, 1,
                new[] { "find you", "heal", "move", "turn invisible" }, 0,
                new[] { "only when you stand still", "only by the noise you make", "only near the water", "only at night" }, 1);
            spec.guardian = PlaceEchoWarden;
            SetUpIsland(spec);
        }

        [MenuItem("Tools/Mist Isles/5. Set Up Drowned Isle (Island 3) In Open Scene", priority = 5)]
        public static void SetUpDrownedIsle()
        {
            if (AssetDatabase.LoadAssetAtPath<IslandRule>(DrownedRulePath) == null)
                BuildAssets();
            if (AssetDatabase.LoadAssetAtPath<GameObject>(KrakenPrefabPath) == null)
            {
                EditorUtility.DisplayDialog("Mist Isles", "Kraken_Boss.prefab is missing. Run Tools > Mist Isles > Kraken > Setup Kraken Assets first.", "OK");
                return;
            }
            var spec = new IslandSpec
            {
                objectName = "Island_03",
                displayName = "Drowned Isle",
                navLabel = "DrownedIsle",
                rule = AssetDatabase.LoadAssetAtPath<IslandRule>(DrownedRulePath),
                previousObject = "Island_02",
                arrivalLanding = Island3Landing,
                campSpacing = 8f,
            };
            var slime = AssetDatabase.LoadAssetAtPath<GameObject>(SlimePrefabPath);
            var turtle = AssetDatabase.LoadAssetAtPath<GameObject>(TurtlePrefabPath);
            var crab = AssetDatabase.LoadAssetAtPath<GameObject>(CrabPrefabPath);
            spec.camps = new[]
            {
                ("Tide Flats", new[] { crab, crab, slime, turtle }),
                ("Sunken Hut", new[] { turtle, slime, turtle, crab }),
                ("Kelp Rocks", new[] { slime, crab, turtle, slime }),
                ("Old Wreck", new[] { turtle, crab, slime, crab }),
            };
            spec.ambush = new[] { turtle, crab, turtle, slime };
            spec.card = card => SetUpRuleCard(card,
                "The cartographer's card asks:\nWhat hidden rule governs Drowned Isle?",
                new[] { "The creatures cannot swim", "The water protects you from harm", "The creatures only attack near the trees", "The puddles heal you" }, 1,
                "Where did the creatures refuse to follow you?",
                "Write down the law that governs Drowned Isle. A wrong rule angers the mist.",
                new[] { "The water", "The creatures", "The tide" }, 0,
                new[] { "hurts you", "protects you", "heals you", "slows you" }, 1,
                new[] { "only at night", "whenever you stand in it", "only when you attack", "only near the trees" }, 1);
            spec.guardian = PlaceKraken;
            spec.extras = AddPuddles;
            SetUpIsland(spec);
        }

        // ================================================================== shared island setup

        private class IslandSpec
        {
            public string objectName, displayName, navLabel;
            public IslandRule rule;
            public string previousObject, arrivalLanding;
            public string nextObject, nextName, nextLanding;
            public (string, GameObject[])[] camps;
            public GameObject[] ambush;
            public float campSpacing = 7f;
            public System.Action<Checkpoint> card;
            /// <summary>Places the guardian; returns it and the arena position.</summary>
            public System.Func<IslandContext, (IslandGuardian, Vector3)> guardian;
            public System.Action<IslandContext> extras;
        }

        private class IslandContext
        {
            public GameObject island;
            public Bounds area;
            public Vector3 start, anchor, arena;
            public float waterY;
            public List<Vector3> walkable;
            public List<Vector3> camps = new List<Vector3>();
            public Vector3 coastDirection;
            public Vector3 coastPoint;
            public StringBuilder log;
        }

        private static void SetUpIsland(IslandSpec spec)
        {
            GameObject island = GameObject.Find(spec.objectName);
            GameObject player = GameObject.FindGameObjectWithTag("Player");
            Checkpoint card = island != null ? island.GetComponentInChildren<Checkpoint>(true) : null;
            if (island == null || player == null || card == null)
            {
                EditorUtility.DisplayDialog("Mist Isles", $"Open GameScene first. {spec.objectName} (with its Checkpoint) and the Player must exist.", "OK");
                return;
            }
            var log = new StringBuilder($"[Mist Isles] {spec.displayName} setup:\n");
            var ctx = new IslandContext { island = island, log = log, waterY = WaterLevel() };

            EnsureColliders(island, log);
            Physics.SyncTransforms();
            ctx.area = IslandBounds(island);
            BakeNavMesh(island, ctx.area, log, spec.navLabel);
            spec.card?.Invoke(card);

            // where the player arrives: the landing of the raft that sails here
            GameObject previous = GameObject.Find(spec.previousObject);
            Transform landing = previous != null ? previous.transform.Find(spec.arrivalLanding) : null;
            Vector3 cardPoint = NearestNavMeshPoint(card.transform.position, 40f) ?? card.transform.position;
            ctx.start = landing != null ? NearestNavMeshPoint(landing.position, 8f) ?? landing.position : cardPoint;
            ctx.anchor = cardPoint;
            if (landing == null)
                log.AppendLine($"  WARNING: no '{spec.arrivalLanding}' found on {spec.previousObject}. Set up the previous island first; using the card as the start.");

            ClearChildren(Child(island.transform, "MistIsles_Enemies"));
            ctx.walkable = WalkablePoints(ctx.area, ctx.start, log);

            (IslandGuardian guardian, Vector3 arena) = spec.guardian(ctx);
            ctx.arena = arena;

            Transform respawn = Child(island.transform, "MistIsles_Respawn");
            Vector3 face = ctx.anchor - ctx.start;
            face.y = 0f;
            respawn.SetPositionAndRotation(ctx.start + Vector3.up * 0.1f, face.sqrMagnitude > 0.01f ? Quaternion.LookRotation(face) : Quaternion.identity);

            // ---- camps and the hidden fragment, spread over the walkable ground
            var fragmentPrefab = AssetDatabase.LoadAssetAtPath<GameObject>(FragmentPrefabPath);
            var taken = new List<Vector3> { ctx.start, ctx.anchor, ctx.arena };
            Transform campsRoot = Child(island.transform, "MistIsles_Camps");
            ClearChildren(campsRoot);
            int camps = 0;
            foreach (var (campName, mobs) in spec.camps)
            {
                if (camps == 3 && ctx.walkable.Count < 500)
                    break;
                Vector3? spot = FarthestFrom(ctx.walkable, taken, camps < 3 ? spec.campSpacing : 10f);
                if (spot == null)
                    break;
                taken.Add(spot.Value);
                ctx.camps.Add(spot.Value);
                var campGo = new GameObject("Camp_" + campName.Replace(" ", ""));
                Undo.RegisterCreatedObjectUndo(campGo, "Camp");
                campGo.transform.SetParent(campsRoot, false);
                campGo.transform.position = spot.Value;
                MobCamp camp = campGo.AddComponent<MobCamp>();
                camp.Configure(campName, mobs, mobs.Length, 5f, fragmentPrefab);
                camps++;
                log.AppendLine($"  Camp '{campName}' ({mobs.Length} creatures) at {spot.Value}");
            }

            Transform hiddenRoot = Child(island.transform, "MistIsles_HiddenFragment");
            ClearChildren(hiddenRoot);
            int hidden = 0;
            Vector3? hiddenSpot = FarthestFrom(ctx.walkable, taken, 4f);
            if (hiddenSpot != null)
            {
                var frag = (GameObject)PrefabUtility.InstantiatePrefab(fragmentPrefab, hiddenRoot);
                frag.transform.position = hiddenSpot.Value + Vector3.up * 0.3f;
                Undo.RegisterCreatedObjectUndo(frag, "Hidden fragment");
                taken.Add(hiddenSpot.Value);
                hidden = 1;
                log.AppendLine($"  Hidden map fragment at {hiddenSpot.Value}");
            }
            int fragments = Mathf.Min(3, camps + hidden);
            if (camps < 3)
                log.AppendLine($"  WARNING: only {camps} camp spot(s) found. Fragments required lowered to {fragments}.");

            spec.extras?.Invoke(ctx);

            IslandController controller = GetOrAdd<IslandController>(island);
            IslandMist mist = SetUpMist(island, ctx.area);
            RaftTravel raft = null;
            if (!string.IsNullOrEmpty(spec.nextObject))
                raft = SetUpRaft(island, GameObject.Find(spec.nextObject), ctx.area, spec.displayName, spec.nextName, spec.nextLanding, log);

            Undo.RecordObject(controller, "Configure island");
            controller.Configure(spec.displayName, spec.rule, guardian, mist, raft, respawn, ctx.area);
            controller.ConfigureExploration(card, fragments, spec.ambush, spec.ambush.Length);
            controller.SetRequiredIsland(previous != null ? previous.GetComponent<IslandController>() : null);
            EditorUtility.SetDirty(controller);

            EditorSceneManager.MarkSceneDirty(island.scene);
            Selection.activeGameObject = island;
            log.AppendLine("Done. Save the scene (Ctrl+S). Move camps/guardian/puddles in the scene view if a spot looks wrong.");
            Debug.Log(log.ToString());
        }

        private static void SetUpRuleCard(Checkpoint card, string question, string[] answers, int correct, string hint, string intro,
                                          string[] subjects, int subject, string[] actions, int action, string[] conditions, int condition)
        {
            var so = new SerializedObject(card);
            so.FindProperty("question").stringValue = question;
            SetStrings(so.FindProperty("answers"), answers);
            so.FindProperty("correctAnswerIndex").intValue = correct;
            so.FindProperty("hint").stringValue = hint;
            so.FindProperty("wrongAnswerLockSeconds").floatValue = 4f;
            so.FindProperty("ruleIntro").stringValue = intro;
            SetStrings(so.FindProperty("ruleSubjects"), subjects);
            SetStrings(so.FindProperty("ruleActions"), actions);
            SetStrings(so.FindProperty("ruleConditions"), conditions);
            so.FindProperty("correctSubject").intValue = subject;
            so.FindProperty("correctAction").intValue = action;
            so.FindProperty("correctCondition").intValue = condition;
            so.FindProperty("wrongAnswerDamage").intValue = 20;
            so.FindProperty("ambushOnWrongAnswer").boolValue = true;
            so.ApplyModifiedProperties();
        }

        // ================================================================== island 2: Echo Warden

        private static (IslandGuardian, Vector3) PlaceEchoWarden(IslandContext ctx)
        {
            Transform parent = Child(ctx.island.transform, "MistIsles_Guardian");
            bool keep = KeptPose<IslandGuardian>(parent, out Vector3 keptPos, out Quaternion keptRot);
            ClearChildren(parent);
            Vector3 arena = keep ? keptPos : FindArena(ctx.anchor, ctx.start) ?? ctx.anchor + Vector3.forward * 10f;
            var go = (GameObject)PrefabUtility.InstantiatePrefab(AssetDatabase.LoadAssetAtPath<GameObject>(EchoWardenPrefabPath), parent);
            Vector3 face = ctx.anchor - arena;
            face.y = 0f;
            go.transform.SetPositionAndRotation(arena, keep ? keptRot : face.sqrMagnitude > 0.01f ? Quaternion.LookRotation(face) : Quaternion.identity);
            Undo.RegisterCreatedObjectUndo(go, "Echo Warden");
            ctx.log.AppendLine(keep ? $"  Echo Warden kept where it was placed: {arena}" : $"  Echo Warden arena: {arena}");

            // four echo stones around the arena: lure its charge into them
            Transform stones = Child(ctx.island.transform, "MistIsles_EchoStones");
            ClearChildren(stones);
            var rock = AssetDatabase.LoadAssetAtPath<Material>(StoneMaterialPath);
            var band = AssetDatabase.LoadAssetAtPath<Material>(StoneBandMaterialPath);
            var ring = AssetDatabase.LoadAssetAtPath<Material>(SlashMaterialPath);
            int placed = 0;
            for (int i = 0; i < 8 && placed < 4; i++)
            {
                float angle = (45f + 90f * i + (i >= 4 ? 45f : 0f)) * Mathf.Deg2Rad;
                float radius = i >= 4 ? 10f : 8f;
                Vector3 p = arena + new Vector3(Mathf.Cos(angle), 0f, Mathf.Sin(angle)) * radius;
                Vector3? spot = NearestNavMeshPoint(p, 3f);
                if (spot == null || !Reachable(arena, spot.Value))
                    continue;
                BuildEchoStone(stones, spot.Value, ++placed, rock, band, ring);
            }
            ctx.log.AppendLine($"  {placed} echo stones around the arena.");
            return (go.GetComponent<EchoGuardian>(), arena);
        }

        private static void BuildEchoStone(Transform parent, Vector3 at, int index, Material rock, Material band, Material ring)
        {
            var root = new GameObject($"EchoStone_{index:00}");
            Undo.RegisterCreatedObjectUndo(root, "Echo stone");
            root.transform.SetParent(parent, false);
            root.transform.position = at;
            root.transform.rotation = Quaternion.Euler(0f, index * 37f, 0f);

            GameObject body = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
            body.name = "Rock";
            body.transform.SetParent(root.transform, false);
            body.transform.localScale = new Vector3(1.6f, 1.3f, 1.6f);
            body.transform.localPosition = new Vector3(0f, 1.2f, 0f);
            body.GetComponent<Renderer>().sharedMaterial = rock;

            GameObject glow = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
            glow.name = "Band";
            Object.DestroyImmediate(glow.GetComponent<Collider>());
            glow.transform.SetParent(root.transform, false);
            glow.transform.localScale = new Vector3(1.7f, 0.08f, 1.7f);
            glow.transform.localPosition = new Vector3(0f, 1.6f, 0f);
            Renderer glowRenderer = glow.GetComponent<Renderer>();
            glowRenderer.sharedMaterial = band;
            glowRenderer.shadowCastingMode = ShadowCastingMode.Off;

            Health h = root.AddComponent<Health>();
            SetField(h, "maxHealth", 9999);
            EchoStone stone = root.AddComponent<EchoStone>();
            stone.Configure(glowRenderer, ring);

            NavMeshObstacle obstacle = root.AddComponent<NavMeshObstacle>();
            obstacle.shape = NavMeshObstacleShape.Capsule;
            obstacle.radius = 0.85f;
            obstacle.height = 2.6f;
            obstacle.center = new Vector3(0f, 1.3f, 0f);
            obstacle.carving = true;
        }

        // ================================================================== island 3: Kraken and water

        private static (IslandGuardian, Vector3) PlaceKraken(IslandContext ctx)
        {
            Transform parent = Child(ctx.island.transform, "MistIsles_Guardian");
            KrakenGuardian existing = parent.GetComponentInChildren<KrakenGuardian>(true);
            Transform zonesRoot = ctx.island.transform.Find("MistIsles_ShallowWater");
            if (existing != null && zonesRoot != null && zonesRoot.childCount > 0)
            {
                // already placed (and maybe moved by hand): keep the kraken and its shallow water
                Vector3 k = existing.transform.position;
                Vector3 toSea = Flat(k - ctx.anchor).normalized;
                ctx.coastDirection = toSea.sqrMagnitude > 0.01f ? toSea : Vector3.forward;
                ctx.coastPoint = NearestNavMeshPoint(k - ctx.coastDirection * 9f, 12f) ?? k - ctx.coastDirection * 9f;
                existing.Configure(AssetDatabase.LoadAssetAtPath<GameObject>(KrakenPrefabPath));
                EditorUtility.SetDirty(existing);
                ctx.log.AppendLine($"  Kraken kept where it was placed: {k}.");
                return (existing, NearestNavMeshPoint(ctx.coastPoint - ctx.coastDirection * 5f, 4f) ?? ctx.coastPoint);
            }
            ClearChildren(parent);

            // pick the coast for the fight: low, away from the other islands and from the landing
            Vector3 centre = ctx.anchor;
            var others = new List<Vector3>();
            foreach (string n in new[] { "Island_01", "Island_02" })
                if (GameObject.Find(n) is GameObject o)
                    others.Add(RawIslandBounds(o).center);
            float bestScore = float.MinValue;
            Vector3 bestShore = centre, bestDir = Vector3.forward;
            for (int i = 0; i < 24; i++)
            {
                float a = i * 15f * Mathf.Deg2Rad;
                var dir = new Vector3(Mathf.Cos(a), 0f, Mathf.Sin(a));
                Vector3? shore = CoastAlong(centre, dir);
                if (shore == null)
                    continue;
                float height = Mathf.Abs(shore.Value.y - ctx.waterY);
                float away = 0f;
                foreach (Vector3 o in others)
                {
                    Vector3 to = o - centre;
                    to.y = 0f;
                    away -= Vector3.Dot(to.normalized, dir);
                }
                float fromStart = Mathf.Min(40f, Flat(shore.Value - ctx.start).magnitude);
                float score = -height * 2f + away * 6f + fromStart / 4f;
                if (score > bestScore)
                {
                    bestScore = score;
                    bestShore = shore.Value;
                    bestDir = dir;
                }
            }
            ctx.coastPoint = bestShore;
            ctx.coastDirection = bestDir;

            var go = new GameObject("KrakenGuardian");
            Undo.RegisterCreatedObjectUndo(go, "Kraken guardian");
            go.transform.SetParent(parent, false);
            go.transform.SetPositionAndRotation(new Vector3(bestShore.x, ctx.waterY, bestShore.z) + bestDir * 9f, Quaternion.LookRotation(-bestDir));
            KrakenGuardian kraken = go.AddComponent<KrakenGuardian>();
            kraken.Configure(AssetDatabase.LoadAssetAtPath<GameObject>(KrakenPrefabPath));
            ctx.log.AppendLine($"  Kraken waits offshore at {go.transform.position}, facing the beach at {bestShore}.");

            // shallow water along that coast: a strip between the beach and the kraken
            Transform zones = Child(ctx.island.transform, "MistIsles_ShallowWater");
            ClearChildren(zones);
            var strip = new GameObject("ShallowWater_Coast");
            Undo.RegisterCreatedObjectUndo(strip, "Shallow water");
            strip.layer = IgnoreRaycastLayer;
            strip.transform.SetParent(zones, false);
            strip.transform.SetPositionAndRotation(new Vector3(bestShore.x, ctx.waterY, bestShore.z) + bestDir * 2.5f, Quaternion.LookRotation(bestDir));
            BoxCollider box = strip.AddComponent<BoxCollider>();
            box.isTrigger = true;
            box.size = new Vector3(18f, 2f, 5f);
            strip.AddComponent<KrakenWaterZone>();

            Vector3 arena = NearestNavMeshPoint(bestShore - bestDir * 5f, 4f) ?? bestShore;
            return (kraken, arena);
        }

        /// <summary>10 to 12 shallow puddles: a few on the Kraken's beach, one by every camp, the rest spread out.</summary>
        private static void AddPuddles(IslandContext ctx)
        {
            Transform root = Child(ctx.island.transform, "MistIsles_Puddles");
            ClearChildren(root);
            Material mat = PuddleMaterial();
            var rng = new System.Random(7);
            var spots = new List<Vector3>();

            bool Free(Vector3 p) => spots.All(s => Flat(s - p).magnitude > 4.5f)
                                    && Flat(p - ctx.start).magnitude > 3f;

            Vector3 side = Vector3.Cross(Vector3.up, ctx.coastDirection);
            float[] beach = { 3f, 6f, 9f };
            for (int i = 0; i < beach.Length; i++)
            {
                Vector3 p = ctx.coastPoint - ctx.coastDirection * beach[i] + side * ((i - 1) * 5f);
                if (NearestNavMeshPoint(p, 3f) is Vector3 s && Free(s))
                    spots.Add(s);
            }
            foreach (Vector3 camp in ctx.camps)
            {
                for (int tries = 0; tries < 12; tries++)
                {
                    double a = rng.NextDouble() * Mathf.PI * 2f;
                    float r = Mathf.Lerp(4f, 7f, (float)rng.NextDouble());
                    Vector3 p = camp + new Vector3(Mathf.Cos((float)a), 0f, Mathf.Sin((float)a)) * r;
                    if (NearestNavMeshPoint(p, 2f) is Vector3 s && Free(s) && Reachable(camp, s))
                    {
                        spots.Add(s);
                        break;
                    }
                }
            }
            var taken = new List<Vector3>(spots) { ctx.start };
            while (spots.Count < 11)
            {
                Vector3? s = FarthestFrom(ctx.walkable, taken, 6f);
                if (s == null)
                    break;
                taken.Add(s.Value);
                spots.Add(s.Value);
            }

            for (int i = 0; i < spots.Count; i++)
                BuildPuddle(root, spots[i], i + 1, Mathf.Lerp(2.8f, 4.4f, (float)rng.NextDouble()), mat);
            ctx.log.AppendLine($"  {spots.Count} puddles (standing in one protects the player).");
        }

        private static void BuildPuddle(Transform parent, Vector3 at, int index, float diameter, Material mat)
        {
            var root = new GameObject($"MistIsles_Puddle_{index:00}");
            Undo.RegisterCreatedObjectUndo(root, "Puddle");
            root.layer = IgnoreRaycastLayer;
            root.transform.SetParent(parent, false);

            Vector3 normal = Vector3.up;
            int mask = ~((1 << WaterLayer) | (1 << IgnoreRaycastLayer) | (1 << UILayer));
            if (Physics.Raycast(at + Vector3.up * 3f, Vector3.down, out RaycastHit hit, 8f, mask, QueryTriggerInteraction.Ignore))
            {
                at = hit.point;
                normal = Vector3.Slerp(Vector3.up, hit.normal, 0.8f);
            }
            root.transform.SetPositionAndRotation(at, Quaternion.FromToRotation(Vector3.up, normal) * Quaternion.Euler(0f, index * 53f, 0f));

            BoxCollider box = root.AddComponent<BoxCollider>();
            box.isTrigger = true;
            box.size = new Vector3(diameter * 0.85f, 1f, diameter * 0.85f);
            box.center = new Vector3(0f, 0.3f, 0f);
            root.AddComponent<KrakenWaterZone>();

            GameObject water = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
            water.name = "Water";
            water.layer = IgnoreRaycastLayer;
            Object.DestroyImmediate(water.GetComponent<Collider>());
            water.transform.SetParent(root.transform, false);
            water.transform.localPosition = new Vector3(0f, 0.05f, 0f);
            water.transform.localScale = new Vector3(diameter, 0.02f, diameter * Mathf.Lerp(0.7f, 1f, (index * 0.37f) % 1f));
            Renderer r = water.GetComponent<Renderer>();
            r.sharedMaterial = mat;
            r.shadowCastingMode = ShadowCastingMode.Off;
        }

        // ================================================================== spreading the islands

        private static void SpreadIslands(StringBuilder log)
        {
            GameObject i1 = GameObject.Find("Island_01"), i2 = GameObject.Find("Island_02"), i3 = GameObject.Find("Island_03");
            if (i1 == null || i2 == null || i3 == null)
            {
                log.AppendLine("  Island_01, Island_02 and Island_03 must all exist. Nothing moved.");
                return;
            }
            if (i2.transform.Find(SpreadMarker) != null)
            {
                log.AppendLine("  The islands were already spread apart. Nothing moved.");
                return;
            }
            const float minGap = 55f, minExtra = 25f;
            Bounds b1 = RawIslandBounds(i1);

            Vector3 move2 = PushAway(b1, RawIslandBounds(i2), minGap, minExtra);
            Move(i2, move2);
            Bounds b2 = RawIslandBounds(i2);

            Vector3 move3 = PushAway(b1, RawIslandBounds(i3), minGap, minExtra);
            Move(i3, move3);
            Vector3 extra = PushAway(b2, RawIslandBounds(i3), minGap, 0f);
            Move(i3, extra);

            foreach (GameObject i in new[] { i2, i3 })
            {
                var marker = new GameObject(SpreadMarker);
                Undo.RegisterCreatedObjectUndo(marker, "Spread marker");
                marker.transform.SetParent(i.transform, false);
            }
            log.AppendLine($"  Island_02 moved by {move2} ({Gap(b1, RawIslandBounds(i2)):0} m of sea to Still Shore).");
            log.AppendLine($"  Island_03 moved by {move3 + extra} ({Gap(b1, RawIslandBounds(i3)):0} m to Still Shore, {Gap(RawIslandBounds(i2), RawIslandBounds(i3)):0} m to Whispering Pines).");
            EditorSceneManager.MarkSceneDirty(i1.scene);
        }

        private static Vector3 PushAway(Bounds from, Bounds island, float minGap, float minExtra)
        {
            Vector3 dir = Flat(island.center - from.center);
            dir = dir.sqrMagnitude > 0.01f ? dir.normalized : Vector3.forward;
            float push = Mathf.Max(minExtra, minGap - Gap(from, island));
            return dir * push;
        }

        /// <summary>Open sea between two islands, treating each as a circle on the ground plane.</summary>
        private static float Gap(Bounds a, Bounds b)
        {
            float ra = Mathf.Max(a.extents.x, a.extents.z) * 0.85f;
            float rb = Mathf.Max(b.extents.x, b.extents.z) * 0.85f;
            return Flat(a.center - b.center).magnitude - ra - rb;
        }

        private static void Move(GameObject island, Vector3 by)
        {
            if (by.sqrMagnitude < 0.0001f)
                return;
            Undo.RecordObject(island.transform, "Spread islands");
            island.transform.position += by;
            Physics.SyncTransforms();
        }

        // ================================================================== helpers

        private static Bounds RawIslandBounds(GameObject island)
        {
            var b = new Bounds(island.transform.position, Vector3.one);
            bool first = true;
            foreach (Renderer r in island.GetComponentsInChildren<Renderer>())
            {
                if (UnderMistIsles(r.transform) || r.GetComponentInParent<Checkpoint>() != null || r.GetComponentInParent<NavMeshAgent>() != null)
                    continue;
                if (first) { b = r.bounds; first = false; }
                else b.Encapsulate(r.bounds);
            }
            return b;
        }

        /// <summary>True for objects this tool created (they live under a MistIsles_* child).</summary>
        private static bool UnderMistIsles(Transform t)
        {
            for (; t != null; t = t.parent)
                if (t.name.StartsWith("MistIsles"))
                    return true;
            return false;
        }

        /// <summary>Grass, flowers, bushes and low levels of detail: scenery the player walks through.</summary>
        private static bool IsFoliage(GameObject go)
        {
            string n = go.name.ToLowerInvariant();
            if (n.Contains("lod1") || n.Contains("lod2") || n.Contains("lod3"))
                return true;
            foreach (string k in new[] { "grass", "flower", "mushroom", "bush", "plant", "branch", "leaf", "leaves", "fern", "weed", "clover" })
                if (n.Contains(k))
                    return true;
            return false;
        }

        /// <summary>The last walkable point going out from the centre in a direction (the coast).</summary>
        private static Vector3? CoastAlong(Vector3 centre, Vector3 dir)
        {
            Vector3? shore = null;
            for (float d = 0f; d < 150f; d += 1f)
            {
                Vector3 p = centre + dir * d;
                if (NavMesh.SamplePosition(p, out NavMeshHit hit, 2f, NavMesh.AllAreas))
                {
                    if (shore == null || Reachable(centre, hit.position))
                        shore = hit.position;
                }
                else if (shore != null && d > 10f && Flat(p - shore.Value).magnitude > 6f)
                    break;
            }
            return shore;
        }

        private static float WaterLevel()
        {
            GameObject ocean = GameObject.Find("Ocean");
            return ocean != null ? ocean.transform.position.y : 0f;
        }

        private static Vector3 Flat(Vector3 v) => new Vector3(v.x, 0f, v.z);
    }
}
