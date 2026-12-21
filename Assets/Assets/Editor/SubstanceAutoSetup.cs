using UnityEngine;
using UnityEditor;
using System.IO;
using System.Linq;

public static class SubstanceAutoSetup
{
    [MenuItem("Tools/Substance/Auto Setup Materials")]
    static void Setup()
    {
        string model = AssetDatabase.GetAssetPath(Selection.activeObject);
        var importer = AssetImporter.GetAtPath(model) as ModelImporter;
        if (importer == null) { EditorUtility.DisplayDialog("Substance", "Select the model file in Project first.", "OK"); return; }
        string folder = Path.GetDirectoryName(model).Replace('\\', '/');
        string prefix = Path.GetFileNameWithoutExtension(model) + "_";
        var shader = Shader.Find("Universal Render Pipeline/Lit");
        if (shader == null) { Debug.LogError("URP Lit shader not found."); return; }
        var paths = AssetDatabase.FindAssets("t:Texture2D", new[]{folder}).Select(AssetDatabase.GUIDToAssetPath).ToArray();
        string output = folder + "/GeneratedMaterials";
        if (!AssetDatabase.IsValidFolder(output)) AssetDatabase.CreateFolder(folder, "GeneratedMaterials");
        int count = 0;
        const string suffix = "_AlbedoTransparency";
        foreach (string path in paths)
        {
            string name = Path.GetFileNameWithoutExtension(path);
            if (!name.StartsWith(prefix, System.StringComparison.OrdinalIgnoreCase) || !name.EndsWith(suffix)) continue;
            string stem = name.Substring(0, name.Length - suffix.Length);
            string source = stem.Substring(prefix.Length);
            string matPath = output + "/" + stem + ".mat";
            var mat = AssetDatabase.LoadAssetAtPath<Material>(matPath);
            if (mat == null) { mat = new Material(shader); AssetDatabase.CreateAsset(mat, matPath); }
            mat.shader = shader;
            mat.SetColor("_BaseColor", Color.white);
            mat.SetTexture("_BaseMap", Load(path, false, true));
            string metal = paths.FirstOrDefault(p => Path.GetFileNameWithoutExtension(p) == stem + "_MetallicSmoothness");
            string normal = paths.FirstOrDefault(p => Path.GetFileNameWithoutExtension(p) == stem + "_Normal");
            if (metal != null) { mat.SetTexture("_MetallicGlossMap", Load(metal, false, false)); mat.EnableKeyword("_METALLICSPECGLOSSMAP"); mat.SetFloat("_Smoothness", 1); mat.SetFloat("_SmoothnessTextureChannel", 0); }
            if (normal != null) { mat.SetTexture("_BumpMap", Load(normal, true, false)); mat.EnableKeyword("_NORMALMAP"); mat.SetFloat("_BumpScale", 1); }
            mat.SetFloat("_WorkflowMode", 1);
            mat.DisableKeyword("_SPECULAR_SETUP");
            EditorUtility.SetDirty(mat);
            importer.AddRemap(new AssetImporter.SourceAssetIdentifier(typeof(Material), source), mat);
            count++;
        }
        AssetDatabase.SaveAssets();
        if (count > 0) importer.SaveAndReimport();
        EditorUtility.DisplayDialog("Substance", count + " material remaps created. Check the Materials tab and model preview.", "OK");
    }
    static Texture2D Load(string path, bool normal, bool srgb)
    {
        var ti = AssetImporter.GetAtPath(path) as TextureImporter;
        if (ti != null)
        {
            ti.textureType = normal ? TextureImporterType.NormalMap : TextureImporterType.Default;
            ti.sRGBTexture = srgb;
            ti.alphaSource = TextureImporterAlphaSource.FromInput;
            ti.alphaIsTransparency = false;
            ti.SaveAndReimport();
        }
        return AssetDatabase.LoadAssetAtPath<Texture2D>(path);
    }
}
