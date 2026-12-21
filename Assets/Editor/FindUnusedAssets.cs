#if UNITY_EDITOR
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using UnityEditor;
using UnityEngine;

/// <summary>
/// Menu: Tools > Find Unused Assets.  It ONLY writes a report, it deletes nothing.
/// An asset is "used" if a scene, a Resources file, or the network prefab list depends on it (directly or through other assets).
/// The report goes to D:\UIDesign\UnusedAssets_Report.txt (or next to the project if that folder does not exist).
/// </summary>
public static class FindUnusedAssets
{
    [MenuItem("Tools/Find Unused Assets")]
    public static void Run()
    {
        // Roots: everything the game really starts from
        var roots = new List<string>();
        roots.AddRange(AssetDatabase.FindAssets("t:Scene", new[] { "Assets" }).Select(AssetDatabase.GUIDToAssetPath));
        roots.AddRange(AssetDatabase.FindAssets("", new[] { "Assets/Resources" }).Select(AssetDatabase.GUIDToAssetPath));
        roots.AddRange(AssetDatabase.FindAssets("", new[] { "Assets/Settings", "Assets/TextMesh Pro" }).Select(AssetDatabase.GUIDToAssetPath));
        foreach (string p in new[] { "Assets/DefaultNetworkPrefabs.asset", "Assets/InputSystem_Actions.inputactions" })
            if (File.Exists(p)) roots.Add(p);
        roots = roots.Where(p => !AssetDatabase.IsValidFolder(p)).Distinct().ToList();

        var used = new HashSet<string>(AssetDatabase.GetDependencies(roots.ToArray(), true));

        // Words used in scripts, to flag assets that are loaded by name from code
        string code = string.Join("\n", Directory.GetFiles("Assets", "*.cs", SearchOption.AllDirectories).Select(File.ReadAllText));

        var unused = new List<string>();
        foreach (string guid in AssetDatabase.FindAssets("", new[] { "Assets" }))
        {
            string path = AssetDatabase.GUIDToAssetPath(guid);
            if (AssetDatabase.IsValidFolder(path)) continue;
            if (path.EndsWith(".cs")) continue;            // scripts are listed separately below
            if (used.Contains(path)) continue;
            unused.Add(path);
        }

        var sb = new StringBuilder();
        sb.AppendLine("UNUSED ASSETS REPORT (nothing was deleted)");
        sb.AppendLine("Used = a scene, Resources, network prefab list or Settings depends on it.");
        sb.AppendLine("[code] = the file name appears in a script, so it may be loaded by name. Check it before deleting.");
        sb.AppendLine();

        long total = 0;
        foreach (var group in unused.GroupBy(p => TopFolder(p)).OrderBy(g => g.Key))
        {
            long size = group.Sum(Size);
            total += size;
            sb.AppendLine($"== {group.Key}   ({group.Count()} files, {size / 1048576f:F1} MB)");
            foreach (string p in group.OrderByDescending(Size).Take(60))
            {
                string name = Path.GetFileNameWithoutExtension(p);
                bool mentioned = name.Length > 3 && code.Contains(name);
                sb.AppendLine($"   {Size(p) / 1048576f,7:F2} MB  {p}{(mentioned ? "   [code]" : "")}");
            }
            if (group.Count() > 60) sb.AppendLine($"   ... and {group.Count() - 60} more (smaller) files");
            sb.AppendLine();
        }
        sb.AppendLine($"TOTAL unused: {unused.Count} files, {total / 1048576f:F1} MB");

        // Scripts nobody uses (not on any scene or prefab). Some are added by code on purpose.
        sb.AppendLine();
        sb.AppendLine("== SCRIPTS not on any scene / prefab (some are added by code, check before deleting)");
        foreach (string guid in AssetDatabase.FindAssets("t:MonoScript", new[] { "Assets/Scripts" }))
        {
            string path = AssetDatabase.GUIDToAssetPath(guid);
            if (used.Contains(path)) continue;
            string cls = Path.GetFileNameWithoutExtension(path);
            int uses = System.Text.RegularExpressions.Regex.Matches(code, "\\b" + cls + "\\b").Count;
            sb.AppendLine($"   {path}   (name appears {uses} times in code, 1 = only its own file)");
        }

        string dir = Directory.Exists("D:/UIDesign") ? "D:/UIDesign" : Path.GetDirectoryName(Application.dataPath);
        string file = Path.Combine(dir, "UnusedAssets_Report.txt");
        File.WriteAllText(file, sb.ToString());
        Debug.Log($"Find Unused Assets: {unused.Count} unused files ({total / 1048576f:F1} MB). Report: {file}");
        EditorUtility.RevealInFinder(file);
    }

    private static long Size(string path)
    {
        try { return new FileInfo(path).Length; } catch { return 0; }
    }

    private static string TopFolder(string path)
    {
        string[] parts = path.Split('/');
        return parts.Length <= 3 ? string.Join("/", parts.Take(parts.Length - 1)) : string.Join("/", parts.Take(3));
    }
}
#endif
