using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using UnityEngine;
using Verse;

namespace SuperDestroyer
{
    // ShipNames also serves save and contract code, which can run on a loader thread.
    // Schedule only the rendering work here, once the main thread has the GUI atlas.
    [StaticConstructorOnStartup]
    static class HullLetteringLoading
    {
        static HullLetteringLoading() => LongEventHandler.ExecuteWhenFinished(ShipNames.PrepareFont);
    }

    public static class ShipNames
    {
        // Snapshot of the linked post's main table, retrieved2026-10-18. This is
        // not a claim about the current complete HD2 catalogue; comments excluded.
        public const string SourceUrl = "https://www.reddit.com/r/Helldivers/comments/1arngim/list_of_all_ship_names/";
        public const string CatalogueDate = "2026-10-18";
        static readonly string[] First = {
            "Adjudicator", "Advocate", "Aegis", "Agent", "Arbiter", "Banner", "Beacon", "Blade", "Bringer", "Champion",
            "Citizen", "Claw", "Colossus", "Comptroller", "Courier", "Custodian", "Dawn", "Defender", "Diamond", "Distributor",
            "Dream", "Elected Representative", "Emperor", "Executor", "Eye", "Father", "Fist", "Flame", "Force", "Forerunner",
            "Founding Father", "Gauntlet", "Giant", "Guardian", "Halo", "Hammer", "Harbinger", "Herald", "Judge", "Keeper",
            "King", "Knight", "Lady", "Legislator", "Leviathan", "Light", "Lord", "Magistrate", "Marshal", "Martyr",
            "Mirror", "Mother", "Octagon", "Ombudsman", "Panther", "Paragon", "Patriot", "Pledge", "Power", "Precursor",
            "Pride", "Prince", "Princess", "Progenitor", "Prophet", "Protector", "Purveyor", "Queen", "Ranger", "Reign",
            "Representative", "Senator", "Sentinel", "Shield", "Soldier", "Song", "Soul", "Sovereign", "Spear", "Stallion",
            "Star", "Steward", "Superintendent", "Sword", "Titan", "Triumph", "Warrior", "Whisper", "Will", "Wings"
        };
        static readonly string[] Second = {
            "of Allegiance", "of Audacity", "of Authority", "of Battle", "of Benevolence", "of Conquest", "of Conviction", "of Conviviality", "of Courage", "of Dawn",
            "of Democracy", "of Destiny", "of Destruction", "of Determination", "of Equality", "of Eternity", "of Family Values", "of Fortitude", "of Freedom", "of Glory",
            "of Gold", "of Honor", "of Humankind", "of Independence", "of Individual Merit", "of Integrity", "of Iron", "of Judgment", "of Justice", "of Law",
            "of Liberty", "of Mercy", "of Midnight", "of Morality", "of Morning", "of Opportunity", "of Patriotism", "of Peace", "of Perseverance", "of Pride",
            "of Redemption", "of Science", "of Self-Determination", "of Selfless Service", "of Serenity", "of Starlight", "of Steel", "of Super Earth", "of Supremacy", "of the Constitution",
            "of the People", "of the Regime", "of the Stars", "of the State", "of Truth", "of Twilight", "of Victory", "of Vigilance", "of War", "of Wrath"
        };
        public static IReadOnlyList<string> FirstParts => First;
        public static IReadOnlyList<string> SecondParts => Second;
        public static int CombinationCount => First.Length * Second.Length;
        public static string PairAt(int index)
        {
            index = ((index % CombinationCount) + CombinationCount) % CombinationCount;
            return First[index / Second.Length] + " " + Second[index % Second.Length];
        }
        // Names use their own OS entropy rather than the simulation's Rand or
        // contract IDs, so repeating a test save does not repeat its ship list.
        static readonly RandomNumberGenerator NameEntropy = RandomNumberGenerator.Create();
        static readonly object EntropyLock = new object();
        static uint EntropyUInt32()
        {
            byte[] bytes = new byte[4];
            lock (EntropyLock) NameEntropy.GetBytes(bytes);
            return BitConverter.ToUInt32(bytes, 0);
        }
        static int UniformIndex(int count, Func<uint> next)
        {
            if (count <= 0) throw new ArgumentOutOfRangeException(nameof(count));
            uint bound = (uint)count;
            // Reject the incomplete remainder instead of biasing the first
            // catalogue entries with a plain random-value modulo count.
            uint threshold = unchecked(0u - bound) % bound;
            uint value;
            do { value = next(); } while (value < threshold);
            return (int)(value % bound);
        }
        internal static string Allocate(ContractRecord contract, IEnumerable<ContractRecord> records)
        {
            ContractRecord[] others = (records ?? Enumerable.Empty<ContractRecord>()).Where(c => c != contract && c != null).ToArray();
            // Avoid historical names too while unused catalogue pairs remain.
            // Queues stay unbounded; live uniqueness takes priority only once
            // every catalogue pair has already been assigned.
            HashSet<string> used = new HashSet<string>(others
                .Select(c => c.shipName).Where(n => !string.IsNullOrWhiteSpace(n)), StringComparer.OrdinalIgnoreCase);
            string name = Available(used);
            if (name != null) return name;
            used = new HashSet<string>(others.Where(c => c.state != ContractState.Terminated)
                .Select(c => c.shipName).Where(n => !string.IsNullOrWhiteSpace(n)), StringComparer.OrdinalIgnoreCase);
            name = Available(used);
            if (name != null) return name;
            used = new HashSet<string>(others.Where(c => c.HoldsCapacity || c.state == ContractState.Withdrawing)
                .Select(c => c.shipName).Where(n => !string.IsNullOrWhiteSpace(n)), StringComparer.OrdinalIgnoreCase);
            name = Available(used);
            if (name != null) return name;
            // A theoretical world with more than5400simultaneously visible
            // hires cannot have unique pairs. Keep the catalogue name and add
            // an authored registration number rather than cap contracts.
            string basis = PairAt(UniformIndex(CombinationCount, EntropyUInt32)) + " " + contract.id;
            for (int serial = 0; serial <= others.Length; serial++)
            {
                string candidate = serial == 0 ? basis : basis + "-" + serial;
                if (!used.Contains(candidate)) return candidate;
            }
            throw new InvalidOperationException("No distinct ship registration could be allocated.");
        }
        static string Available(HashSet<string> used)
        {
            List<int> available = new List<int>();
            for (int i = 0; i < CombinationCount; i++)
            {
                if (!used.Contains(PairAt(i))) available.Add(i);
            }
            return available.Count == 0 ? null : PairAt(available[UniformIndex(available.Count, EntropyUInt32)]);
        }
        public static string EnsureName(ContractRecord contract)
        {
            if (contract == null) return "Super Destroyer";
            if (string.IsNullOrWhiteSpace(contract.shipName)) contract.shipName = Allocate(contract, SDService.Registry?.contracts);
            return contract.shipName;
        }
        public static void EnsureSavedNames(IEnumerable<ContractRecord> records)
        {
            ContractRecord[] ordered = records.Where(c => c != null).OrderBy(c => c.id).ToArray();
            foreach (ContractRecord contract in ordered)
                if (string.IsNullOrWhiteSpace(contract.shipName)) contract.shipName = Allocate(contract, ordered);
        }
        public static void EnsureDistinctForActivation(ContractRecord contract, IEnumerable<ContractRecord> records)
        {
            // The saved hull name is the ship's identity, including legacy
            // duplicate names. Uniqueness belongs to new allocation only.
            EnsureName(contract);
        }

        const int MaxMeshes = 16, DynamicFontPixels = 48;
        public const float PanelPadding = 12f, StripeGap = 8f, MinimumStripeLength = 36f;
        public const float GlyphFadeOutPixels = 4f, GlyphFullPixels = 7f;
        public const float StripeFadeOutPixels = .6f, StripeFullPixels = 1f, StripeBarThickness = 1.7f;
        public const float DistantBarHeight = 10f;
        static readonly float[] BoldOffsets = { -1.2f, -.6f, .6f, 1.2f };
        const string Glyphs = "ABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789- ";
        sealed class NameMesh
        {
            public ContractRecord contract;
            public string text;
            public Mesh mesh;
            public Material material;
            public Mesh stripeMesh;
            public Mesh reverseStripeMesh;
            public Material stripeMaterial;
            public Mesh distantBarMesh;
            public Material distantBarMaterial;
            public float distantBarWidth;
            public float stripePanelWidth, stripeFontScale;
            public float stripeExtraInk;
            public float width, height;
            public int fontRevision;
        }
        static readonly Dictionary<int, NameMesh> Meshes = new Dictionary<int, NameMesh>();
        static Font decalFont;
        static Texture2D distantBarTexture;
        static int fontRevision, pruneFrame = -1, atlasVersion = -1;
        static Map cacheMap;
        static bool requestedGlyphs;
        public static int CachedMeshCount => Meshes.Count;
        public static bool UsesDedicatedFont => decalFont != null && decalFont != Resources.Load<Font>("Fonts/Arial_medium");
        const string DecalName = "SuperDestroyerHullNameFont";
        static int installedFace = -1;

        internal static void PrepareFont() => EnsureFont(preloading: true);

        // On 1.7, the first lookup by family reads every installed font. Register
        // the same Windows face and import settings directly when available.
        static Font TryInstalledArial()
        {
            if (!OperatingSystem.IsWindows()) return null;
            if (installedFace < 0)
            {
                try
                {
                    string folder = Environment.GetFolderPath(Environment.SpecialFolder.Fonts);
                    if (string.IsNullOrEmpty(folder)) return null;
                    byte[] data = File.ReadAllBytes(Path.Combine(folder, "arial.ttf"));
                    installedFace = UnityStubs.Gui.GuiBackend.Current.RegisterFont(DecalName, data, DynamicFontPixels, 0);
                }
                catch (Exception e) when (e is IOException || e is UnauthorizedAccessException || e is System.Security.SecurityException)
                {
                    return null;
                }
                if (installedFace < 0) return null;
                // Setting GameFontIndex borrows the handle. Only our direct path
                // owns a registration. Keep it for all colonies in this process.
                Application.quitting += ReleaseInstalledFace;
            }
            return new Font(DecalName) { GameFontIndex = installedFace };
        }

        static void ReleaseInstalledFace()
        {
            Application.quitting -= ReleaseInstalledFace;
            if (installedFace >= 0 && UnityData.IsInMainThread)
                UnityStubs.Gui.GuiBackend.Current?.UnregisterFont(installedFace);
            installedFace = -1;
        }

        static bool EnsureFont(bool preloading = false)
        {
            if (!UnityData.IsInMainThread) return false;
            var atlas = UnityStubs.Gui.TextMeshProBackend.Current;
            if (atlas == null || UnityStubs.Gui.GuiBackend.Current == null) return false;
            if (decalFont == null)
            {
                decalFont = TryInstalledArial() ?? Font.CreateDynamicFontFromOSFont(
                    new[] { "Arial", "Liberation Sans", "DejaVu Sans" }, DynamicFontPixels);
                decalFont.name = DecalName;
                requestedGlyphs = false;
            }
            if (!requestedGlyphs)
            {
                // In 1.7 RequestCharactersInTexture and textureRebuilt are stubs.
                // Resolve the full lettering set before reading material or caching
                // any UVs. A growing atlas can invalidate the first name's prefix.
                // If the backend is still starting up, retry once at draw time.
                // Then let BuildMesh check only the letters in the actual name.
                if (decalFont.dynamic)
                    foreach (char ch in Glyphs)
                        if (!decalFont.GetCharacterInfo(ch, out _, DynamicFontPixels, FontStyle.Bold) && preloading)
                            return false;
                requestedGlyphs = true;
                fontRevision++;
            }
            // The shared texture can be repacked in place between frames.
            // A texture reference alone cannot identify stale letter coordinates.
            // Font.material caches its first texture, even when it is null.
            // Retry on the next draw if the loading callback ran too early.
            var texture = atlas.GetAtlasTexture(decalFont.GameFontIndex);
            if (texture == null) return false;
            int version = atlas.AtlasVersion;
            if (atlasVersion != version || decalFont.material.mainTexture != texture)
            {
                decalFont.material.mainTexture = texture;
                atlasVersion = version;
                fontRevision++;
            }
            return true;
        }
        static void DestroyEntry(int id)
        {
            if (!Meshes.TryGetValue(id, out NameMesh entry)) return;
            if (entry.mesh != null) UnityEngine.Object.Destroy(entry.mesh);
            if (entry.material != null) UnityEngine.Object.Destroy(entry.material);
            if (entry.stripeMesh != null) UnityEngine.Object.Destroy(entry.stripeMesh);
            if (entry.reverseStripeMesh != null) UnityEngine.Object.Destroy(entry.reverseStripeMesh);
            if (entry.stripeMaterial != null) UnityEngine.Object.Destroy(entry.stripeMaterial);
            if (entry.distantBarMesh != null) UnityEngine.Object.Destroy(entry.distantBarMesh);
            if (entry.distantBarMaterial != null) UnityEngine.Object.Destroy(entry.distantBarMaterial);
            Meshes.Remove(id);
        }
        static void Prune(Map map)
        {
            if (pruneFrame == Time.frameCount && cacheMap == map) return;
            pruneFrame = Time.frameCount; cacheMap = map;
            foreach (int id in Meshes.Where(p => p.Value.contract.map != map || !Effects.ShipVisible(p.Value.contract)).Select(p => p.Key).ToArray()) DestroyEntry(id);
        }
        static NameMesh GetMesh(ContractRecord contract)
        {
            string text = ("SES " + EnsureName(contract)).ToUpperInvariant();
            if (Meshes.TryGetValue(contract.id, out NameMesh entry))
            {
                if (entry.text == text && entry.fontRevision == fontRevision) return entry;
                DestroyEntry(contract.id);
            }
            if (Meshes.Count >= MaxMeshes)
            {
                // The modest cache covers normal active/withdrawing overlap.
                // A new active hire takes priority over an old withdrawing
                // decal when their visible hulls temporarily overlap. Never
                // churn meshes each frame or grow with the unbounded queue.
                NameMesh fading = Meshes.Values.FirstOrDefault(p => p.contract.state == ContractState.Withdrawing);
                if (contract.state == ContractState.Withdrawing || fading == null) return null;
                DestroyEntry(fading.contract.id);
            }
            entry = BuildMesh(contract, text);
            if (entry != null) Meshes.Add(contract.id, entry);
            return entry;
        }
        static NameMesh BuildMesh(ContractRecord contract, string text)
        {
            // The canonical flank texture reserves one field for the widest
            // complete catalogue name. All names share its fixed lettering size.
            string[] lines = { text };
            int size = decalFont.dynamic ? DynamicFontPixels : 0;
            FontStyle style = decalFont.dynamic ? FontStyle.Bold : FontStyle.Normal;
            var glyphLines = new List<CharacterInfo[]>();
            float maxWidth = 0, low = 0, high = 0;
            foreach (string line in lines)
            {
                var chars = new List<CharacterInfo>(); float width = 0;
                foreach (char ch in line)
                {
                    if (!decalFont.GetCharacterInfo(ch, out CharacterInfo glyph, size, style))
                    { Log.ErrorOnce("[SuperDestroyer] Native hull-name font has no requested glyph: " + ch, 813032); return null; }
                    chars.Add(glyph); width += glyph.advance;
                    low = Mathf.Min(low, glyph.minY); high = Mathf.Max(high, glyph.maxY);
                }
                glyphLines.Add(chars.ToArray()); maxWidth = Mathf.Max(maxWidth, width);
            }
            float lineHeight = Mathf.Max(1f, high - low), spacing = lineHeight * 1.25f;
            float totalHeight = lineHeight + (lines.Length - 1) * spacing;
            var vertices = new List<Vector3>(); var uv = new List<Vector2>(); var triangles = new List<int>();
            for (int line = 0; line < glyphLines.Count; line++)
            {
                float pen = -glyphLines[line].Sum(g => g.advance) * .5f;
                float baseline = (lines.Length - 1) * spacing * .5f - line * spacing - (low + high) * .5f;
                foreach (CharacterInfo glyph in glyphLines[line])
                {
                    if (glyph.glyphWidth > 0 && glyph.glyphHeight > 0)
                    {
                        int v = vertices.Count;
                        vertices.Add(new Vector3(pen + glyph.minX, 0, baseline + glyph.minY));
                        vertices.Add(new Vector3(pen + glyph.maxX, 0, baseline + glyph.minY));
                        vertices.Add(new Vector3(pen + glyph.maxX, 0, baseline + glyph.maxY));
                        vertices.Add(new Vector3(pen + glyph.minX, 0, baseline + glyph.maxY));
                        uv.Add(glyph.uvBottomLeft); uv.Add(glyph.uvBottomRight); uv.Add(glyph.uvTopRight); uv.Add(glyph.uvTopLeft);
                        triangles.AddRange(new[] { v, v + 2, v + 1, v, v + 3, v + 2 });
                    }
                    pen += glyph.advance;
                }
            }
            if (vertices.Count == 0 || maxWidth <= 0) return null;
            var mesh = new Mesh { name = "SuperDestroyerHullName_" + contract.id };
            mesh.SetVertices(vertices); mesh.SetUVs(0, uv); mesh.SetTriangles(triangles, 0); mesh.RecalculateBounds();
            mesh.colors32 = Enumerable.Repeat(new Color32(255, 255, 255, 255), mesh.vertexCount).ToArray();
            // The font's native material interprets atlas alpha as glyph
            // coverage. A generic sprite shader instead samples its RGB and
            // rendered black letters despite the requested gold material tint.
            var material = new Material(decalFont.material) { name = "SuperDestroyerHullNameMaterial_" + contract.id,
                mainTexture = decalFont.material.mainTexture, renderQueue = 3610 };
            return new NameMesh { contract = contract, text = text, mesh = mesh, material = material,
                width = maxWidth, height = totalHeight, fontRevision = fontRevision };
        }
        public static void DrawHullName(ContractRecord contract, Map map, Vector3 center, Quaternion facing, float visibility)
        {
            if (contract == null || map == null || visibility <= .001f || !Effects.ShipVisible(contract)) return;
            Prune(map); if (!EnsureFont()) return;
            NameMesh entry = GetMesh(contract); if (entry == null) return;
            bool heavy = ShipPresentation.ViewIndex(contract) != 0;
            int passes = heavy ? 7 : 1;
            for (int index = 0; index < ShipPresentation.NamePanelCountFor(contract); index++)
            {
                ShipPresentation.NamePanelPose panel = ShipPresentation.NamePanelPoseFor(contract, index);
                if (panel.atlasWidth <= 0 || panel.atlasHeight <= 0) continue;
                NameDetail detail = DetailFor(contract, center, entry.height, panel);
                if (detail.distantBarOpacity > .001f)
                {
                    Mesh bar = EnsureDistantBar(entry, panel);
                    Vector3 barOrigin = center + panel.offset + Vector3.up * .019f;
                    Matrix4x4 barMatrix = Matrix4x4.identity;
                    barMatrix.SetColumn(0, new Vector4(panel.horizontalTexel.x, 0, panel.horizontalTexel.z, 0));
                    barMatrix.SetColumn(2, new Vector4(panel.upTexel.x, 0, panel.upTexel.z, 0));
                    barMatrix.SetColumn(3, new Vector4(barOrigin.x, barOrigin.y, barOrigin.z, 1));
                    entry.distantBarMaterial.color = SDMapLighting.PaintColorFor(map, new Color(.80f, .72f, .30f, Mathf.Clamp01(visibility) * detail.distantBarOpacity));
                    DrawDistantBarMesh(bar, barMatrix, entry.distantBarMaterial);
                }
                float glyphVisibility = Mathf.Clamp01(visibility) * detail.glyphOpacity;
                float glyphAlpha = 1f - Mathf.Pow(1f - glyphVisibility, 1f / passes);
                entry.material.color = SDMapLighting.PaintColorFor(map, new Color(.80f, .72f, .30f, glyphAlpha));
                // Project the original UV plane's two axes, including camera
                // shear. West reflects the physical panel placement, while the
                // registered glyph basis remains readable and unmirrored.
                Vector3 horizontal = panel.horizontalTexel * panel.fixedAtlasFontScale;
                Vector3 vertical = panel.upTexel * panel.fixedAtlasFontScale;
                float effectiveWidth = entry.width * panel.fixedAtlasFontScale + AdditionalInkWidthFor(contract);
                float nameCenter = -panel.atlasWidth * .5f + PanelPadding + effectiveWidth * .5f;
                if (!panel.stripeAtPositiveX) nameCenter = -nameCenter;
                Vector3 origin = center + panel.offset + panel.horizontalTexel * nameCenter + Vector3.up * .02f;
                Matrix4x4 matrix = Matrix4x4.identity;
                matrix.SetColumn(0, new Vector4(horizontal.x, 0, horizontal.z, 0));
                matrix.SetColumn(2, new Vector4(vertical.x, 0, vertical.z, 0));
                matrix.SetColumn(3, new Vector4(origin.x, origin.y, origin.z, 1));
                if (heavy && glyphVisibility > .001f)
                {
                    // The front/rear camera compresses the flank's short axis.
                    // Add real stroke coverage in that axis rather than merely
                    // requesting Bold again or shrinking long names differently.
                    foreach (float offset in BoldOffsets)
                        DrawNameMesh(entry.mesh, Shift(matrix, panel.upTexel * offset), entry.material);
                    DrawNameMesh(entry.mesh, Shift(matrix, panel.horizontalTexel * -.15f), entry.material);
                    DrawNameMesh(entry.mesh, Shift(matrix, panel.horizontalTexel * .15f), entry.material);
                }
                if (glyphVisibility > .001f) DrawNameMesh(entry.mesh, matrix, entry.material);
                Mesh stripe = detail.stripeOpacity > .001f ? EnsureStripe(entry, panel, AdditionalInkWidthFor(contract)) : null;
                if (stripe != null)
                {
                    Vector3 stripeOrigin = center + panel.offset + Vector3.up * .02f;
                    Matrix4x4 stripeMatrix = Matrix4x4.identity;
                    stripeMatrix.SetColumn(0, new Vector4(panel.horizontalTexel.x, 0, panel.horizontalTexel.z, 0));
                    stripeMatrix.SetColumn(2, new Vector4(panel.upTexel.x, 0, panel.upTexel.z, 0));
                    stripeMatrix.SetColumn(3, new Vector4(stripeOrigin.x, stripeOrigin.y, stripeOrigin.z, 1));
                    entry.stripeMaterial.color = SDMapLighting.PaintColorFor(map, new Color(.80f, .72f, .30f, Mathf.Clamp01(visibility) * detail.stripeOpacity));
                    DrawStripeMesh(stripe, stripeMatrix, entry.stripeMaterial);
                }
            }
        }
        public readonly struct NameDetail
        {
            public readonly float glyphPixels, stripePixels, glyphOpacity, stripeOpacity, distantBarPixels, distantBarOpacity;
            public NameDetail(float pixelsPerAtlasUnit, float inkHeight)
            {
                glyphPixels = pixelsPerAtlasUnit * inkHeight;
                stripePixels = pixelsPerAtlasUnit * StripeBarThickness;
                glyphOpacity = DetailFade(glyphPixels, GlyphFadeOutPixels, GlyphFullPixels);
                stripeOpacity = DetailFade(stripePixels, StripeFadeOutPixels, StripeFullPixels);
                distantBarPixels = pixelsPerAtlasUnit * DistantBarHeight;
                distantBarOpacity = 1f - glyphOpacity;
            }
        }
        static float DetailFade(float value, float invisible, float full)
        { float t = Mathf.InverseLerp(invisible, full, value); return t * t * (3f - 2f * t); }
        static NameDetail DetailFor(ContractRecord contract, Vector3 center, float glyphHeight, ShipPresentation.NamePanelPose panel)
        {
            Camera camera = Find.Camera;
            if (camera == null) return new NameDetail(0, 0);
            Vector3 origin = center + panel.offset;
            Vector3 o = camera.WorldToScreenPoint(origin), h = camera.WorldToScreenPoint(origin + panel.horizontalTexel),
                u = camera.WorldToScreenPoint(origin + panel.upTexel);
            Vector2 horizontal = new Vector2(h.x - o.x, h.y - o.y), up = new Vector2(u.x - o.x, u.y - o.y);
            float length = horizontal.magnitude;
            // Only the component perpendicular to the reading axis contributes
            // stroke thickness. A sheared front/rear panel otherwise overstates
            // how many actual screen pixels can represent its lettering.
            float pixels = o.z > 0 && h.z > 0 && u.z > 0 && length > .000001f
                ? Mathf.Abs(horizontal.x * up.y - horizontal.y * up.x) / length : 0;
            if (float.IsNaN(pixels) || float.IsInfinity(pixels)) pixels = 0;
            return new NameDetail(pixels, glyphHeight * panel.fixedAtlasFontScale + AdditionalInkHeightFor(contract));
        }
        public static object ZoomDiagnosticsFor(ContractRecord contract, Map map)
        {
            if (!EnsureFont()) return null;
            NameMesh entry = GetMesh(contract); if (entry == null) return null;
            NameDetail detail = DetailFor(contract, ShipPresentation.RenderCenter(contract, map), entry.height,
                ShipPresentation.NamePanelPoseFor(contract));
            return new { detail.glyphPixels, detail.stripePixels, detail.glyphOpacity, detail.stripeOpacity,
                detail.distantBarPixels, detail.distantBarOpacity, distantBarHeight = DistantBarHeight,
                cameraWidth = Find.Camera.pixelWidth, cameraHeight = Find.Camera.pixelHeight,
                fixedAtlasFontScale = .28f, stripeBarThickness = StripeBarThickness };
        }
        public static float AdditionalInkWidthFor(ContractRecord contract) => ShipPresentation.ViewIndex(contract) == 0 ? 0f : .3f;
        public static float AdditionalInkHeightFor(ContractRecord contract) => ShipPresentation.ViewIndex(contract) == 0 ? 0f : 2.4f;
        static Matrix4x4 Shift(Matrix4x4 matrix, Vector3 displacement)
        {
            Vector4 origin = matrix.GetColumn(3);
            matrix.SetColumn(3, origin + new Vector4(displacement.x, 0, displacement.z, 0));
            return matrix;
        }
        static Mesh EnsureDistantBar(NameMesh entry, ShipPresentation.NamePanelPose panel)
        {
            // One broad marking replaces the unreadable glyphs and hairline
            // stripes. Coverage lives in an owned mipmapped texture so the bar
            // stays soft and stable when its short axis approaches one pixel.
            if (distantBarTexture == null)
            {
                const int width = 512, height = 32;
                var pixels = new Color32[width * height];
                for (int y = 0; y < height; y++)
                    for (int x = 0; x < width; x++)
                    {
                        float edgeX = Mathf.Min(x, width - 1 - x) / 2f;
                        float edgeY = Mathf.Min(y, height - 1 - y) / 3f;
                        float alpha = Mathf.SmoothStep(0, 1, Mathf.Min(edgeX, edgeY));
                        pixels[y * width + x] = new Color32(255, 255, 255, (byte)Mathf.RoundToInt(alpha * 255));
                    }
                distantBarTexture = new Texture2D(width, height, TextureFormat.RGBA32, true) {
                    name = "SuperDestroyerDistantNameBarCoverage", filterMode = FilterMode.Trilinear,
                    wrapMode = TextureWrapMode.Clamp, anisoLevel = 2, mipMapBias = 0 };
                distantBarTexture.SetPixels32(pixels); distantBarTexture.Apply(true, true);
            }
            float barWidth = panel.atlasWidth - PanelPadding * 2;
            if (entry.distantBarMesh != null && entry.distantBarWidth != barWidth)
            { UnityEngine.Object.Destroy(entry.distantBarMesh); entry.distantBarMesh = null; }
            if (entry.distantBarMesh == null)
            {
                float x = barWidth * .5f, z = DistantBarHeight * .5f;
                entry.distantBarMesh = new Mesh { name = "SuperDestroyerDistantNameBar_" + entry.contract.id,
                    vertices = new[] { new Vector3(-x, 0, -z), new Vector3(x, 0, -z), new Vector3(x, 0, z), new Vector3(-x, 0, z) },
                    uv = new[] { Vector2.zero, Vector2.right, Vector2.one, Vector2.up },
                    triangles = new[] { 0, 2, 1, 0, 3, 2 },
                    colors32 = Enumerable.Repeat(new Color32(255, 255, 255, 255), 4).ToArray() };
                entry.distantBarMesh.RecalculateBounds(); entry.distantBarWidth = barWidth;
            }
            if (entry.distantBarMaterial == null)
                entry.distantBarMaterial = new Material(ShaderDatabase.TransparentPostLight) {
                    name = "SuperDestroyerDistantNameBarMaterial_" + entry.contract.id,
                    mainTexture = distantBarTexture, renderQueue = 3609 };
            return entry.distantBarMesh;
        }
        static Mesh EnsureStripe(NameMesh entry, ShipPresentation.NamePanelPose panel, float extraInkWidth)
        {
            float width = entry.width * panel.fixedAtlasFontScale + extraInkWidth;
            // Two layouts share one cached name: front/rear can show both flanks,
            // with the stripe bowward even when readable text reverses its basis.
            if (entry.stripePanelWidth != panel.atlasWidth || entry.stripeFontScale != panel.fixedAtlasFontScale || entry.stripeExtraInk != extraInkWidth)
            {
                if (entry.stripeMesh != null) UnityEngine.Object.Destroy(entry.stripeMesh);
                if (entry.reverseStripeMesh != null) UnityEngine.Object.Destroy(entry.reverseStripeMesh);
                entry.stripeMesh = entry.reverseStripeMesh = null;
                entry.stripePanelWidth = panel.atlasWidth; entry.stripeFontScale = panel.fixedAtlasFontScale; entry.stripeExtraInk = extraInkWidth;
            }
            Mesh cached = panel.stripeAtPositiveX ? entry.stripeMesh : entry.reverseStripeMesh;
            if (cached != null) return cached;
            float left = -panel.atlasWidth * .5f + PanelPadding;
            float right = panel.atlasWidth * .5f - PanelPadding;
            if (panel.stripeAtPositiveX) left += width + StripeGap; else right -= width + StripeGap;
            if (right <= left) return null;
            var vertices = new List<Vector3>(); var triangles = new List<int>(); var uv = new List<Vector2>();
            // Three native-inspired parallel bars share the name's actual field.
            // Their tip and total length are geometry, so no extra raster variants
            // or fixed baked stripe compete with a long name.
            for (int bar = 0; bar < 3; bar++)
            {
                float middle = (1 - bar) * 3f, low = middle - StripeBarThickness * .5f, high = middle + StripeBarThickness * .5f;
                int start = vertices.Count;
                vertices.Add(new Vector3(left, 0, low)); vertices.Add(new Vector3(right - (panel.stripeAtPositiveX ? 2f : 0), 0, low));
                vertices.Add(new Vector3(right, 0, high)); vertices.Add(new Vector3(left + (panel.stripeAtPositiveX ? 0 : 2f), 0, high));
                uv.AddRange(new[] { Vector2.zero, Vector2.right, Vector2.one, Vector2.up });
                triangles.AddRange(new[] { start, start + 2, start + 1, start, start + 3, start + 2 });
            }
            var mesh = new Mesh { name = "SuperDestroyerNameStripe_" + entry.contract.id };
            mesh.SetVertices(vertices); mesh.SetUVs(0, uv); mesh.SetTriangles(triangles, 0); mesh.RecalculateBounds();
            mesh.colors32 = Enumerable.Repeat(new Color32(255, 255, 255, 255), mesh.vertexCount).ToArray();
            if (panel.stripeAtPositiveX) entry.stripeMesh = mesh; else entry.reverseStripeMesh = mesh;
            if (entry.stripeMaterial == null)
                entry.stripeMaterial = new Material(ShaderDatabase.TransparentPostLight) {
                    name = "SuperDestroyerNameStripeMaterial_" + entry.contract.id, mainTexture = BaseContent.WhiteTex,
                    // Keep gold bars above the hull and its engine light,
                    // using the same queue as the separately drawn lettering.
                    renderQueue = 3610 };
            return mesh;
        }
        public static void DrawNameMesh(Mesh mesh, Matrix4x4 matrix, Material material)
            => Graphics.DrawMesh(mesh, matrix, material, 0);
        public static void DrawStripeMesh(Mesh mesh, Matrix4x4 matrix, Material material)
            => Graphics.DrawMesh(mesh, matrix, material, 0);
        public static void DrawDistantBarMesh(Mesh mesh, Matrix4x4 matrix, Material material)
            => Graphics.DrawMesh(mesh, matrix, material, 0);
    }
}
