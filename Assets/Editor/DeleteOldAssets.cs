#if UNITY_EDITOR
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;

/// <summary>
/// Menu: Tools > Delete Old Unused Assets.
/// Deletes the old models, their materials and texture maps, the old NavMesh files and the template leftovers
/// that the "Find Unused Assets" report listed. Textures of the models that are still used are NOT touched.
/// Before it deletes, it copies every file (and its .meta) to D:\UIDesign\DeletedAssets_Backup, with the same folder names.
/// Files that do not exist are skipped, so it is safe to run twice. You can remove this script afterwards.
/// </summary>
public static class DeleteOldAssets
{
    private const string A = "Assets/Assets/";

    private static IEnumerable<string> Paths()
    {
        // Old models
        yield return A + "Bedroom/box.fbx";
        yield return A + "Bedroom/cat_toy/cat/cat.fbx";
        yield return A + "character/Bunny/Bunny.fbx";

        // Texture maps of the old cat model
        foreach (string m in new[] { "Normal", "MetallicSmoothness", "AlbedoTransparency" })
            yield return A + "Bedroom/cat_toy/cat/texture/cat_low_PM3D_Ring3D1_" + m + ".png";

        // Old materials that nothing uses
        yield return A + "Bedroom/Deskprops/Materials/Desk Props_Material.152_AlbedoTransparency.mat";
        yield return A + "Bedroom/Deskprops/Materials/Desk Props_Material.162_MetallicSmoothness.mat";
        yield return A + "Bedroom/toy/Materials/toy_Material.001_AlbedoTransparency.mat";
        yield return A + "character/Cat/Materials/Cat_LOW_Cat2_AlbedoTransparency.1002.mat";

        // Attic cabinet set (material + its 3 maps, none used)
        yield return A + "Attic/Arric_Texture/Materials/arric_Cabinet1_AlbedoTransparency.1001.mat";
        foreach (string m in new[] { "Normal", "AlbedoTransparency", "MetallicSmoothness" })
            yield return A + "Attic/Arric_Texture/arric_Cabinet1_" + m + ".1001.png";

        // Kitchen oven set (material + its 4 maps, none used)
        yield return A + "Kitchen/Kitchen_Texture/Materials/Kichen_Oven_AlbedoTransparency.1001.mat";
        foreach (string m in new[] { "Normal", "AlbedoTransparency", "MetallicSmoothness", "Height" })
            yield return A + "Kitchen/Kitchen_Texture/Kichen_Oven_" + m + ".1001.png";

        // Living room: three old material sets (material + all its maps, none used)
        foreach (string set in new[] { "Material.018", "Material.067", "Material.069" })
        {
            yield return A + "LivingRoom/Materials/" + set + ".mat";
            foreach (string m in new[] { "Mixed_AO", "Normal", "Base_Color", "Height", "Roughness", "Metallic" })
                yield return A + "LivingRoom/Materials/" + set + "_" + m + ".png";
        }

        // Old NavMesh files (not used by any scene)
        string s = "Assets/Scenes/";
        foreach (string n in new[] { "NavMesh-Floor (1)", "NavMesh-Plan", "NavMesh-Floor", "NavMesh-GameObject 1", "NavMesh-Plane", "NavMesh-NavMesh", "NavMesh-GameObject" })
            yield return s + "Day_01/" + n + ".asset";
        foreach (string n in new[] { "NavMesh-GameObject", "NavMesh-NavMesh 1", "NavMesh-Navmesh" })
            yield return s + "Day_02/" + n + ".asset";
        foreach (string n in new[] { "NavMesh-NavMesh 1", "NavMesh-Floor", "NavMesh-NavMesh" })
            yield return s + "Day_03/" + n + ".asset";
        yield return s + "Game/NavMesh-Cube (1).asset";
        foreach (string n in new[] { "NavMesh-NavMesh Surface", "NavMesh-Plan", "NavMesh-Floor1" })
            yield return s + "Next Scene Name/" + n + ".asset";

        // Unity template leftovers
        yield return "Assets/Readme.asset";
        yield return "Assets/UserChoices.choices";
        yield return "Assets/TutorialInfo";
    }

    [MenuItem("Tools/Delete Old Unused Assets")]
    public static void Run()
    {
        List<string> found = Paths().Where(p => AssetDatabase.IsValidFolder(p) || File.Exists(p)).ToList();
        if (found.Count == 0) { Debug.Log("Delete Old Unused Assets: nothing to delete."); return; }

        if (!EditorUtility.DisplayDialog("Delete old unused assets",
            $"Delete {found.Count} items (old models, old materials, old maps, old NavMesh files, template leftovers)?\n\nA backup is copied to D:\\UIDesign\\DeletedAssets_Backup first.",
            "Backup and delete", "Cancel")) return;

        string root = Directory.Exists("D:/UIDesign") ? "D:/UIDesign/DeletedAssets_Backup" : "../DeletedAssets_Backup";
        int deleted = 0;
        foreach (string p in found)
        {
            Backup(p, root);
            if (AssetDatabase.DeleteAsset(p)) deleted++;
            else Debug.LogWarning("Delete Old Unused Assets: could not delete " + p);
        }

        // Folders that are now empty (the old NavMesh folders)
        foreach (string folder in new[] { "Assets/Scenes/Game", "Assets/Scenes/Next Scene Name", "Assets/Scenes/Day_01", "Assets/Scenes/Day_02", "Assets/Scenes/Day_03" })
            if (AssetDatabase.IsValidFolder(folder) && AssetDatabase.FindAssets("", new[] { folder }).Length == 0)
                AssetDatabase.DeleteAsset(folder);

        AssetDatabase.Refresh();
        Debug.Log($"Delete Old Unused Assets: deleted {deleted} of {found.Count}. Backup: {root}");
    }

    private static void Backup(string assetPath, string root)
    {
        if (AssetDatabase.IsValidFolder(assetPath))
        {
            foreach (string f in Directory.GetFiles(assetPath, "*", SearchOption.AllDirectories)) Copy(f, root);
            Copy(assetPath + ".meta", root);
        }
        else
        {
            Copy(assetPath, root);
            Copy(assetPath + ".meta", root);
        }
    }

    private static void Copy(string file, string root)
    {
        if (!File.Exists(file)) return;
        string target = Path.Combine(root, file.Replace('\\', '/'));
        Directory.CreateDirectory(Path.GetDirectoryName(target));
        File.Copy(file, target, true);
    }
}
#endif
