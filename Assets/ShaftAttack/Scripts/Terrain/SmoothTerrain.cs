using System.Collections.Generic;
using Unity.Collections;
using Unity.Jobs;
using UnityEngine;

namespace ShaftAttack
{
    /// <summary>
    /// One band of rock. Layers are listed top to bottom and get darker as they go down.
    /// </summary>
    [System.Serializable]
    public class RockLayer
    {
        public string name = "Rock";

        [Tooltip("World height this layer's TOP sits at. Ignored on the first layer, which reaches the sky. " +
                 "These must descend down the list.")]
        public float topHeight = 24f;

        [Tooltip("Colour of the rock. Deeper layers should be darker.")]
        public Color color = new Color(0.48f, 0.37f, 0.25f);

        [Tooltip("How tough this rock is. The pickaxe and bullets take smaller bites out of harder rock (Harder Rock " +
                 "Deeper on the terrain); the ammo payout can hang off it later too.")]
        public float hardness = 1f;

        [Tooltip("Optional material override, used exactly as-is, instead of the generated one.")]
        public Material material;

        [Tooltip("Hand-painted texture for this layer, projected onto the rock in world space. Left " +
                 "empty, it's filled in from ShaftAttack/Textures/Rock_<name>.png, or the layer uses " +
                 "its flat colour if there isn't one.")]
        public Texture2D texture;

        [Range(0f, 1f)]
        [Tooltip("Horizontal sediment bands painted from world height, so they line up across a whole " +
                 "wall like real strata. 1 on Sandstone, 0 elsewhere.")]
        public float strata = 0f;
    }

    /// <summary>
    /// Smooth, fully destructible terrain.
    ///
    /// Under the hood it is a 3D grid of "density" samples, one every voxelSize metres:
    /// positive = rock, negative = air, and the visible surface is wherever the value crosses
    /// zero. Digging lowers the values, so every dig leaves a real hole and every dug slope is a
    /// ramp you can slide down.
    ///
    /// HOW ROCK BREAKS. A dig removes a cluster of FRACTURE FRAGMENTS, not a sphere. Each fragment
    /// is a random convex polyhedron - a handful of flat planes intersected together, randomly
    /// turned, unevenly spaced and squashed into a slab, because rock breaks in flakes, not dice.
    /// A bomb breaks out a few big fragments and knocks a ring of small chips off the rim, which
    /// is what serrates the edge; a pickaxe bite is one or two small fragments.
    ///
    /// Why planes and not noise: the mesher smooths away anything finer than a few samples, so
    /// noise-based roughness mostly vanishes. A PLANE is the one shape it reproduces exactly at
    /// any voxel size - the flat faces come out perfectly flat and only the edges get a slight
    /// bevel. That's why this reads as broken rock at 0.5 m voxels where noise never could.
    /// TerrainChunk's hard edges (smoothingAngle) are the other half: they keep the creases
    /// between fracture faces crisp.
    ///
    /// Everything about a blast's shape is derived from its POSITION, not a random number. The
    /// same spot always breaks the same way and different spots break differently, so a
    /// destructible edit can be networked as nothing more than (position, radius).
    ///
    /// After every dig, any rock left floating with nothing holding it up is removed.
    ///
    /// CAVES (12-02, Jack: big caves, from the surface down to the deep, fully random; later that day: no arena, caves
    /// that vary a lot in width, and a world 2x wider and 3x deeper with ~25 m layers). Every match builds new ones from
    /// one seed (MatchSeed; the ground's bumps use it too), so online every player can build the same world from a
    /// single number. Each cave system opens on the ground, ramps down and wanders down through the layers to a big
    /// room in the Deeprock. Each has its own usual width (narrow squeezes up to huge), opens out into caverns on the
    /// way and sends off side passages that end in rooms. See BuildCaves.
    ///
    /// HARDER ROCK DEEPER (12-02): the pickaxe and bullets take smaller bites out of the harder layers further down
    /// (DigScaleAt / BiteRadius), so digging slows down the deeper you go. Bombs blast the same everywhere.
    ///
    /// DARK UNDERGROUND (12-02): daylight fades out below the ground, so the caves are lit only by the miners'
    /// headlamps. The rock and Digby Lit shaders read _ShaftDark (Shaders/ShaftDark.hlsl), which this sets.
    ///
    /// Performance:
    ///  - A fragment is skipped as soon as it provably can't be the nearest one to a sample, and
    ///    its plane test stops early for the same reason, so most samples touch very few planes.
    ///  - Only chunks a dig touched are rebuilt, nearest to the camera first, within a
    ///    per-frame time budget so a big blast never causes a hitch.
    ///  - Physics colliders (the expensive half) are baked on worker threads in parallel.
    /// </summary>
    [DisallowMultipleComponent]
    public class SmoothTerrain : MonoBehaviour
    {
        public static SmoothTerrain Instance { get; private set; }

        [Header("Resolution")]
        [Tooltip("Metres between samples. Fracture faces look right at 0.5 - halving this costs 8x " +
                 "the memory and time and changes the look surprisingly little.")]
        public float voxelSize = 0.5f;
        [Tooltip("Cells along each side of one chunk.")]
        public int cellsPerChunk = 16;

        [Header("World size (in chunks)")]
        public int chunksX = 8;
        public int chunksY = 5;
        public int chunksZ = 8;

        [Header("Look")]
        [Tooltip("Base material. Layer materials are tinted copies of this, so its shader is what the whole world uses.")]
        public Material material;
        [Range(0f, 180f)]
        [Tooltip("Faces that meet at a sharper angle than this get a HARD edge; gentler curves stay " +
                 "smooth. This is what keeps fracture faces reading as broken rock. 180 = everything " +
                 "smooth (the old look), 0 = every polygon faceted. Takes effect when you press Play.")]
        public float smoothingAngle = 28f;

        [Header("Rock layers (top to bottom, darkest at the bottom)")]
        public RockLayer[] layers = DefaultLayers();

        [Tooltip("How far a layer boundary wanders above and below its height, in metres. 0 = dead flat bands.")]
        public float layerWander = 1.8f;
        [Tooltip("Size of the wander. Smaller = long lazy waves, bigger = a jagged seam.")]
        public float layerNoiseScale = 0.045f;
        [Range(0f, 1f)]
        [Tooltip("Rock wants to be matte.")]
        public float rockSmoothness = 0.04f;

        [Header("Rock surface shape")]
        [Tooltip("How far the untouched rock face wanders in and out, in metres. Gentle undulation " +
                 "only - at 0.5 m voxels, fine noise gets smoothed away. Raising it also makes floors " +
                 "bumpier to slide on.")]
        public float surfaceRoughness = 0.5f;
        [Tooltip("Size of the lumps, in metres.")]
        public float rockDetailSize = 4.5f;
        [Range(1, 4)] public int rockDetailOctaves = 2;
        [Range(0f, 1f)] public float rockJaggedness = 0.65f;
        [Tooltip("Fixed seed for the rock grain, so the stone looks the same every run while you tune it.")]
        public int rockSeed = 1337;

        [Header("Test world shape")]
        [Tooltip("Ground level, in metres above the bottom of the world.")]
        public float surfaceHeight = 28f;
        public float surfaceBumpiness = 1.5f;
        public float surfaceNoiseScale = 0.06f;
        [Tooltip("Carve the big open arena under the spawn.")]
        public bool carveArena = true;
        public Vector3 arenaCenter = new Vector3(32f, 12f, 32f);
        public Vector3 arenaRadii = new Vector3(15f, 7f, 15f);

        [Header("Caves (new every match)")]
        [Tooltip("Big caves that open on the ground and wander down through the layers into the deep rock. Different " +
                 "every match (Jack, 12-02: big caves, surface to the deep, fully random, widths that vary a lot).")]
        public bool carveCaves = true;
        [Tooltip("0 = a new map every match. Any other number always builds the same caves and ground bumps: the " +
                 "Console prints each match's seed, so you can bring back a map you liked. Online, the host will pick it.")]
        public int caveSeed = 0;
        [Range(0, 12)]
        [Tooltip("Cave systems, each with its own opening on the ground.")]
        public int caveCount = 5;
        [Tooltip("How wide the passages can be, metres (narrowest, widest). Each cave system gets its own usual width " +
                 "in this range (narrow-to-medium ones more often than huge), drifts a bit either side of it, opens out " +
                 "into caverns about twice as wide and sometimes squeezes down. Digby is about 1 m wide.")]
        public Vector2 caveWidth = new Vector2(3.5f, 14f);
        [Tooltip("How wide the rooms are where a cave ends, metres. Side passages end in smaller ones.")]
        public Vector2 caveRoomWidth = new Vector2(12f, 22f);
        [Range(0.4f, 1f)]
        [Tooltip("How tall a passage is compared with how wide (1 = as tall as it's wide).")]
        public float caveHeight = 0.8f;
        [Range(0f, 0.8f)]
        [Tooltip("How much of the round bottom is filled in to a flat floor you can run and slide along.")]
        public float caveFlatFloor = 0.35f;
        [Range(0, 6)]
        [Tooltip("Most side passages per cave (each gets 1 up to this many). Each one ends in a room.")]
        public int caveBranches = 3;
        [Range(0f, 1f)]
        [Tooltip("Only with Carve Arena on: the chance that a cave breaks into the arena on its way down.")]
        public float caveArenaLink = 0.5f;
        [Tooltip("Height range (metres above the bottom of the world) the caves end at: down in the Deeprock.")]
        public Vector2 caveDeepEnd = new Vector2(8f, 24f);
        [Range(0f, 1f)]
        [Tooltip("How much the passages wind about.")]
        public float caveWiggle = 0.5f;
        [Tooltip("No cave opens, or runs close under the ground, within this many metres of where a player or the " +
                 "test target is standing when the world is built.")]
        public float caveKeepClear = 10f;

        [Header("Harder rock deeper (12-02)")]
        [Range(0f, 2f)]
        [Tooltip("How much smaller the pickaxe's and bullets' bites get in harder rock: bite = 1 / hardness ^ this. " +
                 "0 = the same everywhere; 1 = Sandstone 0.6x, Greystone 0.4x, Deeprock 0.3x the size of a Topsoil " +
                 "bite. Bombs aren't affected.")]
        public float hardnessEffect = 1f;
        [Tooltip("The smallest a bite can get (radius, metres). Smaller than about 0.6 barely shows at 0.5 m voxels.")]
        public float minDigRadius = 0.6f;

        [Header("Dark underground (12-02)")]
        [Tooltip("Daylight fades out below the ground, so caves and deep holes are dark and only lamps light them " +
                 "(Jack, 12-02: no light unless the miner's headlamp points there, sort of dark).")]
        public bool darkUnderground = true;
        [Range(0f, 0.5f)]
        [Tooltip("How much of the sky's light is left deep down. 0 = pitch black away from a lamp; a little lets you " +
                 "just make out shapes.")]
        public float caveAmbient = 0.12f;
        [Tooltip("How far below the lowest ground (metres) it starts getting dark.")]
        public float darkStart = 1.5f;
        [Tooltip("Over how many metres below that the sky's light fades out.")]
        public float darkDepth = 8f;
        [Tooltip("Over how many metres the sunlight fades out. The sun's shadows already stop most of it; this stops " +
                 "the rest (rock further from the camera than the shadows reach).")]
        public float sunDepth = 4f;

        [Header("Digging - how rock breaks")]
        [Tooltip("Nothing below this height can be dug, so the world always has a floor.")]
        public float minDigHeight = 1f;
        [Range(1, 6)]
        [Tooltip("Big fragments a blast breaks out. A pickaxe bite always uses at most 2.")]
        public int digFragments = 4;
        [Range(4, 12)]
        [Tooltip("Flat faces per fragment. Fewer = chunkier, bigger fracture faces. More = rounder.")]
        public int digFacets = 7;
        [Range(0, 10)]
        [Tooltip("Small chips knocked off around the edge of a blast. These are what serrate the rim. " +
                 "Bombs only - a pickaxe bite is too small for them to show.")]
        public int digRimChips = 6;
        [Range(0.3f, 1f)]
        [Tooltip("Size of the central fragment, as a fraction of the blast radius.")]
        public float digCoreSize = 0.8f;
        [Range(0f, 1f)]
        [Tooltip("How far the other fragments sit from the centre, as a fraction of the blast radius.")]
        public float digFragmentSpread = 0.5f;
        [Range(0.1f, 1f)] public float digFragmentMinSize = 0.42f;
        [Range(0.1f, 1f)] public float digFragmentMaxSize = 0.65f;
        [Range(0f, 0.6f)]
        [Tooltip("How uneven the faces are. 0 = neat crystal shapes, higher = lopsided fragments.")]
        public float digFaceVariation = 0.3f;
        [Range(0f, 0.8f)]
        [Tooltip("How much each fragment is flattened into a slab. Rock breaks in flakes, not dice.")]
        public float digSlabbiness = 0.4f;

        [Header("Rock textures (hand-painted, triplanar)")]
        [Tooltip("Draw each layer with its hand-painted texture. Off = flat layer colours, as before.")]
        public bool useRockTextures = true;
        [Tooltip("The triplanar rock shader. Referenced here rather than found by name so it's " +
                 "guaranteed to be included in builds. Filled in automatically in the editor.")]
        public Shader triplanarShader;
        [Tooltip("Metres of world one texture tile covers. The textures were painted for 6.")]
        public float textureTileMeters = 6f;
        [Range(1f, 16f)]
        [Tooltip("How sharply the three projections hand over. Higher = each flat face takes a single " +
                 "projection; lower = softer, blurrier blends on curved rock.")]
        public float triplanarSharpness = 6f;
        [Tooltip("Thickness of Sandstone's sediment bands, in metres.")]
        public float strataBandHeight = 0.55f;
        [Tooltip("Stops the texture visibly repeating on big walls and floors: each patch of rock " +
                 "shows its own shifted (sometimes mirrored) copy, cross-faded at soft seams.")]
        public bool breakUpTiling = true;
        [Range(0f, 1f)]
        [Tooltip("Slow light/dark and warm/cool drift across the rock, from noise that never repeats, " +
                 "so big surfaces don't look flat. 0 = off.")]
        public float largeScaleVariation = 0.35f;

        [Header("Floating rock cleanup")]
        [Tooltip("After each dig, delete any rock that's no longer connected to anything solid.")]
        public bool removeFloatingRock = true;
        [Tooltip("Rock this deep inside solid ground (metres from the nearest surface) counts as anchored. Keeps the check fast.")]
        public float anchorDepth = 3.5f;
        [Tooltip("Pieces bigger than this many samples are always treated as supported. 20000 samples = 2500 m³.")]
        public int maxFloatingPieceSamples = 20000;

        [Header("Performance")]
        [Tooltip("Milliseconds per frame spent rebuilding chunk meshes. Leftover chunks finish next frame.")]
        public float rebuildBudgetMs = 4f;

        /// <summary>(centre, radius, rock samples removed). Hook for ammo, sound, debris.</summary>
        public System.Action<Vector3, float, int> OnDug;
        /// <summary>(centre of the piece, samples removed). Hook for a crumble effect.</summary>
        public System.Action<Vector3, int> OnFloatingRockRemoved;

        // --- stats, shown on the debug HUD ---
        public float GenerationMs { get; private set; }
        public float LastFrameRebuildMs { get; private set; }
        public float AverageChunkMs { get; private set; }
        public int PendingRebuilds { get { return dirty.Count; } }
        public int FloatingPiecesRemoved { get; private set; }

        public float VoxelSize { get { return voxelSize; } }
        public int LayerCount { get { return layerMaterials != null ? layerMaterials.Length : 1; } }
        public Material[] LayerMaterials { get { return layerMaterials; } }

        /// <summary>The seed this match's world (caves, ground bumps) was built from.</summary>
        public int MatchSeed { get; private set; }
        /// <summary>One line about this match's caves (for the Console and tests).</summary>
        public string CaveSummary { get; private set; }
        public float CaveMs { get; private set; }
        /// <summary>The world's size in metres.</summary>
        public Vector3 WorldSize { get { return new Vector3((sx - 1) * voxelSize, (sy - 1) * voxelSize, (sz - 1) * voxelSize); } }
        public int CavePathCount { get { return cavePaths.Count; } }
        /// <summary>0 = a cave from the ground down, 1 = a side passage, 2 = a passage into the arena.</summary>
        public int CavePathKind(int i) { return caveKinds[i]; }

        /// <summary>The middle line of cave passage i: x, y, z in world space, w = half its width.</summary>
        public Vector4[] CavePathNodes(int i)
        {
            CaveNode[] n = cavePaths[i];
            Vector4[] o = new Vector4[n.Length];
            for (int k = 0; k < n.Length; k++)
            {
                Vector3 p = transform.TransformPoint(n[k].p);
                o[k] = new Vector4(p.x, p.y, p.z, n[k].r);
            }
            return o;
        }

        /// <summary>A point along cave passage i (t 0 = where it starts, 1 = its far end) in world space, which way the
        /// passage heads there, and half its width.</summary>
        public Vector3 CavePathPoint(int i, float t, out Vector3 forward, out float radius)
        {
            CaveNode[] n = cavePaths[i];
            float f = Mathf.Clamp01(t) * (n.Length - 1);
            int k = Mathf.Min(n.Length - 2, (int)f);
            float u = f - k;
            forward = transform.TransformDirection(n[k + 1].p - n[k].p).normalized;
            radius = Mathf.Lerp(n[k].r, n[k + 1].r, u);
            return transform.TransformPoint(Vector3.Lerp(n[k].p, n[k + 1].p, u));
        }

        private const float SolidValue = 1f;
        private const float AirValue = -1f;
        private const float ClampValue = 4f;

        /// <summary>How far either side of a surface the generation noise reaches, as a multiple of its amplitude.</summary>
        private const float NoiseWindow = 2.5f;

        // --- fracture fragments ---------------------------------------------------------------
        private const int MaxPieces = 16;
        private const int MaxFacets = 12;
        /// <summary>How far a face normal is knocked off its even spacing. Breaks up the "crystal" look.</summary>
        private const float FacetJitter = 0.35f;
        /// <summary>Every fragment is also clipped to a sphere this many times its size, so two
        /// nearly-parallel faces can never meet in a long needle.</summary>
        private const float PieceBoundScale = 1.5f;
        /// <summary>Rim chips sit on a shell at about this fraction of the blast radius.</summary>
        private const float ChipShell = 0.82f;
        private const float ChipMinSize = 0.26f;
        private const float ChipMaxSize = 0.38f;

        // Dig only ever runs on the main thread, so this scratch is safe to share.
        private static readonly Vector3[] PieceCenter = new Vector3[MaxPieces];
        private static readonly float[] PieceBound = new float[MaxPieces];
        private static readonly int[] PieceFacets = new int[MaxPieces];
        private static readonly Vector3[] PlaneNormal = new Vector3[MaxPieces * MaxFacets];
        private static readonly float[] PlaneOffset = new float[MaxPieces * MaxFacets];

        private int sx, sy, sz;
        private int floorY;
        private float[] density;
        private TerrainChunk[,,] chunks;

        // Layer boundaries: one wander offset per (x,z) column per boundary, worked out once.
        private float[] boundaryOffset;
        private float[] boundaryHeight;
        private int boundaryCount;
        private Material[] layerMaterials;
        private readonly List<Material> ownedMaterials = new List<Material>();
        private Shader rockShader;
        private bool rockShaderResolved;

        private readonly HashSet<TerrainChunk> dirty = new HashSet<TerrainChunk>();
        private readonly List<TerrainChunk> queue = new List<TerrainChunk>();
        private readonly List<TerrainChunk> bakeList = new List<TerrainChunk>();
        private readonly System.Diagnostics.Stopwatch watch = new System.Diagnostics.Stopwatch();
        private System.Comparison<TerrainChunk> byDistance;
        private Vector3 sortFrom;

        // Floating-rock flood fill scratch space.
        private int[] visitMark;
        private int[] floodQueue;
        private int markCounter;

        // Caves: each passage's middle line (terrain space) and what it is, kept for the gizmos and tests.
        private readonly List<CaveNode[]> cavePaths = new List<CaveNode[]>();
        private readonly List<int> caveKinds = new List<int>();
        private uint caveRng;
        private float[] groundHeights;      // the ground's height per column, from the last Generate

        /// <summary>
        /// The four bands, surface to bedrock, each darker than the one above. Used both as the
        /// inspector default and as the fallback if the array ever comes back empty.
        /// </summary>
        public static RockLayer[] DefaultLayers()
        {
            return new[]
            {
                new RockLayer { name = "Topsoil",   topHeight = 9999f, hardness = 1.0f, color = new Color(0.48f, 0.37f, 0.25f) },
                new RockLayer { name = "Sandstone", topHeight = 24f,   hardness = 1.6f, color = new Color(0.35f, 0.29f, 0.22f), strata = 1f },
                new RockLayer { name = "Greystone", topHeight = 16f,   hardness = 2.4f, color = new Color(0.24f, 0.23f, 0.24f) },
                new RockLayer { name = "Deeprock",  topHeight = 8f,    hardness = 3.6f, color = new Color(0.14f, 0.14f, 0.17f) }
            };
        }

        private void Awake()
        {
            Instance = this;
            byDistance = CompareByDistance;
            ApplyDarkness();

            sx = chunksX * cellsPerChunk + 1;
            sy = chunksY * cellsPerChunk + 1;
            sz = chunksZ * cellsPerChunk + 1;
            floorY = Mathf.CeilToInt(minDigHeight / voxelSize);
            density = new float[sx * sy * sz];

            watch.Restart();
            BuildLayers();
            Generate();
            BuildChunks();
            GenerationMs = (float)watch.Elapsed.TotalMilliseconds;
            Debug.Log("[Terrain] Built " + WorldSize.x.ToString("0") + " x " + WorldSize.y.ToString("0") + " x " +
                      WorldSize.z.ToString("0") + " m (" + (chunksX * chunksY * chunksZ) + " chunks), " +
                      layerMaterials.Length + " rock layers, in " + GenerationMs.ToString("0") + " ms");
        }

        /// <summary>Everyone onto the ground: they're placed by hand in the scene, which can be inside the rock or high
        /// above it now that the world is built at the start of the match.</summary>
        private void Start()
        {
            LiftOntoGround();
        }

        private void OnDestroy()
        {
            Shader.SetGlobalVector(ShaftDarkId, Vector4.zero);      // no darkness in a scene without this terrain
            for (int i = 0; i < ownedMaterials.Count; i++)
                if (ownedMaterials[i] != null) Destroy(ownedMaterials[i]);
            ownedMaterials.Clear();

            if (Instance == this) Instance = null;
        }

        // ------------------------------------------------------------------ rock layers

        /// <summary>
        /// Works out each layer's material and precomputes how far its top boundary wanders over
        /// every (x,z) column. Meshing then only does an array lookup per vertex.
        /// </summary>
        private void BuildLayers()
        {
            if (layers == null || layers.Length == 0) layers = DefaultLayers();

            int count = layers.Length;
            boundaryCount = count - 1;

            layerMaterials = new Material[count];
            for (int i = 0; i < count; i++) layerMaterials[i] = MakeLayerMaterial(layers[i]);

            boundaryHeight = new float[Mathf.Max(1, boundaryCount)];
            for (int i = 0; i < boundaryCount; i++) boundaryHeight[i] = layers[i + 1].topHeight;

            if (boundaryCount == 0) { boundaryOffset = null; return; }

            int columns = sx * sz;
            boundaryOffset = new float[boundaryCount * columns];

            if (layerWander <= 0f) return;

            for (int b = 0; b < boundaryCount; b++)
            {
                float seedX = 131.7f * (b + 1);
                float seedZ = 57.3f * (b + 1);
                int baseIndex = b * columns;

                for (int z = 0; z < sz; z++)
                for (int x = 0; x < sx; x++)
                {
                    float n = Mathf.PerlinNoise(x * voxelSize * layerNoiseScale + seedX,
                                                z * voxelSize * layerNoiseScale + seedZ);
                    boundaryOffset[baseIndex + x + sx * z] = (n - 0.5f) * 2f * layerWander;
                }
            }
        }

        /// <summary>
        /// The triplanar rock shader, or null if textures are off or it can't run on this machine.
        /// Never fatal - the layers just fall back to their flat colours.
        /// </summary>
        private Shader GetRockShader()
        {
            if (rockShaderResolved) return rockShader;
            rockShaderResolved = true;

            if (!useRockTextures) return null;

            Shader s = triplanarShader != null ? triplanarShader : Shader.Find("ShaftAttack/Triplanar Rock");
            if (s == null || !s.isSupported)
            {
                Debug.LogWarning("[Terrain] Triplanar rock shader isn't available. Using flat layer colours.");
                return null;
            }

            rockShader = s;
            return s;
        }

#if UNITY_EDITOR
        /// <summary>
        /// Fills any empty texture slot from ShaftAttack/Textures/Rock_[LayerName].png and the shader
        /// slot from ShaftAttack/Shaders, so a fresh or older scene picks the art up with no wiring.
        /// Anything already assigned is left alone.
        /// </summary>
        private void OnValidate()
        {
            if (Application.isPlaying) ApplyDarkness();

            if (triplanarShader == null)
                triplanarShader = UnityEditor.AssetDatabase.LoadAssetAtPath<Shader>("Assets/ShaftAttack/Shaders/TriplanarRock.shader");

            if (layers == null) return;
            for (int i = 0; i < layers.Length; i++)
            {
                RockLayer l = layers[i];
                if (l == null || l.texture != null || string.IsNullOrEmpty(l.name)) continue;
                l.texture = UnityEditor.AssetDatabase.LoadAssetAtPath<Texture2D>("Assets/ShaftAttack/Textures/Rock_" + l.name + ".png");
            }
        }
#endif

        private Material MakeLayerMaterial(RockLayer layer)
        {
            if (layer.material != null) return layer.material;

            Material m;
            Shader rock = layer.texture != null ? GetRockShader() : null;

            if (rock != null)
            {
                // The texture already carries the layer's colour, so the tint stays white.
                m = new Material(rock);
                m.name = "Rock_" + layer.name;
                m.SetTexture("_BaseMap", layer.texture);
                m.SetColor("_BaseColor", Color.white);
                m.SetFloat("_TileMeters", Mathf.Max(0.1f, textureTileMeters));
                m.SetFloat("_Sharpness", triplanarSharpness);
                m.SetFloat("_Smoothness", rockSmoothness);
                m.SetFloat("_Strata", layer.strata);
                m.SetFloat("_StrataHeight", Mathf.Max(0.05f, strataBandHeight));
                m.SetFloat("_AntiTile", breakUpTiling ? 1f : 0f);
                m.SetFloat("_MacroStrength", largeScaleVariation);
                ownedMaterials.Add(m);
                return m;
            }

            if (material != null)
            {
                m = new Material(material);   // same shader as the rest of the world, retinted
            }
            else
            {
                Shader shader = Shader.Find("Universal Render Pipeline/Lit");
                if (shader == null) shader = Shader.Find("Standard");
                m = new Material(shader);
            }

            m.name = "Rock_" + layer.name;
            if (m.HasProperty("_BaseColor")) m.SetColor("_BaseColor", layer.color);
            if (m.HasProperty("_Color")) m.SetColor("_Color", layer.color);
            if (m.HasProperty("_Smoothness")) m.SetFloat("_Smoothness", rockSmoothness);
            if (m.HasProperty("_Glossiness")) m.SetFloat("_Glossiness", rockSmoothness);
            if (m.HasProperty("_Metallic")) m.SetFloat("_Metallic", 0f);

            ownedMaterials.Add(m);
            return m;
        }

        /// <summary>
        /// Which layer the rock at this point belongs to, given in terrain-local metres.
        /// Deepest band wins, so the boundaries are checked from the bottom up.
        /// </summary>
        public int LayerAt(float x, float y, float z)
        {
            if (boundaryCount <= 0) return 0;

            int gx = Mathf.Clamp((int)(x / voxelSize + 0.5f), 0, sx - 1);
            int gz = Mathf.Clamp((int)(z / voxelSize + 0.5f), 0, sz - 1);
            int col = gx + sx * gz;
            int columns = sx * sz;

            for (int b = boundaryCount - 1; b >= 0; b--)
            {
                float top = boundaryHeight[b];
                if (boundaryOffset != null) top += boundaryOffset[b * columns + col];
                if (y <= top) return b + 1;
            }
            return 0;
        }

        /// <summary>How tough the rock is at a world point (its layer's hardness).</summary>
        public float HardnessAt(Vector3 worldPoint)
        {
            Vector3 p = transform.InverseTransformPoint(worldPoint);
            int i = LayerAt(p.x, p.y, p.z);
            return (layers != null && i < layers.Length) ? layers[i].hardness : 1f;
        }

        /// <summary>
        /// How big a pickaxe or bullet bite is in the rock at this point, compared with one in Topsoil: harder rock
        /// further down takes smaller bites (Jack, 12-02). 1 / hardness ^ hardnessEffect. Scale the bite's inset by
        /// this and its radius with BiteRadius. Sample a point just inside the rock (hit.point - hit.normal * 0.1).
        /// </summary>
        public float DigScaleAt(Vector3 worldPoint)
        {
            if (hardnessEffect <= 0f) return 1f;
            return Mathf.Pow(Mathf.Max(0.05f, HardnessAt(worldPoint)), -hardnessEffect);
        }

        /// <summary>A bite of this radius made smaller by <paramref name="scale"/> (from DigScaleAt), but never below
        /// minDigRadius (smaller doesn't show), unless it started out smaller than that.</summary>
        public float BiteRadius(float radius, float scale)
        {
            return Mathf.Max(Mathf.Min(radius, minDigRadius), radius * scale);
        }

        private static readonly int ShaftDarkId = Shader.PropertyToID("_ShaftDark");

        /// <summary>Where it gets dark underground, for the rock and Digby Lit shaders (see Shaders/ShaftDark.hlsl).
        /// Set when the world is built, and again when you change the settings while playing.</summary>
        private void ApplyDarkness()
        {
            float start = transform.position.y + surfaceHeight - Mathf.Abs(surfaceBumpiness) - darkStart;
            Shader.SetGlobalVector(ShaftDarkId, darkUnderground
                ? new Vector4(start, Mathf.Max(0.01f, darkDepth), Mathf.Clamp01(caveAmbient), Mathf.Max(0.01f, sunDepth))
                : Vector4.zero);
        }

        /// <summary>The colour of the rock layer at a world point (bullet dust and chips use it).</summary>
        public Color ColorAt(Vector3 worldPoint)
        {
            Vector3 p = transform.InverseTransformPoint(worldPoint);
            int i = LayerAt(p.x, p.y, p.z);
            return (layers != null && i < layers.Length) ? layers[i].color : new Color(0.48f, 0.37f, 0.25f);
        }

        // ------------------------------------------------------------------ sampling

        /// <summary>Density at a sample index. Outside the world: rock to the sides and below, air above.</summary>
        public float Sample(int x, int y, int z)
        {
            if (y < 0) return SolidValue;
            if (y >= sy) return AirValue;
            if (x < 0 || z < 0 || x >= sx || z >= sz) return SolidValue;
            return density[x + sx * (y + sy * z)];
        }

        /// <summary>
        /// Copies a size^3 block of samples into dst in one go, so chunk meshing reads a small
        /// flat array instead of doing bounds checks on every lookup.
        /// </summary>
        public void CopySamples(float[] dst, int x0, int y0, int z0, int size, out bool anySolid, out bool anyAir)
        {
            anySolid = false;
            anyAir = false;

            bool fullyInside = x0 >= 0 && y0 >= 0 && z0 >= 0 &&
                               x0 + size <= sx && y0 + size <= sy && z0 + size <= sz;
            int k = 0;

            for (int z = 0; z < size; z++)
            for (int y = 0; y < size; y++)
            {
                if (fullyInside)
                {
                    int src = x0 + sx * ((y0 + y) + sy * (z0 + z));
                    for (int x = 0; x < size; x++)
                    {
                        float v = density[src + x];
                        dst[k++] = v;
                        if (v > 0f) anySolid = true; else anyAir = true;
                    }
                }
                else
                {
                    for (int x = 0; x < size; x++)
                    {
                        float v = Sample(x0 + x, y0 + y, z0 + z);
                        dst[k++] = v;
                        if (v > 0f) anySolid = true; else anyAir = true;
                    }
                }
            }
        }

        // ------------------------------------------------------------------ generation

        private void Generate()
        {
            MatchSeed = caveSeed != 0 ? caveSeed : NewSeed();
            float seed = (MatchSeed & 0xffff) * (1000f / 65536f);     // the ground's bumps come from the match seed too
            float minR = Mathf.Min(arenaRadii.x, Mathf.Min(arenaRadii.y, arenaRadii.z));

            float[] heights = new float[sx * sz];
            for (int z = 0; z < sz; z++)
            for (int x = 0; x < sx; x++)
            {
                float n = Mathf.PerlinNoise(x * voxelSize * surfaceNoiseScale + seed, z * voxelSize * surfaceNoiseScale + seed);
                heights[x + sx * z] = surfaceHeight + (n - 0.5f) * 2f * surfaceBumpiness;
            }

            groundHeights = heights;
            float[] caves = null;
            if (carveCaves && caveCount > 0) caves = BuildCaves(heights);
            else
            {
                cavePaths.Clear();
                caveKinds.Clear();
                CaveSummary = "no caves";
            }
            Debug.Log("[Terrain] Match seed " + MatchSeed + ": " + CaveSummary);

            float roughAmp = Mathf.Max(0f, surfaceRoughness);
            float roughFreq = rockDetailSize > 0.01f ? 1f / rockDetailSize : 0.3f;
            float roughReach = roughAmp * NoiseWindow;

            // The z slices don't touch each other, so they're filled in parallel (12-02: the world got 12x
            // bigger). RockNoise is plain maths, safe on any thread.
            System.Threading.Tasks.Parallel.For(0, sz, z =>
            {
                for (int y = 0; y < sy; y++)
                for (int x = 0; x < sx; x++)
                {
                    float d;

                    if (y == sy - 1)
                    {
                        d = AirValue;   // open sky, and caps the boundary walls cleanly
                    }
                    else if (y == 0 || x == 0 || z == 0 || x == sx - 1 || z == sz - 1)
                    {
                        d = SolidValue; // indestructible shell: floor plus perimeter walls
                    }
                    else
                    {
                        float px = x * voxelSize, py = y * voxelSize, pz = z * voxelSize;
                        d = heights[x + sx * z] - py;

                        if (carveArena)
                        {
                            float qx = (px - arenaCenter.x) / arenaRadii.x;
                            float qy = (py - arenaCenter.y) / arenaRadii.y;
                            float qz = (pz - arenaCenter.z) / arenaRadii.z;
                            float cave = (Mathf.Sqrt(qx * qx + qy * qy + qz * qz) - 1f) * minR;
                            d = Mathf.Min(d, cave);
                        }

                        if (caves != null)
                        {
                            float cv = caves[x + sx * (y + sy * z)];
                            if (cv < d) d = cv;
                        }

                        // Only near a surface can the noise move the zero crossing, so skip it
                        // elsewhere, and fade it out at the edge of that band so the shortcut is invisible.
                        if (roughAmp > 0.001f && d > -roughReach && d < roughReach)
                        {
                            float window = 1f - Mathf.Abs(d) / roughReach;
                            d += RockNoise.Rock(px, py, pz, roughFreq, rockDetailOctaves, rockJaggedness, rockSeed)
                                 * roughAmp * window;
                        }
                    }

                    density[x + sx * (y + sy * z)] = Mathf.Clamp(d, -ClampValue, ClampValue);
                }
            });
        }

        // ------------------------------------------------------------------ caves (12-02)

        private struct CaveNode
        {
            public Vector3 p;   // the middle of the passage, terrain space
            public float r;     // half its width
        }

        /// <summary>A new seed for a new match: small, so it's easy to copy out of the Console.</summary>
        private static int NewSeed()
        {
            return Random.Range(1, 100000);
        }

        private float CaveRand() { return NextRandom(ref caveRng); }
        private float CaveRand(float a, float b) { return a + (b - a) * NextRandom(ref caveRng); }

        /// <summary>
        /// This match's caves, as a field to merge into the rock (negative = inside a cave). 12-02 later (Jack: no arena,
        /// caves that vary in width, a much bigger world): each cave system opens on the ground as a wide hole, ramps
        /// down and wanders down through the layers (16-28 m at a time, turning, steering off the world's walls, some
        /// stretches steep and some nearly flat, never steeper than ~38 degrees) to a big room in the Deeprock. Each
        /// system has its own usual width, from narrow squeezes to huge, and opens out into caverns along the way; side
        /// passages fork off it and end in rooms of their own. (With carveArena on, the caves keep out of the arena and
        /// some break into it.) Floors are flattened so you can run and slide along them. Everything comes from
        /// MatchSeed, so every player builds the same caves.
        /// </summary>
        private float[] BuildCaves(float[] heights)
        {
            System.Diagnostics.Stopwatch cw = System.Diagnostics.Stopwatch.StartNew();
            cavePaths.Clear();
            caveKinds.Clear();
            caveRng = (uint)MatchSeed * 2654435761u ^ 0x9e3779b9u;
            if (caveRng == 0u) caveRng = 1u;

            float worldX = (sx - 1) * voxelSize, worldZ = (sz - 1) * voxelSize;
            Vector2 middle = new Vector2(worldX, worldZ) * 0.5f;
            Vector2 arenaXZ = new Vector2(arenaCenter.x, arenaCenter.z);
            float arenaR = carveArena ? Mathf.Max(arenaRadii.x, arenaRadii.z) : 0f;
            float wMin = Mathf.Max(3.5f, caveWidth.x), wMax = Mathf.Max(wMin, caveWidth.y);
            List<Vector2> clear = KeepClearPoints();
            List<Vector2> mouths = new List<Vector2>();
            int mains = 0, links = 0, branches = 0;
            float metres = 0f;

            for (int c = 0; c < caveCount; c++)
            {
                // ---- how big this system is: its usual width, from narrow to huge (more narrow-to-medium ones than huge)
                float size = CaveRand();
                float w0 = Mathf.Lerp(wMin, wMax * 0.7f, size * size);
                float r0 = w0 * 0.5f;
                float edge = 4f + Mathf.Max(r0 * 2.2f, wMin);       // its widest caverns stay off the world's walls

                // ---- the opening, clear of the players and of the other openings
                Vector2 mouth = Vector2.zero;
                bool found = false;
                for (int tries = 0; tries < 80 && !found; tries++)
                {
                    mouth = new Vector2(CaveRand(edge, worldX - edge), CaveRand(edge, worldZ - edge));
                    found = FarFromAll(mouth, clear, caveKeepClear + r0) && FarFromAll(mouth, mouths, Mathf.Max(24f, 2f * r0 + 12f)) &&
                            (!carveArena || (mouth - arenaXZ).magnitude > arenaR + r0 + 3f);
                }
                if (!found) continue;
                mouths.Add(mouth);

                float ground = GroundAt(heights, mouth);
                float deep = CaveRand(caveDeepEnd.x, caveDeepEnd.y);
                float heading = CaveRand(0f, Mathf.PI * 2f);

                // ---- control points: just above the ground (that's what opens the hole), a ~35 degree ramp, then wander
                // down. The drop is shared out unevenly between the steps (steep stretches, nearly flat ones), and a
                // step is made longer if it would be steeper than ~38 degrees, so you can always walk it
                List<Vector3> ctrl = new List<Vector3>();
                ctrl.Add(new Vector3(mouth.x, ground + 1.5f, mouth.y));
                float drop = r0 * caveHeight + 3f;
                Vector2 at = ClampToWorld(mouth + new Vector2(Mathf.Cos(heading), Mathf.Sin(heading)) *
                                          (drop / Mathf.Tan(35f * Mathf.Deg2Rad)), edge, worldX, worldZ);
                float y = ground - drop;
                ctrl.Add(new Vector3(at.x, y, at.y));
                float slope = CaveRand(14f, 28f) * Mathf.Deg2Rad;                    // this system's average slope
                float total = Mathf.Max(0f, y - deep);
                int steps = Mathf.Clamp(Mathf.CeilToInt(total / (22f * Mathf.Tan(slope))), 2, 40);
                float[] share = new float[steps];
                float sum = 0f;
                for (int k = 0; k < steps; k++) { share[k] = CaveRand(0.25f, 1.75f); sum += share[k]; }
                // it wanders across the world, not round its edge: each step heads roughly for a goal somewhere inside
                // it (a new one when it gets there, and now and then anyway)
                float inner = edge + 6f;
                Vector2 goal = new Vector2(CaveRand(inner, worldX - inner), CaveRand(inner, worldZ - inner));
                for (int k = 0; k < steps; k++)
                {
                    float len = CaveRand(16f, 28f);
                    if ((goal - at).magnitude < 20f || CaveRand() < 0.25f)
                        goal = new Vector2(CaveRand(inner, worldX - inner), CaveRand(inner, worldZ - inner));
                    Vector2 toGoal = goal - at;
                    heading = Mathf.LerpAngle(heading * Mathf.Rad2Deg, Mathf.Atan2(toGoal.y, toGoal.x) * Mathf.Rad2Deg, 0.5f) * Mathf.Deg2Rad +
                              CaveRand(-0.6f, 0.6f);
                    for (int s = 0; s < 10; s++)                // steer away from the walls (and the arena), toward the middle
                    {
                        Vector2 ahead = at + new Vector2(Mathf.Cos(heading), Mathf.Sin(heading)) * len;
                        if (InsideWorld(ahead, edge, worldX, worldZ) &&
                            (!carveArena || (ahead - arenaXZ).magnitude > arenaR + r0 * 2f + 3f)) break;
                        Vector2 toMid = middle - at;
                        heading = Mathf.LerpAngle(heading * Mathf.Rad2Deg, Mathf.Atan2(toMid.y, toMid.x) * Mathf.Rad2Deg, 0.35f) *
                                  Mathf.Deg2Rad;
                    }
                    float dy = total * share[k] / sum;
                    len = Mathf.Max(len, dy / Mathf.Tan(38f * Mathf.Deg2Rad));
                    at = ClampToWorld(at + new Vector2(Mathf.Cos(heading), Mathf.Sin(heading)) * len, edge, worldX, worldZ);
                    y -= dy;
                    ctrl.Add(new Vector3(at.x, y + (k < steps - 1 ? CaveRand(-1f, 1f) : 0f), at.y));
                }
                int caverns = 1 + (int)(CaveRand() * 3f);           // 1-3 places where it opens out
                CaveNode[] main = Densify(ctrl, r0, r0 * 0.75f, r0 * 1.35f, caverns, true, heights, clear, arenaXZ, arenaR,
                                          worldX, worldZ);
                main = AddRoom(main, CaveRand(caveRoomWidth.x, caveRoomWidth.y) * 0.5f, worldX, worldZ);
                AddCavePath(main, 0, ref metres);
                mains++;

                // ---- into the arena (only with carveArena): from where the cave passes the arena's middle height
                if (carveArena && CaveRand() < caveArenaLink)
                {
                    int best = -1;
                    float bestDy = float.MaxValue;
                    float wantY = arenaCenter.y - arenaRadii.y * 0.2f;
                    for (int i = main.Length / 5; i < main.Length * 4 / 5; i++)
                    {
                        float d = Mathf.Abs(main[i].p.y - wantY);
                        if (d < bestDy) { bestDy = d; best = i; }
                    }
                    if (best >= 0 && bestDy < arenaRadii.y * 0.6f)
                    {
                        Vector3 s = main[best].p;
                        Vector3 inward = new Vector3(arenaXZ.x - s.x, 0f, arenaXZ.y - s.z).normalized;
                        float ry = Mathf.Clamp((s.y - arenaCenter.y) / arenaRadii.y, -1f, 1f);
                        float wall = arenaR * Mathf.Sqrt(Mathf.Max(0f, 1f - ry * ry));
                        float dist = new Vector2(s.x - arenaXZ.x, s.z - arenaXZ.y).magnitude - wall + 2f;
                        if (dist > 1f)
                        {
                            List<Vector3> lc = new List<Vector3> { s, s + inward * dist * 0.5f, s + inward * dist };
                            CaveNode[] link = Densify(lc, main[best].r * 0.85f, main[best].r * 0.7f, main[best].r * 0.9f, 0, false,
                                                      heights, clear, arenaXZ, arenaR, worldX, worldZ, true);
                            AddCavePath(link, 2, ref metres);
                            links++;
                        }
                    }
                }

                // ---- side passages (1 to caveBranches), forking off either side, climbing or dropping, each ending in a
                // room. A few tries each: one that won't fit is thrown away and another way is tried
                int nb = caveBranches > 0 ? Mathf.Min(caveBranches, 1 + (int)(CaveRand() * caveBranches)) : 0;
                for (int b = 0; b < nb; b++)
                    for (int tries = 0; tries < 6; tries++)
                    {
                        int i = (int)CaveRand(main.Length * 0.2f, main.Length * 0.85f);
                        Vector3 s = main[i].p;
                        Vector3 along = main[Mathf.Min(main.Length - 1, i + 2)].p - main[Mathf.Max(0, i - 2)].p;
                        along.y = 0f;
                        if (along.sqrMagnitude < 1e-4f) continue;
                        float turn = (CaveRand() < 0.5f ? -1f : 1f) * CaveRand(40f, 140f);
                        Vector3 side = Quaternion.AngleAxis(turn, Vector3.up) * along.normalized;
                        float rb = Mathf.Max(wMin * 0.5f, main[i].r * CaveRand(0.6f, 1f));
                        float roomR = CaveRand(caveRoomWidth.x, caveRoomWidth.y) * CaveRand(0.3f, 0.45f);
                        Vector3 e = s + side * CaveRand(12f, 30f);
                        Vector2 e2 = new Vector2(e.x, e.z);
                        if (!InsideWorld(e2, 4f + roomR, worldX, worldZ)) continue;
                        if (carveArena && (e2 - arenaXZ).magnitude < arenaR + roomR + 3f) continue;
                        float roof = GroundAt(heights, e2) - roomR * caveHeight - 4f;    // the room stays under the ground
                        float lowest = minDigHeight + 1f + roomR * caveHeight * (1f - caveFlatFloor);
                        e.y = Mathf.Clamp(s.y + (CaveRand() < 0.5f ? -1f : 1f) * CaveRand(3f, 10f), lowest, roof);
                        if (Mathf.Abs(e.y - s.y) > (e2 - new Vector2(s.x, s.z)).magnitude * 0.8f) continue;   // too steep
                        Vector3 mid = (s + e) * 0.5f + Vector3.Cross(side, Vector3.up) * CaveRand(-3f, 3f) * caveWiggle;
                        CaveNode[] br = Densify(new List<Vector3> { s, mid, e }, rb, rb * 0.75f, rb * 1.3f, CaveRand() < 0.4f ? 1 : 0,
                                                false, heights, clear, arenaXZ, arenaR, worldX, worldZ);
                        br = AddRoom(br, roomR, worldX, worldZ);
                        AddCavePath(br, 1, ref metres);
                        branches++;
                        break;
                    }
            }

            // ---- carve every passage into one field, in parallel: each worker takes its own slab of the world (along
            // z), so no two ever write the same sample
            float[] field = new float[density.Length];
            for (int i = 0; i < field.Length; i++) field[i] = 99f;
            List<CaveNode> segA = new List<CaveNode>(), segB = new List<CaveNode>();
            foreach (CaveNode[] n in cavePaths)
                for (int k = 1; k < n.Length; k++) { segA.Add(n[k - 1]); segB.Add(n[k]); }
            int slabs = Mathf.Clamp(System.Environment.ProcessorCount * 2, 2, 32);
            int per = Mathf.CeilToInt(sz / (float)slabs);
            System.Threading.Tasks.Parallel.For(0, slabs, slab =>
            {
                int zLo = slab * per, zHi = Mathf.Min(sz - 1, zLo + per - 1);
                for (int i = 0; i < segA.Count; i++) CarveCaveSegment(field, segA[i], segB[i], zLo, zHi);
            });
            CaveMs = (float)cw.Elapsed.TotalMilliseconds;
            CaveSummary = mains + " caves (" + (carveArena ? links + " into the arena, " : "") + branches + " side passages), " +
                          metres.ToString("0") + " m of passages (" + segA.Count + " pieces), laid out and carved in " +
                          CaveMs.ToString("0") + " ms";
            return field;
        }

        /// <summary>
        /// A smooth passage through the control points (Catmull-Rom; a point every 1.25-3 m, further apart in wide
        /// passages), winding a little from side to side. Its width drifts between rLo and rHi, opens out into
        /// <paramref name="caverns"/> caverns (1.6-2.4 times as wide over ~10-24 m, never in its first or last stretch) and
        /// may narrow to a squeeze (never narrower than caveWidth.x). Kept inside the world, above the floor that can't be
        /// dug, under the ground (except where a cave starts: that's its opening), out of the arena unless it's meant to go
        /// in (inArena false keeps it out), and away from the players where it runs close under the ground.
        /// </summary>
        private CaveNode[] Densify(List<Vector3> ctrl, float r0, float rLo, float rHi, int caverns, bool opensOnGround,
                                   float[] heights, List<Vector2> clear, Vector2 arenaXZ, float arenaR, float worldX, float worldZ,
                                   bool inArena = false)
        {
            List<Vector3> pts = new List<Vector3>();
            float step = Mathf.Clamp(r0 * 0.35f, 1.25f, 3f);
            for (int i = 0; i < ctrl.Count - 1; i++)
            {
                Vector3 p0 = ctrl[Mathf.Max(0, i - 1)], p1 = ctrl[i], p2 = ctrl[i + 1], p3 = ctrl[Mathf.Min(ctrl.Count - 1, i + 2)];
                int n = Mathf.Max(1, Mathf.CeilToInt(Vector3.Distance(p1, p2) / step));
                for (int k = 0; k < n; k++) pts.Add(CatmullRom(p0, p1, p2, p3, (float)k / n));
            }
            pts.Add(ctrl[ctrl.Count - 1]);
            float[] along = new float[pts.Count];
            for (int i = 1; i < pts.Count; i++) along[i] = along[i - 1] + Vector3.Distance(pts[i], pts[i - 1]);
            float length = Mathf.Max(1f, along[pts.Count - 1]);

            // caverns and a possible squeeze: where (metres along), how far each way, how much wider (or narrower)
            int bumps = caverns + (length > 40f && CaveRand() < 0.35f ? 1 : 0);
            float[] bAt = new float[bumps], bHalf = new float[bumps], bGain = new float[bumps];
            for (int b = 0; b < bumps; b++)
            {
                bool squeeze = b >= caverns;
                bAt[b] = length * CaveRand(0.25f, 0.9f);
                bHalf[b] = squeeze ? CaveRand(3f, 6f) : CaveRand(5f, 12f);
                bGain[b] = squeeze ? CaveRand(-0.4f, -0.25f) : CaveRand(0.6f, 1.4f);
            }
            float rFloor = Mathf.Max(1.75f, caveWidth.x * 0.5f);
            float phaseA = CaveRand(0f, 100f), phaseB = CaveRand(0f, 100f), phaseR = CaveRand(0f, 100f);

            CaveNode[] nodes = new CaveNode[pts.Count];
            for (int i = 0; i < pts.Count; i++)
            {
                float s = along[i];
                Vector3 dir = pts[Mathf.Min(pts.Count - 1, i + 1)] - pts[Mathf.Max(0, i - 1)];
                Vector3 sideways = Vector3.Cross(Vector3.up, dir);
                sideways = sideways.sqrMagnitude > 1e-6f ? sideways.normalized : Vector3.right;
                float wig = caveWiggle * Mathf.Clamp01(Mathf.Min(s, length - s) / 6f);   // still at the ends: they join up
                Vector3 p = pts[i] + sideways * (Mathf.PerlinNoise(s * 0.05f, phaseA) - 0.5f) * 8f * wig
                                   + Vector3.up * (Mathf.PerlinNoise(s * 0.07f, phaseB) - 0.5f) * 3f * wig;
                float r = Mathf.Lerp(rLo, rHi, Mathf.PerlinNoise(s * 0.04f, phaseR));
                r = Mathf.Lerp(r0, r, Mathf.Clamp01(s / 10f));                            // the opening keeps the set width
                for (int b = 0; b < bumps; b++)
                {
                    float u = (s - bAt[b]) / bHalf[b];
                    r *= 1f + bGain[b] * Mathf.Exp(-u * u);
                }
                r = Mathf.Max(r, rFloor);
                p = KeepCaveIn(p, r, opensOnGround && s < 12f, heights, clear, arenaXZ, arenaR, worldX, worldZ, inArena);
                nodes[i] = new CaveNode { p = p, r = r };
            }
            return nodes;
        }

        private Vector3 KeepCaveIn(Vector3 p, float r, bool mayOpen, float[] heights, List<Vector2> clear, Vector2 arenaXZ,
                                   float arenaR, float worldX, float worldZ, bool inArena)
        {
            Vector2 q = new Vector2(p.x, p.z);
            if (carveArena && !inArena)
            {
                Vector2 off = q - arenaXZ;
                float need = arenaR + r + 2.5f;
                if (off.magnitude < need) q = arenaXZ + (off.sqrMagnitude > 1e-4f ? off.normalized : Vector2.right) * need;
            }
            float ground = GroundAt(heights, q);
            if (ground - p.y < r * caveHeight + 4f)              // close under the ground: not under a player's feet
                foreach (Vector2 c in clear)
                {
                    Vector2 off = q - c;
                    float need = caveKeepClear + r;
                    if (off.magnitude < need) q = c + (off.sqrMagnitude > 1e-4f ? off.normalized : Vector2.right) * need;
                }
            q = ClampToWorld(q, 3f + r, worldX, worldZ);
            ground = GroundAt(heights, q);
            float lowest = minDigHeight + 1f + r * caveHeight * (1f - caveFlatFloor);
            float y = Mathf.Max(p.y, lowest);
            if (!mayOpen) y = Mathf.Min(y, Mathf.Max(lowest, ground - r * caveHeight - 3f));   // keep a roof over it
            return new Vector3(q.x, y, q.y);
        }

        /// <summary>Ends a passage in a big room: it carries on a little way, widening to roomR, and rounds off.</summary>
        private CaveNode[] AddRoom(CaveNode[] n, float roomR, float worldX, float worldZ)
        {
            if (n.Length < 2) return n;
            Vector3 end = n[n.Length - 1].p;
            Vector3 dir = end - n[n.Length - 2].p;
            dir.y = 0f;
            dir = dir.sqrMagnitude > 1e-4f ? dir.normalized : Vector3.forward;
            float rEnd = n[n.Length - 1].r;
            List<CaveNode> list = new List<CaveNode>(n);
            float step = Mathf.Clamp(roomR * 0.3f, 1.25f, 3f);
            int steps = Mathf.Max(2, Mathf.CeilToInt(roomR * 1.2f / step));
            for (int k = 1; k <= steps; k++)
            {
                float f = (float)k / steps;
                float r = Mathf.Lerp(rEnd, roomR, Mathf.Sin(f * Mathf.PI * 0.5f));
                Vector3 p = end + dir * (roomR * 1.2f * f);
                Vector2 q = ClampToWorld(new Vector2(p.x, p.z), 3f + r, worldX, worldZ);
                float lowest = minDigHeight + 1f + r * caveHeight * (1f - caveFlatFloor);
                float roof = groundHeights != null ? GroundAt(groundHeights, q) - r * caveHeight - 3f : float.MaxValue;
                list.Add(new CaveNode { p = new Vector3(q.x, Mathf.Clamp(p.y, lowest, Mathf.Max(lowest, roof)), q.y), r = r });
            }
            return list.ToArray();
        }

        private void AddCavePath(CaveNode[] n, int kind, ref float metres)
        {
            if (n == null || n.Length < 2) return;
            cavePaths.Add(n);
            caveKinds.Add(kind);
            for (int i = 1; i < n.Length; i++) metres += Vector3.Distance(n[i - 1].p, n[i].p);
        }

        /// <summary>
        /// One stretch of passage into the field, only the samples between zLo and zHi (one worker's slab): a tube from a
        /// to b whose width blends between theirs, its height caveHeight of its width, the bottom filled in to a flat
        /// floor (caveFlatFloor). Only the samples near it are touched. Runs on worker threads: plain maths only.
        /// </summary>
        private void CarveCaveSegment(float[] field, CaveNode a, CaveNode b, int zLo, int zHi)
        {
            float rm = Mathf.Max(a.r, b.r), pad = rm + 1.5f;
            float below0 = rm * caveHeight * (1f - caveFlatFloor) + 1.5f, above = rm * caveHeight + 1.5f;
            Vector3 lo = Vector3.Min(a.p, b.p) - new Vector3(pad, below0, pad), hi = Vector3.Max(a.p, b.p) + new Vector3(pad, above, pad);
            int z0 = Mathf.Max(Mathf.Max(1, zLo), Mathf.FloorToInt(lo.z / voxelSize));
            int z1 = Mathf.Min(Mathf.Min(sz - 2, zHi), Mathf.CeilToInt(hi.z / voxelSize));
            if (z0 > z1) return;
            int x0 = Mathf.Max(1, Mathf.FloorToInt(lo.x / voxelSize)), x1 = Mathf.Min(sx - 2, Mathf.CeilToInt(hi.x / voxelSize));
            int y0 = Mathf.Max(1, Mathf.FloorToInt(lo.y / voxelSize)), y1 = Mathf.Min(sy - 2, Mathf.CeilToInt(hi.y / voxelSize));
            Vector3 ab = b.p - a.p;
            float len2 = Mathf.Max(1e-6f, ab.sqrMagnitude);
            float invH = 1f / Mathf.Max(0.2f, caveHeight);
            float below = caveHeight * (1f - caveFlatFloor);    // the floor sits this share of the width below the middle
            for (int z = z0; z <= z1; z++)
            for (int y = y0; y <= y1; y++)
            for (int x = x0; x <= x1; x++)
            {
                float px = x * voxelSize, py = y * voxelSize, pz = z * voxelSize;
                float t = ((px - a.p.x) * ab.x + (py - a.p.y) * ab.y + (pz - a.p.z) * ab.z) / len2;
                t = t < 0f ? 0f : (t > 1f ? 1f : t);
                float cx = a.p.x + ab.x * t, cy = a.p.y + ab.y * t, cz = a.p.z + ab.z * t;
                float r = a.r + (b.r - a.r) * t;
                float dx = px - cx, dy = (py - cy) * invH, dz = pz - cz;
                float d = Mathf.Sqrt(dx * dx + dy * dy + dz * dz) - r;
                float floor = (cy - r * below) - py;           // > 0 under the floor
                if (floor > d) d = floor;
                int i = x + sx * (y + sy * z);
                if (d < field[i]) field[i] = d;
            }
        }

        private static Vector3 CatmullRom(Vector3 p0, Vector3 p1, Vector3 p2, Vector3 p3, float t)
        {
            float t2 = t * t, t3 = t2 * t;
            return 0.5f * (2f * p1 + (p2 - p0) * t + (2f * p0 - 5f * p1 + 4f * p2 - p3) * t2 + (3f * p1 - p0 - 3f * p2 + p3) * t3);
        }

        private float GroundAt(float[] heights, Vector2 q)
        {
            int x = Mathf.Clamp(Mathf.RoundToInt(q.x / voxelSize), 0, sx - 1);
            int z = Mathf.Clamp(Mathf.RoundToInt(q.y / voxelSize), 0, sz - 1);
            return heights[x + sx * z];
        }

        private static bool InsideWorld(Vector2 q, float edge, float worldX, float worldZ)
        {
            return q.x >= edge && q.y >= edge && q.x <= worldX - edge && q.y <= worldZ - edge;
        }

        private static Vector2 ClampToWorld(Vector2 q, float edge, float worldX, float worldZ)
        {
            return new Vector2(Mathf.Clamp(q.x, edge, worldX - edge), Mathf.Clamp(q.y, edge, worldZ - edge));
        }

        private static bool FarFromAll(Vector2 q, List<Vector2> points, float distance)
        {
            foreach (Vector2 p in points)
                if ((q - p).sqrMagnitude < distance * distance) return false;
            return true;
        }

        /// <summary>Where the players and the test target stand (terrain space, x/z): no cave opens next to them.</summary>
        private List<Vector2> KeepClearPoints()
        {
            List<Vector2> list = new List<Vector2>();
            foreach (PlayerMotor m in FindObjectsByType<PlayerMotor>(FindObjectsSortMode.None))
            {
                Vector3 p = transform.InverseTransformPoint(m.transform.position);
                list.Add(new Vector2(p.x, p.z));
            }
            foreach (TargetDummy d in FindObjectsByType<TargetDummy>(FindObjectsSortMode.None))
            {
                Vector3 p = transform.InverseTransformPoint(d.transform.position);
                list.Add(new Vector2(p.x, p.z));
            }
            return list;
        }

        /// <summary>
        /// Builds a brand-new world while playing (new caves and ground, by the same rules as a new match), to try out
        /// maps. Put a seed from the Console in Cave Seed first to bring back one you liked. Everyone is put back on
        /// top of the new ground.
        /// </summary>
        [ContextMenu("New map (while playing)")]
        public void NewMap()
        {
            if (density == null || chunks == null) return;     // only while playing
            foreach (TerrainChunk c in chunks)
                if (c != null)
                {
                    c.gameObject.SetActive(false);      // out of physics now (Destroy waits for the end of the frame)
                    Destroy(c.gameObject);
                }
            dirty.Clear();
            queue.Clear();
            watch.Restart();
            Generate();
            BuildChunks();
            GenerationMs = (float)watch.Elapsed.TotalMilliseconds;
            LiftOntoGround();
            Debug.Log("[Terrain] New map built in " + GenerationMs.ToString("0") + " ms");
        }

        /// <summary>
        /// Puts every player and test target on top of the ground where they stand (x/z): at the start of the match,
        /// and after a new map.
        /// </summary>
        private void LiftOntoGround()
        {
            if (density == null) return;
            Physics.SyncTransforms();
            foreach (PlayerMotor m in FindObjectsByType<PlayerMotor>(FindObjectsSortMode.None))
            {
                Vector3 g;
                if (GroundBelow(m.transform.position, out g)) m.Teleport(g + Vector3.up * 0.1f);
            }
            foreach (TargetDummy d in FindObjectsByType<TargetDummy>(FindObjectsSortMode.None))
            {
                Vector3 g;
                if (GroundBelow(d.transform.position, out g)) d.transform.position = g;
            }
            Physics.SyncTransforms();
        }

        /// <summary>The top of the rock straight below the sky at this x/z (world space).</summary>
        private bool GroundBelow(Vector3 at, out Vector3 ground)
        {
            float top = transform.position.y + WorldSize.y + 2f;
            RaycastHit[] hits = Physics.RaycastAll(new Vector3(at.x, top, at.z), Vector3.down, WorldSize.y + 4f, ~0,
                                                   QueryTriggerInteraction.Ignore);
            float best = float.MaxValue;
            ground = at;
            foreach (RaycastHit h in hits)
                if (h.distance < best && h.collider.GetComponent<TerrainChunk>() != null)
                {
                    best = h.distance;
                    ground = h.point;
                }
            if (best < float.MaxValue) return true;
            if (groundHeights == null) return false;
            Vector3 p = transform.InverseTransformPoint(at);
            ground = transform.TransformPoint(new Vector3(p.x, GroundAt(groundHeights, new Vector2(p.x, p.z)) + 0.5f, p.z));
            return true;
        }

        private void OnDrawGizmosSelected()
        {
            // the caves' centre lines (orange = from the ground down, cyan = side passage, magenta = into the arena)
            for (int i = 0; i < cavePaths.Count; i++)
            {
                Gizmos.color = caveKinds[i] == 0 ? new Color(1f, 0.6f, 0.1f) : caveKinds[i] == 1 ? Color.cyan : Color.magenta;
                CaveNode[] n = cavePaths[i];
                for (int k = 1; k < n.Length; k++)
                    Gizmos.DrawLine(transform.TransformPoint(n[k - 1].p), transform.TransformPoint(n[k].p));
                Gizmos.DrawWireSphere(transform.TransformPoint(n[n.Length - 1].p), n[n.Length - 1].r);
            }
        }

        private void BuildChunks()
        {
            chunks = new TerrainChunk[chunksX, chunksY, chunksZ];
            float chunkWorld = cellsPerChunk * voxelSize;
            bakeList.Clear();

            for (int cz = 0; cz < chunksZ; cz++)
            for (int cy = 0; cy < chunksY; cy++)
            for (int cx = 0; cx < chunksX; cx++)
            {
                GameObject go = new GameObject("Chunk " + cx + "_" + cy + "_" + cz);
                go.layer = gameObject.layer;
                go.transform.SetParent(transform, false);
                go.transform.localPosition = new Vector3(cx, cy, cz) * chunkWorld;

                TerrainChunk chunk = go.AddComponent<TerrainChunk>();
                chunk.Init(this, cx, cy, cz);
                if (chunk.BuildMesh()) bakeList.Add(chunk);
                chunks[cx, cy, cz] = chunk;
            }

            BakeColliders(bakeList);
        }

        // ------------------------------------------------------------------ fracture fragments

        /// <summary>Deterministic xorshift, so a blast's shape depends only on where it happened.</summary>
        private static float NextRandom(ref uint state)
        {
            state ^= state << 13;
            state ^= state >> 17;
            state ^= state << 5;
            return (state & 0xffffff) * (1f / 16777216f);
        }

        /// <summary>A direction spread evenly over the sphere (picking each axis at random would
        /// bunch them toward the corners of a cube).</summary>
        private static Vector3 RandomUnit(ref uint state)
        {
            float u = NextRandom(ref state) * 2f - 1f;
            float a = NextRandom(ref state) * Mathf.PI * 2f;
            float ring = Mathf.Sqrt(Mathf.Max(0f, 1f - u * u));
            return new Vector3(ring * Mathf.Cos(a), u, ring * Mathf.Sin(a));
        }

        /// <summary>A uniformly random rotation (Shoemake's method).</summary>
        private static Quaternion RandomRotation(ref uint state)
        {
            float u1 = NextRandom(ref state);
            float u2 = NextRandom(ref state) * Mathf.PI * 2f;
            float u3 = NextRandom(ref state) * Mathf.PI * 2f;
            float a = Mathf.Sqrt(1f - u1), b = Mathf.Sqrt(u1);
            return new Quaternion(a * Mathf.Sin(u2), a * Mathf.Cos(u2), b * Mathf.Sin(u3), b * Mathf.Cos(u3));
        }

        /// <summary>The i-th of n directions laid out evenly on a sphere (Fibonacci spiral). Starting
        /// every fragment from even coverage guarantees it is a closed shape before it's jittered.</summary>
        private static Vector3 FibonacciDirection(int i, int n)
        {
            float y = 1f - (i + 0.5f) * 2f / n;
            float r = Mathf.Sqrt(Mathf.Max(0f, 1f - y * y));
            float phi = i * 2.39996323f;   // the golden angle
            return new Vector3(Mathf.Cos(phi) * r, y, Mathf.Sin(phi) * r);
        }

        /// <summary>
        /// Adds one fracture fragment: a convex polyhedron of <paramref name="facets"/> planes around
        /// <paramref name="center"/>, randomly turned, unevenly spaced and optionally squashed into a slab.
        /// </summary>
        private void AddPiece(ref int count, Vector3 center, float size, int facets, float slab,
                              ref uint rng, Vector3 blastCenter, ref float maxExtent)
        {
            if (count >= MaxPieces) return;

            Quaternion turn = RandomRotation(ref rng);
            Vector3 squashAxis = RandomUnit(ref rng);
            int start = count * MaxFacets;

            for (int f = 0; f < facets; f++)
            {
                Vector3 n = turn * FibonacciDirection(f, facets) + RandomUnit(ref rng) * FacetJitter;
                n.Normalize();

                float uneven = 1f + (NextRandom(ref rng) * 2f - 1f) * digFaceVariation;
                float squash = 1f - slab * Mathf.Abs(Vector3.Dot(n, squashAxis));

                PlaneNormal[start + f] = n;
                PlaneOffset[start + f] = size * uneven * squash;
            }

            PieceCenter[count] = center;
            PieceBound[count] = size * PieceBoundScale;
            PieceFacets[count] = facets;

            float reach = (center - blastCenter).magnitude + PieceBound[count];
            if (reach > maxExtent) maxExtent = reach;
            count++;
        }

        /// <summary>
        /// Lays out every fragment this dig breaks off: a central one, a few more around it, and for
        /// bombs a ring of small chips near the rim. Returns how many, and the furthest any reaches.
        /// </summary>
        private int BuildPieces(Vector3 c, float radius, int seed, out float maxExtent)
        {
            int count = 0;
            maxExtent = 0f;

            // A pickaxe bite is small enough that too many fragments just read as mush, and the
            // player has to be able to predict where their swing lands.
            bool small = radius < 2f;

            int fragments = Mathf.Clamp(digFragments, 1, 6);
            if (small) fragments = Mathf.Min(fragments, 2);
            int facets = Mathf.Clamp(digFacets, 4, MaxFacets);
            float minSize = Mathf.Min(digFragmentMinSize, digFragmentMaxSize);
            float maxSize = Mathf.Max(digFragmentMinSize, digFragmentMaxSize);

            uint rng = (uint)seed | 1u;
            for (int k = 0; k < fragments; k++)
            {
                Vector3 center;
                float size;
                if (k == 0)
                {
                    center = c;
                    size = radius * digCoreSize;
                }
                else
                {
                    Vector3 dir = RandomUnit(ref rng);
                    float dist = radius * digFragmentSpread * (0.45f + 0.55f * NextRandom(ref rng));
                    center = c + dir * dist;
                    size = radius * Mathf.Lerp(minSize, maxSize, NextRandom(ref rng));
                }
                AddPiece(ref count, center, size, facets, digSlabbiness, ref rng, c, ref maxExtent);
            }

            // Chips come from their own stream, so changing the chip count never reshuffles the
            // big fragments.
            int chips = small ? 0 : Mathf.Clamp(digRimChips, 0, MaxPieces - count);
            uint chipRng = ((uint)seed ^ 0x5A5A5A5u) | 1u;
            int chipFacets = Mathf.Max(5, facets - 1);

            for (int k = 0; k < chips; k++)
            {
                Vector3 dir = RandomUnit(ref chipRng);
                Vector3 center = c + dir * radius * ChipShell * (0.9f + 0.2f * NextRandom(ref chipRng));
                float size = radius * Mathf.Lerp(ChipMinSize, ChipMaxSize, NextRandom(ref chipRng));
                AddPiece(ref count, center, size, chipFacets, 0f, ref chipRng, c, ref maxExtent);
            }

            return count;
        }

        // ------------------------------------------------------------------ digging

        /// <summary>
        /// Break rock out of the world, then clear anything the dig left floating. Returns how
        /// many rock samples went (later: the ammo payout).
        ///
        /// The hole is the union of the fracture fragments from BuildPieces - see the class summary.
        /// Its shape comes from the position, so it's the same on every machine.
        /// </summary>
        public int Dig(Vector3 worldCenter, float radius)
        {
            if (density == null || radius <= 0f) return 0;

            Vector3 c = transform.InverseTransformPoint(worldCenter);
            float inv = 1f / voxelSize;

            float maxExtent;
            int pieces = BuildPieces(c, radius, RockNoise.SeedFromPosition(c), out maxExtent);
            float outer = maxExtent + voxelSize;

            // Samples on the outer shell (index 0 and max) are never touched: that's the
            // indestructible boundary that stops the arena growing forever.
            int x0 = Mathf.Max(1, Mathf.FloorToInt((c.x - outer) * inv));
            int x1 = Mathf.Min(sx - 2, Mathf.CeilToInt((c.x + outer) * inv));
            int y0 = Mathf.Max(Mathf.Max(1, floorY), Mathf.FloorToInt((c.y - outer) * inv));
            int y1 = Mathf.Min(sy - 2, Mathf.CeilToInt((c.y + outer) * inv));
            int z0 = Mathf.Max(1, Mathf.FloorToInt((c.z - outer) * inv));
            int z1 = Mathf.Min(sz - 2, Mathf.CeilToInt((c.z + outer) * inv));
            if (x0 > x1 || y0 > y1 || z0 > z1) return 0;

            int removed = 0;
            bool changed = false;

            for (int z = z0; z <= z1; z++)
            for (int y = y0; y <= y1; y++)
            for (int x = x0; x <= x1; x++)
            {
                float px = x * voxelSize, py = y * voxelSize, pz = z * voxelSize;

                // Distance to the nearest fragment. Taking the minimum over fragments is a union -
                // the hole is everything inside ANY of them. Inside one fragment, taking the maximum
                // over its planes is an intersection - that's what makes each one a solid with flat
                // faces. A fragment's value only ever rises as planes are added, so the moment it
                // can't beat the current best it's abandoned.
                float s = float.MaxValue;
                for (int k = 0; k < pieces; k++)
                {
                    float rx = px - PieceCenter[k].x;
                    float ry = py - PieceCenter[k].y;
                    float rz = pz - PieceCenter[k].z;

                    float piece = Mathf.Sqrt(rx * rx + ry * ry + rz * rz) - PieceBound[k];
                    if (piece >= s) continue;

                    int first = k * MaxFacets;
                    int last = first + PieceFacets[k];
                    for (int f = first; f < last; f++)
                    {
                        Vector3 n = PlaneNormal[f];
                        float plane = n.x * rx + n.y * ry + n.z * rz - PlaneOffset[f];
                        if (plane > piece)
                        {
                            piece = plane;
                            if (piece >= s) break;
                        }
                    }

                    if (piece < s) s = piece;
                }

                int i = x + sx * (y + sy * z);
                float old = density[i];
                if (s < old)
                {
                    if (old > 0f && s <= 0f) removed++;
                    density[i] = Mathf.Max(s, -ClampValue);
                    changed = true;
                }
            }

            if (changed)
            {
                MarkDirty(x0, y0, z0, x1, y1, z1);
                if (removeFloatingRock) RemoveFloatingRock(x0 - 1, y0 - 1, z0 - 1, x1 + 1, y1 + 1, z1 + 1);
            }

            if (OnDug != null) OnDug(worldCenter, radius, removed);
            return removed;
        }

        // ------------------------------------------------------------------ floating rock

        /// <summary>
        /// Starting from every bit of rock around the crater, flood-fill through connected rock.
        /// If the fill reaches something anchored (the world's shell, the undiggable floor, or rock
        /// buried deep inside solid ground), that piece is supported. If it runs out of rock first,
        /// it's floating - delete it.
        /// </summary>
        private void RemoveFloatingRock(int x0, int y0, int z0, int x1, int y1, int z1)
        {
            if (visitMark == null || visitMark.Length != density.Length)
            {
                visitMark = new int[density.Length];
                markCounter = 0;
            }
            if (floodQueue == null || floodQueue.Length < maxFloatingPieceSamples + 8)
                floodQueue = new int[maxFloatingPieceSamples + 8];

            if (markCounter > int.MaxValue - 1000000)
            {
                System.Array.Clear(visitMark, 0, visitMark.Length);
                markCounter = 0;
            }
            int digBase = markCounter + 1;

            x0 = Mathf.Max(1, x0); y0 = Mathf.Max(1, y0); z0 = Mathf.Max(1, z0);
            x1 = Mathf.Min(sx - 2, x1); y1 = Mathf.Min(sy - 2, y1); z1 = Mathf.Min(sz - 2, z1);

            for (int z = z0; z <= z1; z++)
            for (int y = y0; y <= y1; y++)
            for (int x = x0; x <= x1; x++)
            {
                int i = x + sx * (y + sy * z);
                if (density[i] <= 0f) continue;
                if (visitMark[i] >= digBase) continue;

                markCounter++;
                FloodFrom(i, digBase, markCounter);
            }
        }

        private void FloodFrom(int start, int digBase, int id)
        {
            int layer = sx * sy;
            int head = 0, tail = 0;
            floodQueue[tail++] = start;
            visitMark[start] = id;

            bool supported = false;
            int minX = int.MaxValue, minY = int.MaxValue, minZ = int.MaxValue;
            int maxX = int.MinValue, maxY = int.MinValue, maxZ = int.MinValue;

            while (head < tail && !supported)
            {
                int i = floodQueue[head++];
                int x = i % sx;
                int t = i / sx;
                int y = t % sy;
                int z = t / sy;

                if (x < minX) minX = x;
                if (x > maxX) maxX = x;
                if (y < minY) minY = y;
                if (y > maxY) maxY = y;
                if (z < minZ) minZ = z;
                if (z > maxZ) maxZ = z;

                if (IsAnchor(x, y, z, i)) { supported = true; break; }

                for (int n = 0; n < 6; n++)
                {
                    int j;
                    switch (n)
                    {
                        case 0: if (x + 1 >= sx) continue; j = i + 1; break;
                        case 1: if (x - 1 < 0) continue; j = i - 1; break;
                        case 2: if (y + 1 >= sy) continue; j = i + sx; break;
                        case 3: if (y - 1 < 0) continue; j = i - sx; break;
                        case 4: if (z + 1 >= sz) continue; j = i + layer; break;
                        default: if (z - 1 < 0) continue; j = i - layer; break;
                    }

                    if (density[j] <= 0f) continue;

                    int mark = visitMark[j];
                    if (mark == id) continue;
                    if (mark >= digBase) { supported = true; break; }
                    if (tail >= maxFloatingPieceSamples) { supported = true; break; }

                    visitMark[j] = id;
                    floodQueue[tail++] = j;
                }
            }

            if (supported) return;

            for (int k = 0; k < tail; k++) density[floodQueue[k]] = AirValue;

            MarkDirty(minX, minY, minZ, maxX, maxY, maxZ);
            FloatingPiecesRemoved++;

            if (OnFloatingRockRemoved != null)
            {
                Vector3 centre = new Vector3(minX + maxX, minY + maxY, minZ + maxZ) * (0.5f * voxelSize);
                OnFloatingRockRemoved(transform.TransformPoint(centre), tail);
            }
        }

        private bool IsAnchor(int x, int y, int z, int i)
        {
            if (x == 0 || z == 0 || y == 0 || x == sx - 1 || z == sz - 1) return true; // the shell
            if (y < floorY) return true;                                                // undiggable floor
            return density[i] >= anchorDepth;                                           // deep in solid ground
        }

        // ------------------------------------------------------------------ rebuilding

        private void MarkDirty(int x0, int y0, int z0, int x1, int y1, int z1)
        {
            int n = cellsPerChunk;
            int cx0 = Mathf.Max(0, FloorDiv(x0 - 2, n)), cx1 = Mathf.Min(chunksX - 1, FloorDiv(x1 + 1, n));
            int cy0 = Mathf.Max(0, FloorDiv(y0 - 2, n)), cy1 = Mathf.Min(chunksY - 1, FloorDiv(y1 + 1, n));
            int cz0 = Mathf.Max(0, FloorDiv(z0 - 2, n)), cz1 = Mathf.Min(chunksZ - 1, FloorDiv(z1 + 1, n));

            for (int cz = cz0; cz <= cz1; cz++)
            for (int cy = cy0; cy <= cy1; cy++)
            for (int cx = cx0; cx <= cx1; cx++)
                dirty.Add(chunks[cx, cy, cz]);
        }

        private static int FloorDiv(int a, int b)
        {
            return a >= 0 ? a / b : -((-a + b - 1) / b);
        }

        private void LateUpdate()
        {
            if (dirty.Count == 0)
            {
                LastFrameRebuildMs = 0f;
                return;
            }

            queue.Clear();
            queue.AddRange(dirty);

            if (queue.Count > 1)
            {
                Camera cam = Camera.main;
                sortFrom = cam != null ? cam.transform.position : transform.position;
                queue.Sort(byDistance);
            }

            watch.Restart();
            bakeList.Clear();
            int built = 0;

            for (int i = 0; i < queue.Count; i++)
            {
                if (built > 0 && watch.Elapsed.TotalMilliseconds >= rebuildBudgetMs) break;

                TerrainChunk chunk = queue[i];
                dirty.Remove(chunk);
                if (chunk.BuildMesh()) bakeList.Add(chunk);
                built++;
            }

            float meshMs = (float)watch.Elapsed.TotalMilliseconds;
            BakeColliders(bakeList);

            LastFrameRebuildMs = (float)watch.Elapsed.TotalMilliseconds;
            float perChunk = meshMs / built;
            AverageChunkMs = AverageChunkMs <= 0f ? perChunk : Mathf.Lerp(AverageChunkMs, perChunk, 0.1f);
        }

        /// <summary>
        /// Baking a mesh into a physics collider is the slowest part of a rebuild. Physics.BakeMesh
        /// is safe to run off the main thread, so bake every changed chunk in parallel, then hand
        /// the finished colliders over - Unity reuses the baked data instead of baking again.
        /// </summary>
        private static void BakeColliders(List<TerrainChunk> list)
        {
            if (list.Count == 0) return;

            NativeArray<EntityId> ids = new NativeArray<EntityId>(list.Count, Allocator.TempJob);
            for (int i = 0; i < list.Count; i++) ids[i] = list[i].Mesh.GetEntityId();

            BakeJob job = new BakeJob { meshIds = ids, options = TerrainChunk.CookingOptions };
            job.Schedule(list.Count, 1).Complete();
            ids.Dispose();

            for (int i = 0; i < list.Count; i++) list[i].ApplyCollider();
        }

        private struct BakeJob : IJobParallelFor
        {
            [ReadOnly] public NativeArray<EntityId> meshIds;
            public MeshColliderCookingOptions options;

            public void Execute(int index)
            {
                Physics.BakeMesh(meshIds[index], false, options);
            }
        }

        private int CompareByDistance(TerrainChunk a, TerrainChunk b)
        {
            return (a.Center - sortFrom).sqrMagnitude.CompareTo((b.Center - sortFrom).sqrMagnitude);
        }
    }
}
