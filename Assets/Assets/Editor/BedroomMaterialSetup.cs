using UnityEngine;
using UnityEditor;
using System.IO;
using System.Collections.Generic;

public static class BedroomMaterialSetup
{
    [MenuItem("Tools/Substance/Setup Bedroom Materials")]
    public static void Setup()
    {
        string model = AssetDatabase.GetAssetPath(Selection.activeObject);
        var importer = AssetImporter.GetAtPath(model) as ModelImporter;
        if (importer == null) { Debug.LogError("Select bedroom.dae in Project first."); return; }
        var shader = Shader.Find("Universal Render Pipeline/Lit");
        if (shader == null) { Debug.LogError("URP Lit shader not found."); return; }
        string folder = Path.GetDirectoryName(model).Replace('\\', '/');
        string prefix = Path.GetFileNameWithoutExtension(model) + "_";
        string output = folder + "/GeneratedMaterials";
        if (!AssetDatabase.IsValidFolder(output)) AssetDatabase.CreateFolder(folder, "GeneratedMaterials");
        var textures = new Dictionary<string, string>(System.StringComparer.OrdinalIgnoreCase);
        foreach (string guid in AssetDatabase.FindAssets("t:Texture2D", new[] { folder }))
        {
            string path = AssetDatabase.GUIDToAssetPath(guid);
            string name = Path.GetFileNameWithoutExtension(path);
            if (textures.ContainsKey(name)) { Debug.LogError("Duplicate texture name: " + name); return; }
            textures.Add(name, path);
        }
        int count = 0;
        var missing = new List<string>();
        var ids = new HashSet<AssetImporter.SourceAssetIdentifier>();
        foreach (var asset in AssetDatabase.LoadAllAssetsAtPath(model))
            if (asset is Material source)
                ids.Add(new AssetImporter.SourceAssetIdentifier(typeof(Material), source.name));
        foreach (var entry in importer.GetExternalObjectMap())
            if (entry.Key.type == typeof(Material)) ids.Add(entry.Key);
        if (ids.Count == 0) { Debug.LogError("No imported material names found. Check Materials tab."); return; }
        foreach (var id in ids)
        {
            string key = prefix + id.name;
            var albedo = Load(textures, key + "_AlbedoTransparency", false, false);
            if (albedo == null) { missing.Add(id.name); continue; }
            var metallic = Load(textures, key + "_MetallicSmoothness", false, true);
            var normal = Load(textures, key + "_Normal", true, true);
            string path = output + "/" + key + ".mat";
            var mat = AssetDatabase.LoadAssetAtPath<Material>(path);
            if (mat == null) { mat = new Material(shader); AssetDatabase.CreateAsset(mat, path); }
            mat.shader = shader;
            mat.SetColor("_BaseColor", Color.white);
            mat.SetTexture("_BaseMap", albedo);
            mat.SetFloat("_WorkflowMode", 1);
            mat.DisableKeyword("_SPECULAR_SETUP");
            mat.SetTexture("_MetallicGlossMap", metallic);
            mat.SetFloat("_Metallic", 0);
            mat.SetFloat("_Smoothness", metallic != null ? 1 : 0.5f);
            mat.SetFloat("_SmoothnessTextureChannel", 0);
            mat.DisableKeyword("_SMOOTHNESS_TEXTURE_ALBEDO_CHANNEL_A");
            if (metallic != null) mat.EnableKeyword("_METALLICSPECGLOSSMAP"); else mat.DisableKeyword("_METALLICSPECGLOSSMAP");
            mat.SetTexture("_BumpMap", normal);
            mat.SetFloat("_BumpScale", 1);
            if (normal != null) mat.EnableKeyword("_NORMALMAP"); else mat.DisableKeyword("_NORMALMAP");
            EditorUtility.SetDirty(mat);
            importer.AddRemap(id, mat);
            count++;
        }
        AssetDatabase.SaveAssets();
        importer.SaveAndReimport();
        Debug.Log("Bedroom: mapped " + count + " materials. Unmatched: " + (missing.Count == 0 ? "none" : string.Join(", ", missing)));
    }
    private static Texture2D Load(Dictionary<string,string> textures, string name, bool normal, bool linear)
    {
        if (!textures.TryGetValue(name, out string path)) return null;
        var ti = AssetImporter.GetAtPath(path) as TextureImporter;
        if (ti != null)
        {
            var type = normal ? TextureImporterType.NormalMap : TextureImporterType.Default;
            bool changed = ti.textureType != type || ti.sRGBTexture != !linear;
            ti.textureType = type;
            ti.sRGBTexture = !linear;
            if (!normal && linear && ti.alphaSource != TextureImporterAlphaSource.FromInput) { ti.alphaSource = TextureImporterAlphaSource.FromInput; changed = true; }
            if (changed) ti.SaveAndReimport();
        }
        return AssetDatabase.LoadAssetAtPath<Texture2D>(path);
    }
}
