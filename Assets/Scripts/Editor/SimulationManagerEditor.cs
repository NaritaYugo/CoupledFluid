using UnityEditor;
using UnityEngine;

// 設定用のUIのみを扱う。実行時のシミュレーションとマテリアルは独立したインスタンスにする。
[CustomEditor(typeof(SimulationManager))]
public sealed class SimulationManagerEditor : Editor
{
    private readonly Editor[] materialEditors = new Editor[2];
    private readonly bool[] materialExpanded = { true, false };
    private Editor fftEditor;
    private bool showFft, showConnections;

    public override void OnInspectorGUI()
    {
        serializedObject.Update();
        EditorGUILayout.LabelField("海の設定", EditorStyles.boldLabel);
        var profile = serializedObject.FindProperty("profile");
        EditorGUILayout.PropertyField(profile);
        EditorGUILayout.PropertyField(serializedObject.FindProperty("computeShaders"), new GUIContent("Compute Shaders"));
        if (profile.objectReferenceValue == null)
            EditorGUILayout.PropertyField(serializedObject.FindProperty("settings"), new GUIContent("シミュレーション設定"), true);
        else
            EditorGUILayout.HelpBox("数値設定と計測の Record は、指定した Profile の Settings を編集してください。", MessageType.Info);
        EditorGUILayout.HelpBox("計測：ビルド後もCtrl+Rで開始／停止、Ctrl+Oで保存フォルダを開きます。Recordは起動時の自動開始です。停止・終了時に送付用ZIPを保存します。設定の変更は再生開始時／Restart時に反映されます。", MessageType.None);
        EditorGUILayout.PropertyField(serializedObject.FindProperty("enableDebugControls"),
            new GUIContent("ゲームビューのデバッグ操作"));

        showConnections = EditorGUILayout.Foldout(showConnections, "シーン参照", true);
        if (showConnections)
        {
            foreach (string property in new[] { "fftOcean", "trackTarget", "terrainLayer", "interactionCamera", "oceanGrid" })
                EditorGUILayout.PropertyField(serializedObject.FindProperty(property));
        }
        serializedObject.ApplyModifiedProperties();

        var manager = (SimulationManager)target;
        showFft = EditorGUILayout.Foldout(showFft, "FFT設定", true);
        if (showFft && manager.fftOcean != null)
        {
            CreateCachedEditor(manager.fftOcean, null, ref fftEditor);
            fftEditor.OnInspectorGUI();
        }

        EditorGUILayout.Space();
        EditorGUILayout.LabelField("外観（マテリアル）", EditorStyles.boldLabel);
        EditorGUILayout.HelpBox("ここでは元のMaterialアセットを編集します。変更は同じアセットを使う他の海にも影響し、再生終了後も残ります。再生中は下のボタンで実行用コピーへ反映できます。未設定だったMaterialを追加する場合はRestartが必要です。", MessageType.Info);
        DrawMaterial(0, "fftOceanMaterial", "SWE・FFT水面");
        DrawMaterial(1, "apicSurfaceMaterial", "APIC SSFR");

        using (new EditorGUI.DisabledScope(!Application.isPlaying || !manager.isActiveAndEnabled))
        {
            if (GUILayout.Button("外観を実行中へ反映（水の状態を維持）")) manager.ApplyAppearance();
            if (GUILayout.Button("シミュレーションをRestart（設定を反映）")) manager.RestartSimulation();
            if (manager.fftOcean != null && GUILayout.Button("FFTをRestart（FFT設定を反映）")) manager.fftOcean.RestartSimulation();
        }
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
        if (fftEditor != null) DestroyImmediate(fftEditor);
    }
}
