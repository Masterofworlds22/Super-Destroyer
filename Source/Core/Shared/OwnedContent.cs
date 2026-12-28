using System;
using System.Collections.Generic;
using System.IO;
using Verse;

namespace SuperDestroyer
{
    // Loose PCM and lossless PNG readers must follow this mod's selected native
    // folders, just like the normal importer. RootDir is a containment boundary,
    // never an extra search root. Flat layouts work through their native entry.
    internal static class OwnedContent
    {
        static bool Within(string path, string directory) =>
            path.StartsWith(directory + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);

        static List<string> SelectedRoots()
        {
            ModContentPack content = SDMod.Content;
            if (content == null || content.foldersToLoadDescendingOrder == null || content.foldersToLoadDescendingOrder.Count == 0)
                throw new InvalidOperationException("Super Destroyer owned content has no initialized selected folders.");
            string owner = Path.GetFullPath(content.RootDir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            var roots = new List<string>();
            foreach (string selected in content.foldersToLoadDescendingOrder)
            {
                if (string.IsNullOrEmpty(selected) || !Path.IsPathRooted(selected))
                    throw new InvalidOperationException("Super Destroyer selected content folder is not absolute.");
                string root = Path.GetFullPath(selected).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                if (!string.Equals(root, owner, StringComparison.OrdinalIgnoreCase) && !Within(root, owner))
                    throw new InvalidOperationException("Super Destroyer selected content folder leaves its owning mod.");
                roots.Add(root);
            }
            return roots;
        }

        static string Relative(string relative)
        {
            if (string.IsNullOrEmpty(relative) || Path.IsPathRooted(relative))
                throw new InvalidOperationException("Super Destroyer owned content requires a relative asset path.");
            string normalized = relative.Replace('\\', '/');
            bool sound = normalized.StartsWith("Sounds/", StringComparison.Ordinal);
            bool texture = normalized.StartsWith("Textures/", StringComparison.Ordinal);
            if ((!sound && !texture) || !normalized.EndsWith(sound ? ".wav" : ".png", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Super Destroyer owned content is limited to WAV and PNG assets.");
            foreach (string segment in normalized.Split('/'))
                if (segment.Length == 0 || segment == "." || segment == ".." || segment.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
                    throw new InvalidOperationException("Super Destroyer owned content path contains an invalid segment.");
            return normalized.Replace('/', Path.DirectorySeparatorChar);
        }

        internal static bool TryPath(string relative, out string path)
        {
            string normalized = Relative(relative);
            path = null;
            foreach (string root in SelectedRoots())
            {
                string candidate = Path.GetFullPath(Path.Combine(root, normalized));
                if (!Within(candidate, root))
                    throw new InvalidOperationException("Super Destroyer owned asset leaves its selected folder.");
                if (!File.Exists(candidate)) continue;
                path = candidate;
                return true;
            }
            return false;
        }

        internal static bool Exists(string relative) => TryPath(relative, out _);

        internal static string PathFor(string relative)
        {
            if (TryPath(relative, out string path)) return path;
            throw new FileNotFoundException("Super Destroyer asset is absent from its selected owned folders: " + relative);
        }

        // Native diagnostic inventory only. Use the engine's first-selected-file
        // map and validate the returned files against the same owner/roots.
        internal static IEnumerable<string> Files(string folder, string extension)
        {
            if (!((folder == "Sounds" && extension == ".wav") || (folder == "Textures" && extension == ".png")))
                throw new InvalidOperationException("Super Destroyer owned inventory requires a qualified asset folder.");
            List<string> roots = SelectedRoots();
            var result = new List<string>();
            var files = ModContentPack.GetAllFilesForMod(SDMod.Content, folder,
                ext => string.Equals(ext, extension, StringComparison.OrdinalIgnoreCase), null);
            foreach (FileInfo file in files.Values)
            {
                string path = Path.GetFullPath(file.FullName);
                bool owned = false;
                foreach (string root in roots)
                    if (Within(path, Path.Combine(root, folder))) { owned = true; break; }
                if (!owned) throw new InvalidOperationException("Super Destroyer native asset inventory leaves its selected owned folders.");
                result.Add(path);
            }
            return result;
        }
    }
}
