using UnityEditor;
using UnityEngine;

// 設定用のUIのみを扱う。実行時のシミュレーションとマテリアルは独立したインスタンスにする。
[CustomEditor(typeof(SimulationManager))]
public sealed class SimulationManagerEditor : Editor
{
    private readonly Editor[] materialEditors = new Editor[2];
    private readonly bool[] materialExpanded = { true, false };
    private bool showSimulation = true, showDiagnostics = true, showRendering = true, showConnections;

    public override void OnInspectorGUI()
    {
        serializedObject.Update();

        var settings = serializedObject.FindProperty("settings");
        showSimulation = EditorGUILayout.Foldout(showSimulation, "シミュレーション", true);
        if (showSimulation)
        {
            using (new EditorGUI.IndentLevelScope())
            {
                foreach (string group in new[] { "Domain", "Swe", "Pressure", "Coupling", "Interaction" })
                    EditorGUILayout.PropertyField(settings.FindPropertyRelative(group), true);
            }
        }
        showDiagnostics = EditorGUILayout.Foldout(showDiagnostics, "計測", true);
        if (showDiagnostics)
        {
            using (new EditorGUI.IndentLevelScope())
            {
                var diagnostics = settings.FindPropertyRelative("Diagnostics");
                var recordingEnabled = diagnostics.FindPropertyRelative("Enabled");
                EditorGUILayout.PropertyField(recordingEnabled, new GUIContent("計測機能を有効にする"));
                using (new EditorGUI.DisabledScope(!recordingEnabled.boolValue))
                {
                    foreach (string property in new[] { "Record", "PhysicsDetails", "Interval", "Warmup" })
                        EditorGUILayout.PropertyField(diagnostics.FindPropertyRelative(property));
                }
                EditorGUILayout.PropertyField(serializedObject.FindProperty("enableDebugControls"),
                    new GUIContent("ゲームビューのデバッグ操作"));
            }
        }

        serializedObject.ApplyModifiedProperties();
        showRendering = EditorGUILayout.Foldout(showRendering, "レンダリング", true);
        if (showRendering)
        {
            using (new EditorGUI.IndentLevelScope())
            {
                EditorGUILayout.PropertyField(settings.FindPropertyRelative("Surface"), true);
                serializedObject.ApplyModifiedProperties();
                DrawMaterial(0, "fftOceanMaterial", "SWE・FFTマテリアル");
                DrawMaterial(1, "apicSurfaceMaterial", "APICマテリアル");
            }
        }

        showConnections = EditorGUILayout.Foldout(showConnections, "シーン参照", true);
        if (showConnections)
        {
            using (new EditorGUI.IndentLevelScope())
            {
                EditorGUILayout.PropertyField(serializedObject.FindProperty("computeShaders"), new GUIContent("Compute Shaders"));
                foreach (string property in new[] { "fftOcean", "trackTarget", "terrainLayer", "interactionCamera", "oceanGrid" })
                    EditorGUILayout.PropertyField(serializedObject.FindProperty(property));
            }
        }
        serializedObject.ApplyModifiedProperties();
    }

    private void DrawMaterial(int index, string propertyName, string title)
    {
        materialExpanded[index] = EditorGUILayout.Foldout(materialExpanded[index], title, true);
        if (!materialExpanded[index]) return;
        serializedObject.Update();
        var property = serializedObject.FindProperty(propertyName);
        EditorGUILayout.PropertyField(property, new GUIContent("Material"));
        serializedObject.ApplyModifiedProperties();
        var material = property.objectReferenceValue as Material;
        if (material == null) return;
        CreateCachedEditor(material, typeof(MaterialEditor), ref materialEditors[index]);
        materialEditors[index].OnInspectorGUI();
    }

    private void OnDisable()
    {
        foreach (var editor in materialEditors) if (editor != null) DestroyImmediate(editor);
    }
}
