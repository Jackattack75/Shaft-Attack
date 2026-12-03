#if UNITY_EDITOR
using System;
using System.Globalization;
using System.IO;
using System.Text;
using UnityEditor;
using UnityEditor.Rendering;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using ShaftAttack;

/// <summary>
/// TEMPORARY (Claude, 12-02, big world / dark caves). Delete after use.
/// In edit mode, runs the lines of Assets/ShaftAttack/_ClaudeShots~/edit_request.txt once (then renames it), logging to
/// edit_log.txt and writing "done" to edit_done.txt:
///   dumpurp            copies the URP lighting include files into _ClaudeShots~/urp/ to read
///   urpsettings        every setting of the active URP asset and its renderer into urp_settings.txt
///   regendigby         writes ShaftAttack/Digby Lit again (DigbyLitShader)
///   shadercheck path   compiles the shader's ForwardLit pass for Metal with a few keyword sets and logs any errors
///   setup              the 12-02 world: terrain size/layers, no arena, ArenaLight off, player and test target moved,
///                      headlamp, bomb material on Digby Lit; saves the scene, prefab and material
/// </summary>
[InitializeOnLoad]
public static class ClaudeEditTasks
{
    private static string Dir { get { return Path.Combine(Application.dataPath, "ShaftAttack/_ClaudeShots~"); } }

    static ClaudeEditTasks()
    {
        EditorApplication.update -= Tick;
        EditorApplication.update += Tick;
    }

    private static void Log(string s)
    {
        try { File.AppendAllText(Path.Combine(Dir, "edit_log.txt"), s + "\n"); } catch (Exception) { }
    }

    private static string F(float v) { return v.ToString("0.###", CultureInfo.InvariantCulture); }

    private static void Tick()
    {
        if (EditorApplication.isPlayingOrWillChangePlaymode || EditorApplication.isCompiling || EditorApplication.isUpdating) return;
        string req = Path.Combine(Dir, "edit_request.txt");
        if (!File.Exists(req)) return;
        string[] lines = File.ReadAllLines(req);
        try { File.Delete(Path.Combine(Dir, "edit_request.old")); File.Move(req, Path.Combine(Dir, "edit_request.old")); }
        catch (Exception) { File.Delete(req); }
        File.WriteAllText(Path.Combine(Dir, "edit_done.txt"), "running");
        foreach (string raw in lines)
        {
            string line = raw.Trim();
            if (line.Length == 0 || line.StartsWith("#")) continue;
            string[] w = line.Split(new[] { ' ' }, 2, StringSplitOptions.RemoveEmptyEntries);
            Log(DateTime.Now.ToString("HH:mm:ss") + " > " + line);
            try
            {
                switch (w[0])
                {
                    case "dumpurp": DumpUrp(); break;
                    case "urpsettings": UrpSettings(); break;
                    case "regendigby": RegenDigby(); break;
                    case "shadercheck": ShaderCheck(w[1].Trim()); break;
                    case "setup": Setup(); break;
                    case "terrainset": TerrainSet(w[1].Trim().Split(' ')); break;
                    case "lampset": LampSet(w[1].Trim().Split(' ')); break;
                    case "savescene":
                        UnityEngine.SceneManagement.Scene sc = EditorSceneManager.GetActiveScene();
                        EditorSceneManager.MarkSceneDirty(sc);
                        Log("  saved " + sc.path + " " + EditorSceneManager.SaveScene(sc));
                        break;
                    default: Log("  unknown " + w[0]); break;
                }
            }
            catch (Exception e)
            {
                Log("  ERROR " + e.GetType().Name + ": " + e.Message + "\n" + e.StackTrace);
            }
        }
        File.WriteAllText(Path.Combine(Dir, "edit_done.txt"), "done");
    }

    // ------------------------------------------------------------------ reading URP

    private static string Real(string virtualPath)
    {
        UnityEditor.PackageManager.PackageInfo info = UnityEditor.PackageManager.PackageInfo.FindForAssetPath(virtualPath);
        if (info == null) return Path.GetFullPath(virtualPath);
        return Path.Combine(info.resolvedPath, virtualPath.Substring(("Packages/" + info.name + "/").Length));
    }

    private static void DumpUrp()
    {
        const string urp = "Packages/com.unity.render-pipelines.universal/";
        string outDir = Path.Combine(Dir, "urp");
        Directory.CreateDirectory(outDir);
        foreach (string f in new[] { "ShaderLibrary/RealtimeLights.hlsl", "ShaderLibrary/Lighting.hlsl", "ShaderLibrary/GlobalIllumination.hlsl",
                                     "ShaderLibrary/AmbientOcclusion.hlsl", "Shaders/LitForwardPass.hlsl", "ShaderLibrary/Input.hlsl",
                                     "ShaderLibrary/Core.hlsl" })
        {
            string real = Real(urp + f);
            if (File.Exists(real)) { File.Copy(real, Path.Combine(outDir, Path.GetFileName(f) + ".txt"), true); Log("  copied " + f); }
            else Log("  missing " + f + " (" + real + ")");
        }
        UnityEditor.PackageManager.PackageInfo pi = UnityEditor.PackageManager.PackageInfo.FindForAssetPath(urp + "package.json");
        if (pi != null) Log("  URP " + pi.version);
    }

    private static void Dump(UnityEngine.Object o, StringBuilder b)
    {
        if (o == null) { b.Append("(none)\n"); return; }
        b.Append("== " + o.name + " (" + o.GetType().Name + ")\n");
        SerializedObject so = new SerializedObject(o);
        SerializedProperty p = so.GetIterator();
        bool enter = true;
        while (p.NextVisible(enter))
        {
            enter = p.propertyType == SerializedPropertyType.Generic && p.depth < 2 && !p.isArray;
            string v;
            switch (p.propertyType)
            {
                case SerializedPropertyType.Integer: v = p.intValue.ToString(); break;
                case SerializedPropertyType.Boolean: v = p.boolValue.ToString(); break;
                case SerializedPropertyType.Float: v = F(p.floatValue); break;
                case SerializedPropertyType.String: v = p.stringValue; break;
                case SerializedPropertyType.Enum: v = p.enumValueIndex >= 0 && p.enumValueIndex < p.enumDisplayNames.Length ? p.enumDisplayNames[p.enumValueIndex] : p.intValue.ToString(); break;
                case SerializedPropertyType.ObjectReference: v = p.objectReferenceValue != null ? p.objectReferenceValue.name + " (" + p.objectReferenceValue.GetType().Name + ")" : "null"; break;
                case SerializedPropertyType.Vector3: v = p.vector3Value.ToString(); break;
                case SerializedPropertyType.Vector2: v = p.vector2Value.ToString(); break;
                case SerializedPropertyType.Color: v = p.colorValue.ToString(); break;
                default: v = p.isArray ? "[" + p.arraySize + "]" : "(" + p.propertyType + ")"; break;
            }
            b.Append(new string(' ', p.depth * 2) + p.propertyPath + " = " + v + "\n");
        }
    }

    private static void UrpSettings()
    {
        StringBuilder b = new StringBuilder();
        RenderPipelineAsset rp = GraphicsSettings.currentRenderPipeline;
        Dump(rp, b);
        if (rp != null)
        {
            SerializedObject so = new SerializedObject(rp);
            SerializedProperty list = so.FindProperty("m_RendererDataList");
            if (list != null)
                for (int i = 0; i < list.arraySize; i++)
                {
                    UnityEngine.Object rd = list.GetArrayElementAtIndex(i).objectReferenceValue;
                    Dump(rd, b);
                    if (rd == null) continue;
                    SerializedProperty feats = new SerializedObject(rd).FindProperty("m_RendererFeatures");
                    if (feats != null)
                        for (int k = 0; k < feats.arraySize; k++) Dump(feats.GetArrayElementAtIndex(k).objectReferenceValue, b);
                }
        }
        foreach (Volume v in UnityEngine.Object.FindObjectsByType<Volume>(FindObjectsInactive.Include, FindObjectsSortMode.None))
        {
            b.Append("VOLUME " + v.name + " global " + v.isGlobal + " profile " + (v.sharedProfile != null ? v.sharedProfile.name : "null") + "\n");
            if (v.sharedProfile != null)
                foreach (VolumeComponent c in v.sharedProfile.components) Dump(c, b);
        }
        File.WriteAllText(Path.Combine(Dir, "urp_settings.txt"), b.ToString());
        Log("  wrote urp_settings.txt (" + b.Length + " chars)");
    }

    // ------------------------------------------------------------------ shaders

    private static void RegenDigby()
    {
        Shader s = ShaftAttack.EditorTools.DigbyLitShader.Get(ShaftAttack.EditorTools.DigbyImport.LitShaderPath);
        Log("  Digby Lit -> " + (s != null ? s.name : "null") + " hasError " + (s != null && ShaderUtil.ShaderHasError(s)));
    }

    private static void ShaderCheck(string path)
    {
        Shader s = AssetDatabase.LoadAssetAtPath<Shader>(path);
        if (s == null) { Log("  no shader at " + path); return; }
        Log("  " + s.name + " supported " + s.isSupported + " hasError " + ShaderUtil.ShaderHasError(s));
        foreach (ShaderMessage m in ShaderUtil.GetShaderMessages(s))
            Log("    msg " + m.severity + " " + m.message + " @" + m.file + ":" + m.line + " " + m.platform);
        ShaderData data = ShaderUtil.GetShaderData(s);
        string[][] sets =
        {
            new string[0],
            new[] { "_MAIN_LIGHT_SHADOWS_CASCADE", "_ADDITIONAL_LIGHTS", "_CLUSTER_LIGHT_LOOP", "_SHADOWS_SOFT" },
            new[] { "_MAIN_LIGHT_SHADOWS", "_ADDITIONAL_LIGHTS", "_ADDITIONAL_LIGHT_SHADOWS", "_SHADOWS_SOFT", "_SCREEN_SPACE_OCCLUSION" },
            new[] { "_ADDITIONAL_LIGHTS_VERTEX", "FOG_LINEAR" },
            new[] { "_NORMALMAP", "_EMISSION", "_MAIN_LIGHT_SHADOWS_CASCADE", "_CLUSTER_LIGHT_LOOP" },
        };
        for (int si = 0; si < data.SubshaderCount; si++)
        {
            ShaderData.Subshader sub = data.GetSubshader(si);
            for (int pi = 0; pi < sub.PassCount; pi++)
            {
                ShaderData.Pass pass = sub.GetPass(pi);
                if (pass.Name != "ForwardLit") continue;
                foreach (string[] kw in sets)
                    foreach (ShaderType st in new[] { ShaderType.Vertex, ShaderType.Fragment })
                    {
                        ShaderData.VariantCompileInfo info = pass.CompileVariant(st, kw, ShaderCompilerPlatform.Metal, BuildTarget.StandaloneOSX);
                        string head = "    sub " + si + " pass " + pi + " " + st + " [" + string.Join(" ", kw) + "] ok " + info.Success;
                        Log(head);
                        foreach (ShaderMessage m in info.Messages)
                            Log("      " + m.severity + " " + m.message + " @" + m.file + ":" + m.line);
                    }
            }
        }
    }

    // ------------------------------------------------------------------ the 12-02 world

    private static void LampSet(string[] a)
    {
        const string prefabPath = "Assets/ShaftAttack/Prefabs/Player.prefab";
        GameObject root = PrefabUtility.LoadPrefabContents(prefabPath);
        try
        {
            foreach (Light l in root.GetComponentsInChildren<Light>(true))
            {
                if (l.name != "Headlamp") continue;
                l.intensity = float.Parse(a[0], CultureInfo.InvariantCulture);
                l.range = float.Parse(a[1], CultureInfo.InvariantCulture);
                l.spotAngle = float.Parse(a[2], CultureInfo.InvariantCulture);
                l.innerSpotAngle = float.Parse(a[3], CultureInfo.InvariantCulture);
                Log("  headlamp now: intensity " + F(l.intensity) + " range " + F(l.range) + " angle " + F(l.spotAngle) + "/" + F(l.innerSpotAngle) + " shadows " + l.shadows);
            }
            PrefabUtility.SaveAsPrefabAsset(root, prefabPath);
        }
        finally
        {
            PrefabUtility.UnloadPrefabContents(root);
        }
    }

    private static void TerrainSet(string[] a)
    {
        SmoothTerrain t = UnityEngine.Object.FindFirstObjectByType<SmoothTerrain>(FindObjectsInactive.Include);
        if (t == null) { Log("  no SmoothTerrain"); return; }
        SerializedObject so = new SerializedObject(t);
        SerializedProperty p = so.FindProperty(a[0]);
        if (p == null) { Log("  no property " + a[0]); return; }
        Func<int, float> f = i => float.Parse(a[i], CultureInfo.InvariantCulture);
        switch (p.propertyType)
        {
            case SerializedPropertyType.Float: p.floatValue = f(1); break;
            case SerializedPropertyType.Integer: p.intValue = int.Parse(a[1]); break;
            case SerializedPropertyType.Boolean: p.boolValue = a[1] == "1" || a[1] == "true"; break;
            case SerializedPropertyType.Vector2: p.vector2Value = new Vector2(f(1), f(2)); break;
            case SerializedPropertyType.Vector3: p.vector3Value = new Vector3(f(1), f(2), f(3)); break;
            default: Log("  can't set " + p.propertyType); return;
        }
        so.ApplyModifiedProperties();
        Log("  terrain." + a[0] + " = " + string.Join(" ", a, 1, a.Length - 1));
    }

    private static void Setup()
    {
        const string scenePath = "Assets/ShaftAttack/Scenes/Dig_Test.unity";
        UnityEngine.SceneManagement.Scene scene = EditorSceneManager.GetActiveScene();
        if (scene.path != scenePath)
        {
            Log("  active scene was " + scene.path + "; opening Dig_Test");
            scene = EditorSceneManager.OpenScene(scenePath, OpenSceneMode.Single);
        }

        SmoothTerrain t = UnityEngine.Object.FindFirstObjectByType<SmoothTerrain>(FindObjectsInactive.Include);
        if (t == null) { Log("  no SmoothTerrain"); return; }
        SerializedObject so = new SerializedObject(t);
        so.FindProperty("chunksX").intValue = 16;
        so.FindProperty("chunksY").intValue = 15;
        so.FindProperty("chunksZ").intValue = 16;
        so.FindProperty("surfaceHeight").floatValue = 106f;
        so.FindProperty("layerWander").floatValue = 3f;
        so.FindProperty("carveArena").boolValue = false;
        SerializedProperty layers = so.FindProperty("layers");
        float[] tops = { 9999f, 81f, 56f, 31f };
        for (int i = 0; i < layers.arraySize && i < tops.Length; i++)
            layers.GetArrayElementAtIndex(i).FindPropertyRelative("topHeight").floatValue = tops[i];
        so.ApplyModifiedProperties();
        Log("  terrain: chunks " + t.chunksX + "x" + t.chunksY + "x" + t.chunksZ + " surface " + F(t.surfaceHeight) + " wander " + F(t.layerWander) +
            " arena " + t.carveArena + " layer tops " + string.Join(", ", Array.ConvertAll(t.layers, l => l.name + " " + F(l.topHeight))) +
            " | caves " + t.caveCount + " width " + t.caveWidth + " rooms " + t.caveRoomWidth + " branches " + t.caveBranches + " deep " + t.caveDeepEnd);
        StringBuilder nb = new StringBuilder("  new settings:");
        foreach (string n in new[] { "hardnessEffect", "minDigRadius", "darkUnderground", "caveAmbient", "darkStart", "darkDepth", "sunDepth" })
        {
            SerializedProperty p = so.FindProperty(n);
            nb.Append(" " + n + "=" + (p == null ? "missing" : p.propertyType == SerializedPropertyType.Boolean ? p.boolValue.ToString() : F(p.floatValue)));
        }
        Log(nb.ToString());

        foreach (Light l in UnityEngine.Object.FindObjectsByType<Light>(FindObjectsInactive.Include, FindObjectsSortMode.None))
            if (l.name == "ArenaLight")
            {
                Undo.RecordObject(l.gameObject, "ArenaLight off");
                l.gameObject.SetActive(false);
                Log("  ArenaLight off");
            }

        PlayerMotor m = UnityEngine.Object.FindFirstObjectByType<PlayerMotor>(FindObjectsInactive.Include);
        if (m != null)
        {
            Undo.RecordObject(m.transform, "move player");
            m.transform.position = new Vector3(64f, 109f, 58f);
            Log("  player -> " + m.transform.position);
        }
        TargetDummy d = UnityEngine.Object.FindFirstObjectByType<TargetDummy>(FindObjectsInactive.Include);
        if (d != null)
        {
            Undo.RecordObject(d.transform, "move target");
            d.transform.position = new Vector3(64f, 106f, 66f);
            Log("  test target " + d.name + " -> " + d.transform.position);
        }
        EditorSceneManager.MarkSceneDirty(scene);
        Log("  scene saved " + EditorSceneManager.SaveScene(scene));

        // the headlamp: reaches across the big caves now that it's the only light down there
        const string prefabPath = "Assets/ShaftAttack/Prefabs/Player.prefab";
        GameObject root = PrefabUtility.LoadPrefabContents(prefabPath);
        try
        {
            foreach (Light l in root.GetComponentsInChildren<Light>(true))
            {
                if (l.name != "Headlamp") continue;
                Log("  headlamp was: intensity " + F(l.intensity) + " range " + F(l.range) + " angle " + F(l.spotAngle) + "/" + F(l.innerSpotAngle) + " shadows " + l.shadows);
                l.intensity = 16f;
                l.range = 45f;
                l.spotAngle = 80f;
                l.innerSpotAngle = 34f;
                l.shadows = LightShadows.Soft;
                l.shadowStrength = 1f;
                l.shadowNearPlane = 0.2f;
                Log("  headlamp now: intensity " + F(l.intensity) + " range " + F(l.range) + " angle " + F(l.spotAngle) + "/" + F(l.innerSpotAngle) + " shadows " + l.shadows);
            }
            PrefabUtility.SaveAsPrefabAsset(root, prefabPath);
        }
        finally
        {
            PrefabUtility.UnloadPrefabContents(root);
        }

        // the bomb goes dark underground too (Digby Lit = URP Lit + the darkness + capped near lights)
        Shader dl = ShaftAttack.EditorTools.DigbyLitShader.Get(ShaftAttack.EditorTools.DigbyImport.LitShaderPath);
        Material bomb = AssetDatabase.LoadAssetAtPath<Material>("Assets/ShaftAttack/Materials/Bomb.mat");
        if (bomb != null && dl != null && dl.name == ShaftAttack.EditorTools.DigbyLitShader.ShaderName)
        {
            bomb.shader = dl;
            EditorUtility.SetDirty(bomb);
            Log("  Bomb.mat -> " + dl.name);
        }
        AssetDatabase.SaveAssets();
    }
}
#endif
