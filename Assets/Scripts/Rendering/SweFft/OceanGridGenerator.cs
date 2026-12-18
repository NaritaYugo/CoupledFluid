using UnityEngine;
using System.Collections.Generic;

public class OceanGridGenerator : MonoBehaviour
{
    [Header("Clipmap Settings")]
    public Material oceanMaterial;
    public int resolution = 128;
    public float baseSize = 100.0f;
    [Header("Distant FFT")]
    [Tooltip("近距離の3段に追加する遠景リング数。1段ごとに幅を2倍にする。")]
    [Range(0, 4)] public int distantLodCount = 3;
    [Header("Horizon")]
    [Min(1f)] public float horizonSize = 4000f;

    private readonly List<GameObject> generatedObjects = new();
    private readonly List<Mesh> generatedMeshes = new();
    private readonly List<MeshRenderer> generatedRenderers = new();
    private object surfaceOwner;
    private Material surfaceMaterial;
    private bool surfaceVisible = true;

    public void AcquireSurface(object owner, Material material)
    {
        if (surfaceOwner != null && !ReferenceEquals(surfaceOwner, owner))
            throw new System.InvalidOperationException("One ocean grid can only belong to one simulation.");
        surfaceOwner = owner;
        surfaceMaterial = material;
        surfaceVisible = true;
        ApplySurface();
    }

    public void SetSurfaceVisible(object owner, bool visible)
    {
        if (!ReferenceEquals(surfaceOwner, owner)) return;
        surfaceVisible = visible;
        ApplySurface();
    }

    public void ReleaseSurface(object owner)
    {
        if (!ReferenceEquals(surfaceOwner, owner)) return;
        surfaceOwner = null;
        surfaceMaterial = null;
        ApplySurface();
    }

    private void ApplySurface()
    {
        foreach (var renderer in generatedRenderers)
        {
            renderer.sharedMaterial = surfaceMaterial != null ? surfaceMaterial : oceanMaterial;
            // SWEシェーダーには有効なバッファが必要なので、解放後は描画しない
            renderer.enabled = surfaceMaterial != null && surfaceVisible;
        }
    }

    private void OnDisable()
    {
        foreach (var obj in generatedObjects) { obj.SetActive(false); Destroy(obj); }
        foreach (var mesh in generatedMeshes) Destroy(mesh);
        generatedObjects.Clear(); generatedMeshes.Clear(); generatedRenderers.Clear();
    }

    private void OnEnable()
    {
        // 4の倍数でリングの穴を格子に揃え、16分割以上で内外周の遷移帯を確保する。
        if (resolution < 16 || resolution % 4 != 0 || resolution > 1024 || !(baseSize > 0) ||
            !float.IsFinite(baseSize) || distantLodCount < 0 || distantLodCount > 4 ||
            !float.IsFinite(horizonSize) || horizonSize <= baseSize * (1 << (2 + distantLodCount)))
        {
            Debug.LogError("海面メッシュの分割数は16〜1024の4の倍数にし、水平線のサイズは外周FFTメッシュより大きくしてください。", this);
            enabled = false;
            return;
        }
        // 近距離の密度は変えず、追加の遠景リングだけ分割数を最大1/4にする。
        // 4の倍数と隣接格子の整数比を保ち、境界の頂点を一致させる。
        int distantResolution = resolution;
        for (int i = 0; i < 2; i++)
        {
            // 接続帯が内周まで達する低解像度では、これ以上間引かない。
            if (distantResolution < 48 || distantResolution % 8 != 0) break;
            distantResolution /= 2;
        }

        CreateLODMesh("LOD0_Center", baseSize, 0f, resolution, baseSize * 2f / resolution);
        CreateLODMesh("LOD1_Ring", baseSize * 2f, baseSize, resolution, baseSize * 4f / resolution);

        float outerSize = baseSize * 4f;
        int outerResolution = distantLodCount > 0 ? distantResolution : resolution;
        CreateLODMesh("LOD2_Ring", outerSize, baseSize * 2f, resolution,
            outerSize * 2f / outerResolution, distantLodCount == 0);
        for (int i = 0; i < distantLodCount; i++)
        {
            float innerSize = outerSize;
            outerSize *= 2f;
            CreateLODMesh($"LOD{i + 3}_Ring", outerSize, innerSize, distantResolution,
                outerSize * 2f / distantResolution, i == distantLodCount - 1);
        }

        // 波を消す処理と水平線リングは、拡張したFFTの最外周へ移す。
        CreateHorizonMesh(outerSize, outerResolution);
    }

    private void CreateHorizonMesh(float innerSize, int innerResolution)
    {
        float innerRadius = innerSize * 0.5f;
        float outerRadius = horizonSize * 0.5f;
        int segmentsPerSide = innerResolution / 4;

        var obj = new GameObject("Horizon_Ring");
        generatedObjects.Add(obj);
        obj.transform.SetParent(transform, false);
        var filter = obj.AddComponent<MeshFilter>();
        var renderer = obj.AddComponent<MeshRenderer>();
        generatedRenderers.Add(renderer);
        ApplySurface();

        int rowLength = segmentsPerSide + 1;
        int sideLength = rowLength * 2;
        var vertices = new Vector3[4 * sideLength];
        var triangles = new int[4 * segmentsPerSide * 6];
        int index = 0;
        for (int side = 0; side < 4; side++)
        {
            int sideStart = side * sideLength;
            for (int row = 0; row < 2; row++)
            {
                float radius = row == 0 ? innerRadius : outerRadius;
                for (int i = 0; i <= segmentsPerSide; i++)
                {
                    float t = (float)i / segmentsPerSide;
                    Vector2 point = side switch
                    {
                        0 => new Vector2(Mathf.Lerp(-radius, radius, t), -radius),
                        1 => new Vector2(radius, Mathf.Lerp(-radius, radius, t)),
                        2 => new Vector2(Mathf.Lerp(radius, -radius, t), radius),
                        _ => new Vector2(-radius, Mathf.Lerp(radius, -radius, t))
                    };
                    vertices[sideStart + row * rowLength + i] = new Vector3(point.x, 0f, point.y);

                    if (row == 1 || i == segmentsPerSide) continue;
                    int a = sideStart + row * rowLength + i;
                    int b = a + 1;
                    int c = a + rowLength;
                    int d = c + 1;
                    triangles[index++] = a;
                    triangles[index++] = b;
                    triangles[index++] = c;
                    triangles[index++] = b;
                    triangles[index++] = d;
                    triangles[index++] = c;
                }
            }
        }

        var mesh = new Mesh { name = "Horizon_Ring" };
        generatedMeshes.Add(mesh);
        if (vertices.Length > 65535) mesh.indexFormat = UnityEngine.Rendering.IndexFormat.UInt32;
        mesh.vertices = vertices;
        mesh.triangles = triangles;
        mesh.bounds = new Bounds(Vector3.zero, new Vector3(horizonSize, 1000f, horizonSize));
        filter.sharedMesh = mesh;

        var block = new MaterialPropertyBlock();
        block.SetFloat("_MeshSize", innerSize);
        block.SetFloat("_CurrentGridSize", innerSize / innerResolution);
        block.SetFloat("_CoarseGridSize", innerSize * 2f / innerResolution);
        block.SetFloat("_ClipmapBaseGridSize", baseSize / resolution);
        block.SetFloat("_StaticHorizon", 1f);
        renderer.SetPropertyBlock(block);
    }

    void CreateLODMesh(string name, float size, float holeSize, int subdivisions,
        float coarseGridSize, bool fadeOuterWaves = false)
    {
        GameObject lodObj = new GameObject(name);
        generatedObjects.Add(lodObj);
        lodObj.transform.SetParent(this.transform, false);
        lodObj.transform.localPosition = Vector3.zero;

        MeshFilter mf = lodObj.AddComponent<MeshFilter>();
        MeshRenderer mr = lodObj.AddComponent<MeshRenderer>();
        generatedRenderers.Add(mr);
        ApplySurface();

        Mesh mesh = new Mesh { name = name };
        generatedMeshes.Add(mesh);
        mesh.indexFormat = UnityEngine.Rendering.IndexFormat.UInt32;

        int numVertices = (subdivisions + 1) * (subdivisions + 1);
        Vector3[] vertices = new Vector3[numVertices];
        Vector2[] uvs = new Vector2[numVertices];
        List<int> triangles = new List<int>();

        int v = 0;
        float step = size / subdivisions;
        float holeRadius = holeSize / 2.0f;

        for (int z = 0; z <= subdivisions; z++)
        {
            for (int x = 0; x <= subdivisions; x++)
            {
                float px = x * step - size / 2f;
                float pz = z * step - size / 2f;
                vertices[v] = new Vector3(px, 0, pz);
                uvs[v] = new Vector2((float)x / subdivisions, (float)z / subdivisions);

                if (x < subdivisions && z < subdivisions)
                {
                    float quadCenterX = px + step / 2f;
                    float quadCenterZ = pz + step / 2f;

                    bool insideHole = (Mathf.Abs(quadCenterX) < holeRadius) && (Mathf.Abs(quadCenterZ) < holeRadius);

                    if (!insideHole)
                    {
                        triangles.Add(v);
                        triangles.Add(v + subdivisions + 1);
                        triangles.Add(v + 1);
                        triangles.Add(v + 1);
                        triangles.Add(v + subdivisions + 1);
                        triangles.Add(v + subdivisions + 2);
                    }
                }
                v++;
            }
        }

        mesh.vertices = vertices;
        mesh.uv = uvs;
        mesh.triangles = triangles.ToArray();
        mesh.RecalculateNormals();

        mesh.bounds = new Bounds(Vector3.zero, new Vector3(size * 2, 1000f, size * 2));

        mf.sharedMesh = mesh;

        MaterialPropertyBlock block = new MaterialPropertyBlock();
        block.SetFloat("_MeshSize", size);
        block.SetFloat("_CurrentGridSize", step);
        block.SetFloat("_CoarseGridSize", coarseGridSize);
        block.SetFloat("_ClipmapBaseGridSize", baseSize / resolution);
        if (fadeOuterWaves)
        {
            // 外周の波を消して、静止した水平線リングと同じ高さにつなぐ
            block.SetFloat("_WaveFadeStart", size * 0.3f);
            block.SetFloat("_WaveFadeEnd", size * 0.5f);
        }
        mr.SetPropertyBlock(block);
    }
}
