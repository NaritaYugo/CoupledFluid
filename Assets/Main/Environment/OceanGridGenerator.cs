using UnityEngine;
using System.Collections.Generic;

public class OceanGridGenerator : MonoBehaviour
{
    [Header("Clipmap Settings")]
    public Material oceanMaterial;
    public int resolution = 128;
    public float baseSize = 100.0f;

    private readonly List<GameObject> generatedObjects = new();
    private readonly List<Mesh> generatedMeshes = new();
    private readonly List<MeshRenderer> generatedRenderers = new();
    private object surfaceOwner;
    private Material surfaceMaterial;

    public void AcquireSurface(object owner, Material material)
    {
        if (surfaceOwner != null && !ReferenceEquals(surfaceOwner, owner))
            throw new System.InvalidOperationException("One ocean grid can only belong to one simulation.");
        surfaceOwner = owner;
        surfaceMaterial = material;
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
            // The SWE shader requires live buffers; never draw with released resources.
            renderer.enabled = surfaceMaterial != null;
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
        if (resolution < 2 || (resolution & 1) != 0 || resolution > 1024 || !(baseSize > 0))
        {
            Debug.LogError("Ocean grid resolution must be even, between 2 and 1024, with a positive size.", this);
            enabled = false;
            return;
        }
        // LOD0: 中心 (穴なし)
        CreateLODMesh("LOD0_Center", baseSize, 0f);

        // LOD1: 中間 (ドーナツ状)
        CreateLODMesh("LOD1_Ring", baseSize * 2f, baseSize);

        // LOD2: 遠景 (ドーナツ状)
        CreateLODMesh("LOD2_Ring", baseSize * 4f, baseSize * 2f);
    }

    void CreateLODMesh(string name, float size, float holeSize)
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

        int numVertices = (resolution + 1) * (resolution + 1);
        Vector3[] vertices = new Vector3[numVertices];
        Vector2[] uvs = new Vector2[numVertices];
        List<int> triangles = new List<int>();

        int v = 0;
        float step = size / resolution;
        float holeRadius = holeSize / 2.0f;

        for (int z = 0; z <= resolution; z++)
        {
            for (int x = 0; x <= resolution; x++)
            {
                float px = x * step - size / 2f;
                float pz = z * step - size / 2f;
                vertices[v] = new Vector3(px, 0, pz);
                uvs[v] = new Vector2((float)x / resolution, (float)z / resolution);

                if (x < resolution && z < resolution)
                {
                    float quadCenterX = px + step / 2f;
                    float quadCenterZ = pz + step / 2f;

                    bool insideHole = (Mathf.Abs(quadCenterX) < holeRadius) && (Mathf.Abs(quadCenterZ) < holeRadius);

                    if (!insideHole)
                    {
                        triangles.Add(v);
                        triangles.Add(v + resolution + 1);
                        triangles.Add(v + 1);
                        triangles.Add(v + 1);
                        triangles.Add(v + resolution + 1);
                        triangles.Add(v + resolution + 2);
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
        mr.SetPropertyBlock(block);
    }
}
