using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;
using Object = UnityEngine.Object;

namespace SuperDestroyer
{
    // Derived graphics only. No planet copies, camera state or hologram resources
    // are serialized; the live map's complete PlanetTile identity is authoritative.
    public sealed class GalacticPlanetHologramSnapshot
    {
        public int tileId = -1, layerId = -1, sourceTileCount, mappedTiles, sourcePolygonVertices;
        public int vertexCount, triangleCount, meshChunks, lastDrawFrame = -1, drawCalls, cacheBuilds;
        public bool powered, supported, geometryReady, operatorFacing, turning;
        public int operatorPawnId = -1;
        public Vector3 tileNormal, viewerDirection, facingDirection, displayedTileDirection, scanlineAxis, anchorCenter, center;
        public Quaternion orientation = Quaternion.identity, targetOrientation = Quaternion.identity;
        public float radius, depthOffset, turnProgress = 1f;
        public float authoredRadius, displayRadiusScale, projectionLowering, rimOuterRadiusScale, groundGlowAlpha;
        public bool naturalPalette, waterBackfill, scanlines, rimGlow;
        public int nativePaletteCount, nativePaletteReadbacks, landTiles, waterTiles, hillTiles;
        public int scanlineVertexCount, scanlineTriangleCount;
        public int rimVertexCount, rimTriangleCount;
        public float effectTime, scanPhase, warbleScale = 1f, renderedRadius, maximumWarpScale;
        public Color waterColor, rimGlowColor;
        public string waterTexture, paletteFailure;
        internal GalacticPlanetHologramSnapshot Copy() => (GalacticPlanetHologramSnapshot)MemberwiseClone();
    }

    public sealed class GalacticPlanetNativePalette
    {
        public string textureName;
        public int sourceWidth, sourceHeight, sampleWidth, sampleHeight;
        public Color color;
        internal GalacticPlanetNativePalette Copy() => (GalacticPlanetNativePalette)MemberwiseClone();
    }

    public static class GalacticPlanetHologram
    {
        const int ChunkVertexLimit = 32000;
        const float WarbleAmplitude = .003f, MaximumWarpScale = 1f + WarbleAmplitude;
        const float DisplayRadiusScale = .93f, ProjectionLowering = .15f, RimOuterRadiusScale = 1.08f;
        const int PaletteSampleSize = 16, RimSegments = 64;
        static readonly Color RimGlowColor = new Color(.90f, .98f, .86f, .17f);
        static readonly Dictionary<PlanetLayer, Geometry> GeometryByLayer = new Dictionary<PlanetLayer, Geometry>();
        static readonly Dictionary<int, GalacticPlanetHologramSnapshot> Views = new Dictionary<int, GalacticPlanetHologramSnapshot>();
        static World cachedWorld;
        static Material planetMaterial, unknownMaterial, glowMaterial, markerMaterial, rimMaterial;
        static Texture2D glowTexture;
        static Mesh unknownSphere;
        static Mesh rimMesh;
        static readonly Dictionary<Texture, GalacticPlanetNativePalette> NativePalettes = new Dictionary<Texture, GalacticPlanetNativePalette>();
        static int paletteReadFrame = -1, paletteReadbacks;
        static string paletteFailure;
        static Color32 waterMeshColor;
        static bool waterMeshColored;
        static MaterialPropertyBlock glowProperties;
        static int cacheBuilds;

        sealed class Geometry
        {
            internal readonly PlanetLayer layer;
            internal readonly int total;
            internal readonly List<Mesh> chunks = new List<Mesh>();
            readonly List<Vector3> vertices = new List<Vector3>(ChunkVertexLimit);
            readonly List<Color32> colors = new List<Color32>(ChunkVertexLimit);
            readonly List<int> triangles = new List<int>(ChunkVertexLimit * 3);
            readonly List<Vector3> polygon = new List<Vector3>(8);
            internal int cursor, vertexCount, triangleCount, polygonVertices, builtFrame = -1, landTiles, waterTiles, hillTiles;
            internal bool complete;

            internal Geometry(PlanetLayer layer) { this.layer = layer; total = layer.TilesCount; }

            internal void BuildSome()
            {
                if (complete || builtFrame == Time.frameCount) return;
                builtFrame = Time.frameCount;
                Stopwatch budget = Stopwatch.StartNew();
                int processed = 0;
                while (cursor < total && processed < 2048 && budget.ElapsedMilliseconds < 6)
                {
                    int index = cursor;
                    if (!TryTileColor(layer[layer.PlanetTileForID(index)], out Color32 color)) break;
                    cursor++;
                    processed++;
                    PlanetTile tile = layer.PlanetTileForID(index);
                    polygon.Clear();
                    layer.GetTileVertices(tile, polygon);
                    if (polygon.Count < 3) continue;
                    if (vertices.Count + polygon.Count + 1 > ChunkVertexLimit) Flush();
                    Vector3 center = layer.GetTileCenter(tile).normalized;
                    if (center.sqrMagnitude < .5f) continue;
                    Tile sourceTile = layer[tile];
                    if (sourceTile?.PrimaryBiome?.isWaterBiome == true || sourceTile?.PrimaryBiome == null) waterTiles++; else landTiles++;
                    if (sourceTile != null && (int)sourceTile.hilliness >= (int)Hilliness.SmallHills && sourceTile.PrimaryBiome?.isWaterBiome != true) hillTiles++;
                    int first = vertices.Count;
                    vertices.Add(center); colors.Add(color);
                    for (int i = 0; i < polygon.Count; i++)
                    { vertices.Add(polygon[i].normalized); colors.Add(color); }
                    for (int i = 0; i < polygon.Count; i++)
                    {
                        int a = first + 1 + i, b = first + 1 + (i + 1) % polygon.Count;
                        // Build consistently outward-facing fans, including pentagons.
                        if (Vector3.Dot(Vector3.Cross(vertices[a] - center, vertices[b] - center), center) < 0)
                        { int swap = a; a = b; b = swap; }
                        triangles.Add(first); triangles.Add(a); triangles.Add(b);
                        triangleCount++;
                    }
                    polygonVertices += polygon.Count;
                    vertexCount += polygon.Count + 1;
                }
                if (cursor >= total) { Flush(); complete = true; }
            }

            void Flush()
            {
                if (vertices.Count == 0) return;
                Mesh mesh = new Mesh { name = "SD_WarTablePlanet_" + layer.LayerID + "_" + chunks.Count };
                mesh.SetVertices(vertices); mesh.SetColors(colors); mesh.SetTriangles(triangles, 0);
                mesh.RecalculateBounds();
                chunks.Add(mesh);
                vertices.Clear(); colors.Clear(); triangles.Clear();
            }

            internal void Dispose()
            {
                foreach (Mesh mesh in chunks) if (mesh != null) Object.Destroy(mesh);
                chunks.Clear(); vertices.Clear(); colors.Clear(); triangles.Clear();
            }
        }

        public static void Reset()
        {
            Geometry[] old = GeometryByLayer.Values.ToArray();
            GeometryByLayer.Clear(); Views.Clear(); cachedWorld = null; cacheBuilds = 0;
            NativePalettes.Clear(); paletteReadFrame = -1; paletteReadbacks = 0; paletteFailure = null;
            Action dispose = () => { foreach (Geometry geometry in old) geometry.Dispose(); };
            if (UnityData.IsInMainThread) dispose(); else LongEventHandler.ExecuteWhenFinished(dispose);
        }

        public static void Forget(Thing table)
        {
            if (table == null) return;
            Views.Remove(table.thingIDNumber);
        }

        public static bool TryAnchor(Building_SDWarTable table, out PlanetLayer layer, out PlanetTile tile, out Vector3 normal)
        {
            layer = null; tile = PlanetTile.Invalid; normal = Vector3.zero;
            WorldGrid grid = Find.WorldGrid;
            if (table?.Map == null || grid == null) return false;
            tile = table.Map.Tile;
            if (!tile.Valid) return false;
            // Valid alone checks only tileId. Validate the actual layer before
            // invoking PlanetTile.Layer, and never coerce the identity to int.
            try { layer = tile.Layer; }
            catch (KeyNotFoundException) { return false; }
            if (layer == null || !ReferenceEquals(layer, grid.Surface) || !layer.IsRootSurface
                || tile.tileId < 0 || tile.tileId >= layer.TilesCount) return false;
            normal = layer.GetTileCenter(tile).normalized;
            return normal.sqrMagnitude > .5f;
        }

        public static Quaternion Orientation(Vector3 colonyDirection, Vector3 viewerDirection, Vector3 screenUp)
        {
            Vector3 normal = colonyDirection.normalized, front = viewerDirection.normalized;
            if (normal.sqrMagnitude < .5f || front.sqrMagnitude < .5f) return Quaternion.identity;
            Vector3 north = Vector3.ProjectOnPlane(Vector3.up, normal);
            if (north.sqrMagnitude < .000001f) north = Vector3.ProjectOnPlane(Vector3.forward, normal);
            Vector3 displayUp = Vector3.ProjectOnPlane(screenUp, front);
            if (displayUp.sqrMagnitude < .000001f) displayUp = Vector3.ProjectOnPlane(Vector3.forward, front);
            if (displayUp.sqrMagnitude < .000001f) displayUp = Vector3.ProjectOnPlane(Vector3.right, front);
            Quaternion source = Quaternion.LookRotation(normal, north.normalized);
            Quaternion target = Quaternion.LookRotation(front, displayUp.normalized);
            return target * Quaternion.Inverse(source);
        }

        public static GalacticPlanetHologramSnapshot Snapshot(Building_SDWarTable table)
        {
            GalacticPlanetHologramSnapshot result = Views.TryGetValue(table.thingIDNumber, out GalacticPlanetHologramSnapshot view)
                ? view.Copy() : new GalacticPlanetHologramSnapshot();
            result.powered = table.HologramPowered;
            result.supported = TryAnchor(table, out PlanetLayer layer, out PlanetTile tile, out Vector3 normal);
            result.tileId = tile.tileId; result.layerId = layer?.LayerID ?? -1;
            result.tileNormal = normal;
            if (layer != null && GeometryByLayer.TryGetValue(layer, out Geometry geometry)) Describe(result, geometry);
            return result;
        }

        static void Describe(GalacticPlanetHologramSnapshot result, Geometry geometry)
        {
            result.sourceTileCount = geometry.total; result.mappedTiles = geometry.cursor;
            result.sourcePolygonVertices = geometry.polygonVertices; result.vertexCount = geometry.vertexCount;
            result.triangleCount = geometry.triangleCount; result.meshChunks = geometry.chunks.Count;
            result.geometryReady = geometry.complete; result.cacheBuilds = cacheBuilds;
            result.landTiles = geometry.landTiles; result.waterTiles = geometry.waterTiles; result.hillTiles = geometry.hillTiles;
            result.nativePaletteCount = NativePalettes.Count; result.nativePaletteReadbacks = paletteReadbacks;
            result.paletteFailure = paletteFailure;
        }

        public static GalacticPlanetNativePalette[] PaletteSnapshot() => NativePalettes.Values.Select(p => p.Copy()).ToArray();

        static Vector3 CameraSafeCenter(Camera camera, Vector3 anchor, float radius)
        {
            // RimWorld lowers its orthographic camera when zooming in. Sorting
            // altitudes are not physical height: the raised sphere can otherwise
            // end up behind the camera at the native minimum zoom. Translate the
            // entire projection along the viewing axis, which leaves every screen
            // coordinate and apparent dimension unchanged in orthographic view.
            if (!camera.orthographic) return anchor;
            Vector3 forward = camera.transform.forward;
            float horizontal = Mathf.Abs(forward.x) + Mathf.Abs(forward.z);
            // Bound the sphere, marker (including its quad), and the wider ground
            // glow. Every camera-facing rim vertex lies .035 radius behind center,
            // so the existing nearer sphere bound also covers that entire annulus.
            float nearestOffset = Mathf.Min(-radius - .025f - .08f * horizontal,
                (-radius - .02f) * forward.y - radius * 1.4f * horizontal);
            float nearestDepth = Vector3.Dot(anchor - camera.transform.position, forward) + nearestOffset;
            float offset = Mathf.Max(0, camera.nearClipPlane + .05f - nearestDepth);
            return anchor + forward * offset;
        }

        public static void Draw(Building_SDWarTable table, Vector3 drawLoc)
        {
            if (!ReferenceEquals(cachedWorld, Find.World)) { Reset(); cachedWorld = Find.World; }
            GalacticPlanetHologramSnapshot view = Views.TryGetValue(table.thingIDNumber, out GalacticPlanetHologramSnapshot old)
                ? old : Views[table.thingIDNumber] = new GalacticPlanetHologramSnapshot();
            view.powered = table.HologramPowered;
            if (!view.powered) return;
            view.supported = TryAnchor(table, out PlanetLayer layer, out PlanetTile tile, out Vector3 normal);
            if (!view.supported) return;
            EnsureMaterials();
            Material oceanMaterial = BiomeDefOf.Ocean.DrawMaterial;
            if (!TryNativeColor(oceanMaterial, out Color oceanColor)) { view.paletteFailure = paletteFailure; return; }
            SetWaterColor(oceanColor);
            if (!GeometryByLayer.TryGetValue(layer, out Geometry geometry) || geometry.total != layer.TilesCount)
            {
                geometry?.Dispose();
                GeometryByLayer[layer] = geometry = new Geometry(layer); cacheBuilds++;
            }
            geometry.BuildSome(); Describe(view, geometry);
            if (!geometry.complete) return;
            Camera camera = Find.Camera;
            if (camera == null) return;
            Vector3 viewer = -camera.transform.forward;
            // Always present this map's real colony to the player. Pawn positions,
            // open windows and session focus have no influence on the globe pose.
            Quaternion rotation = Orientation(normal, viewer, camera.transform.up);
            Vector3 displayedTileDirection = rotation * normal;
            GalacticWarTableArt art = table.def.GetModExtension<GalacticWarTableArt>();
            float authoredRadius = Mathf.Clamp(art?.globeRadius ?? 1.65f, .5f, 3f);
            float radius = authoredRadius * DisplayRadiusScale;
            float effectTime = Time.realtimeSinceStartup;
            float warbleScale = 1f + WarbleAmplitude * Mathf.Sin(effectTime * 2.1f + table.thingIDNumber * .37f);
            float renderedRadius = radius * warbleScale;
            // Map sprites bake vertical height into north/screen displacement.
            // Register the lower edge to the socket. A small negative offset
            // lets the projection sit within the authored recessed tabletop.
            Vector3 center = drawLoc;
            center += art?.SocketOffset(table.Rotation) ?? new Vector3(0, 0, .70f);
            center.y = AltitudeLayer.MetaOverlays.AltitudeFor() + 3f;
            // Keep the existing authored anchor, then lower its center exactly
            // .15 cell; shrinking must not introduce another radius-sized shift.
            center.z += authoredRadius + (art?.projectionGap ?? -.25f) - ProjectionLowering;
            Vector3 anchor = center;
            // Bound the largest possible breath, not just this frame's radius.
            // This keeps near-clip safety stable throughout the effect cycle.
            center = CameraSafeCenter(camera, anchor, radius * MaximumWarpScale);
            Matrix4x4 matrix = Matrix4x4.TRS(center, rotation, Vector3.one * renderedRadius);
            Graphics.DrawMesh(unknownSphere, Matrix4x4.TRS(center, rotation, Vector3.one * (renderedRadius * .994f)),
                unknownMaterial, 0, camera, 0, null);
            foreach (Mesh mesh in geometry.chunks) Graphics.DrawMesh(mesh, matrix, planetMaterial, 0, camera, 0, null);
            // A cached neutral annulus sits just behind the visible sphere. Its
            // transparent outer falloff adds projection glow without washing out
            // the native terrain and Ocean palette or updating terrain vertices.
            Graphics.DrawMesh(rimMesh, Matrix4x4.TRS(center + camera.transform.forward * (renderedRadius * .035f),
                Quaternion.LookRotation(viewer, camera.transform.up), Vector3.one * renderedRadius), rimMaterial, 0, camera, 0, null);
            float pulse = .84f + .04f * Mathf.Sin(effectTime * 2f + table.thingIDNumber);
            float groundGlowAlpha = .16f * pulse;
            glowProperties.Clear(); glowProperties.SetColor("_Color", new Color(.80f, .85f, .76f, groundGlowAlpha));
            Graphics.DrawMesh(MeshPool.plane10, Matrix4x4.TRS(center.WithY(center.y - renderedRadius - .02f), Quaternion.identity,
                new Vector3(renderedRadius * 2.8f, 1, renderedRadius * 2.8f)), glowMaterial, 0, camera, 0, glowProperties);
            Vector3 marker = center + displayedTileDirection * (renderedRadius + .025f);
            glowProperties.SetColor("_Color", new Color(.98f, 1f, .92f, pulse));
            Graphics.DrawMesh(MeshPool.plane10, Matrix4x4.TRS(marker, Quaternion.identity, new Vector3(.16f, 1, .16f)),
                markerMaterial, 0, camera, 0, glowProperties);
            view.tileId = tile.tileId; view.layerId = layer.LayerID; view.tileNormal = normal;
            view.viewerDirection = viewer; view.facingDirection = viewer;
            view.operatorFacing = false; view.operatorPawnId = -1;
            view.orientation = view.targetOrientation = rotation;
            view.displayedTileDirection = displayedTileDirection;
            view.scanlineAxis = Vector3.zero;
            view.turnProgress = 1f; view.turning = false;
            view.anchorCenter = anchor; view.center = center; view.radius = radius;
            view.authoredRadius = authoredRadius; view.displayRadiusScale = DisplayRadiusScale; view.projectionLowering = ProjectionLowering;
            view.depthOffset = Vector3.Dot(center - anchor, camera.transform.forward);
            view.effectTime = effectTime; view.scanPhase = 0; view.warbleScale = warbleScale;
            view.renderedRadius = renderedRadius; view.maximumWarpScale = MaximumWarpScale;
            view.naturalPalette = true; view.waterBackfill = true; view.scanlines = false;
            view.waterColor = oceanColor; view.waterTexture = oceanMaterial.mainTexture?.name;
            view.scanlineVertexCount = view.scanlineTriangleCount = 0;
            view.rimGlow = true; view.rimVertexCount = rimMesh.vertexCount; view.rimTriangleCount = RimSegments * 4;
            view.rimOuterRadiusScale = RimOuterRadiusScale; view.rimGlowColor = RimGlowColor; view.groundGlowAlpha = groundGlowAlpha;
            view.lastDrawFrame = Time.frameCount; view.drawCalls += geometry.chunks.Count + 4;
        }

        static bool TryTileColor(Tile tile, out Color32 color)
        {
            color = default;
            BiomeDef biome = tile?.PrimaryBiome ?? BiomeDefOf.Ocean;
            if (!TryNativeColor(biome.DrawMaterial, out Color terrain)) return false;
            Material hills = biome.isWaterBiome || tile == null ? null
                : tile.hilliness == Hilliness.SmallHills ? WorldMaterials.SmallHills
                : tile.hilliness == Hilliness.LargeHills ? WorldMaterials.LargeHills
                : tile.hilliness == Hilliness.Mountainous ? WorldMaterials.Mountains
                : tile.hilliness == Hilliness.Impassable ? WorldMaterials.ImpassableMountains : null;
            if (hills != null)
            {
                if (!TryNativeColor(hills, out Color hill)) return false;
                // Native hills are separate textured decals. A small flat blend
                // conveys their actual palette without inventing mountain terrain.
                terrain = Color.Lerp(terrain, hill, .18f);
            }
            terrain.a = 1; color = terrain; return true;
        }

        static bool TryNativeColor(Material material, out Color color)
        {
            color = Color.white;
            Texture texture = material?.mainTexture;
            if (texture == null) { paletteFailure = "Native world material has no texture: " + (material?.name ?? "null"); return false; }
            if (!NativePalettes.TryGetValue(texture, out GalacticPlanetNativePalette palette))
            {
                // At most one tiny readback across every table this frame. A
                // pending tile waits rather than permanently baking a fake color.
                if (paletteReadFrame == Time.frameCount) return false;
                paletteReadFrame = Time.frameCount;
                RenderTexture previous = RenderTexture.active;
                RenderTexture temporary = null; Texture2D sample = null;
                try
                {
                    // A flat texture-derived palette, not the world's elevation,
                    // macro-texture and lighting shader reproduced on the map.
                    temporary = RenderTexture.GetTemporary(PaletteSampleSize, PaletteSampleSize, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB);
                    Graphics.Blit(texture, temporary); RenderTexture.active = temporary;
                    sample = new Texture2D(PaletteSampleSize, PaletteSampleSize, TextureFormat.RGBA32, false);
                    sample.ReadPixels(new Rect(0, 0, PaletteSampleSize, PaletteSampleSize), 0, 0, false); sample.Apply(false, false);
                    Color32[] pixels = sample.GetPixels32();
                    double red = 0, green = 0, blue = 0, weight = 0;
                    foreach (Color32 pixel in pixels)
                    { red += pixel.r * (double)pixel.a; green += pixel.g * (double)pixel.a; blue += pixel.b * (double)pixel.a; weight += pixel.a; }
                    if (weight <= 0) { paletteFailure = "Native world texture has no visible samples: " + texture.name; return false; }
                    palette = new GalacticPlanetNativePalette { textureName = texture.name, sourceWidth = texture.width, sourceHeight = texture.height,
                        sampleWidth = PaletteSampleSize, sampleHeight = PaletteSampleSize,
                        color = new Color((float)(red / weight / 255), (float)(green / weight / 255), (float)(blue / weight / 255), 1) };
                    NativePalettes.Add(texture, palette); paletteReadbacks++;
                }
                catch (UnityException exception) { paletteFailure = "Native world texture sampling failed: " + exception.Message; return false; }
                finally
                {
                    RenderTexture.active = previous;
                    if (temporary != null) RenderTexture.ReleaseTemporary(temporary);
                    if (sample != null) Object.Destroy(sample);
                }
            }
            color = palette.color;
            if (material.HasProperty("_Color")) color *= material.GetColor("_Color");
            color.a = 1;
            return true;
        }

        static void SetWaterColor(Color color)
        {
            Color32 current = color;
            if (waterMeshColored && current.Equals(waterMeshColor)) return;
            Color32[] colors = new Color32[unknownSphere.vertexCount];
            for (int i = 0; i < colors.Length; i++) colors[i] = current;
            unknownSphere.colors32 = colors; waterMeshColor = current; waterMeshColored = true;
        }

        static void EnsureMaterials()
        {
            if (planetMaterial != null) return;
            // LoadedGame may first touch this class from a loading worker.
            // Allocate Unity resources only in the actual main-thread draw.
            glowProperties = new MaterialPropertyBlock();
            planetMaterial = new Material(ShaderDatabase.VertexColor) { name = "SD_WarTablePlanet_Material",
                renderQueue = 3610 };
            unknownMaterial = new Material(planetMaterial) { name = "SD_WarTableUnknown_Material", renderQueue = 3609 };
            // Clone the game's unlit transparent vertex-color material; never
            // alter its shared material, native biome colors or global uniforms.
            rimMaterial = new Material(WorldMaterials.VertexColorTransparent) { name = "SD_WarTableRimGlow_Material",
                renderQueue = 3608 };
            glowTexture = new Texture2D(64, 64, TextureFormat.RGBA32, false) { name = "SD_WarTableGlow_Texture",
                filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Clamp };
            Color32[] pixels = new Color32[64 * 64];
            for (int y = 0; y < 64; y++) for (int x = 0; x < 64; x++)
            {
                float distance = new Vector2((x - 31.5f) / 31.5f, (y - 31.5f) / 31.5f).magnitude;
                pixels[y * 64 + x] = new Color(1, 1, 1, Mathf.Pow(Mathf.Clamp01(1 - distance), 1.4f));
            }
            glowTexture.SetPixels32(pixels); glowTexture.Apply(false, true);
            glowMaterial = new Material(ShaderDatabase.TransparentPostLight) { name = "SD_WarTableGlow_Material",
                mainTexture = glowTexture, renderQueue = 3608 };
            markerMaterial = new Material(glowMaterial) { name = "SD_WarTableMarker_Material", renderQueue = 3612 };
            unknownSphere = CreateUnknownSphere();
            rimMesh = CreateRimGlow();
        }

        static Mesh CreateRimGlow()
        {
            float[] radii = { .97f, 1.015f, RimOuterRadiusScale };
            List<Vector3> vertices = new List<Vector3>((RimSegments + 1) * radii.Length);
            List<Color32> colors = new List<Color32>(vertices.Capacity);
            List<int> triangles = new List<int>(RimSegments * 12);
            for (int band = 0; band < radii.Length; band++) for (int segment = 0; segment <= RimSegments; segment++)
            {
                float angle = segment * (2f * Mathf.PI / RimSegments);
                vertices.Add(new Vector3(Mathf.Cos(angle) * radii[band], Mathf.Sin(angle) * radii[band], 0));
                Color color = RimGlowColor; if (band != 1) color.a = 0; colors.Add(color);
            }
            for (int band = 0; band < radii.Length - 1; band++) for (int segment = 0; segment < RimSegments; segment++)
            {
                int a = band * (RimSegments + 1) + segment, b = a + 1, c = a + RimSegments + 1, d = c + 1;
                triangles.Add(a); triangles.Add(c); triangles.Add(b);
                triangles.Add(c); triangles.Add(d); triangles.Add(b);
            }
            Mesh mesh = new Mesh { name = "SD_WarTableRimGlow" };
            mesh.SetVertices(vertices); mesh.SetColors(colors); mesh.SetTriangles(triangles, 0); mesh.RecalculateBounds();
            return mesh;
        }

        static Mesh CreateUnknownSphere()
        {
            const int longitudeSteps = 48, latitudeSteps = 24;
            List<Vector3> vertices = new List<Vector3>(); List<Color32> colors = new List<Color32>(); List<int> triangles = new List<int>();
            for (int latitude = 0; latitude <= latitudeSteps; latitude++) for (int longitude = 0; longitude <= longitudeSteps; longitude++)
            {
                float y = Mathf.Cos(Mathf.PI * latitude / latitudeSteps);
                float horizontal = Mathf.Sqrt(Mathf.Max(0, 1 - y * y));
                float angle = 2 * Mathf.PI * longitude / longitudeSteps;
                vertices.Add(new Vector3(horizontal * Mathf.Cos(angle), y, horizontal * Mathf.Sin(angle)));
                colors.Add(Color.white); // Replaced by the actual Ocean palette before any draw.
            }
            for (int latitude = 0; latitude < latitudeSteps; latitude++) for (int longitude = 0; longitude < longitudeSteps; longitude++)
            {
                int a = latitude * (longitudeSteps + 1) + longitude, b = a + longitudeSteps + 1;
                AddOutward(triangles, vertices, a, b, a + 1); AddOutward(triangles, vertices, a + 1, b, b + 1);
            }
            Mesh mesh = new Mesh { name = "SD_WarTableUnknownSphere" };
            mesh.SetVertices(vertices); mesh.SetColors(colors); mesh.SetTriangles(triangles, 0); mesh.RecalculateBounds(); return mesh;
        }

        static void AddOutward(List<int> triangles, List<Vector3> vertices, int a, int b, int c)
        {
            if (Vector3.Dot(Vector3.Cross(vertices[b] - vertices[a], vertices[c] - vertices[a]), vertices[a] + vertices[b] + vertices[c]) < 0)
            { int swap = b; b = c; c = swap; }
            triangles.Add(a); triangles.Add(b); triangles.Add(c);
        }
    }
}
