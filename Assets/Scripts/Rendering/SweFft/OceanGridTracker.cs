using UnityEngine;
using UnityEngine.Scripting.APIUpdating;

// 旧コンポーネント名からの移行情報を残し、シーンの参照と設定を引き継ぐ。
[MovedFrom(true, sourceNamespace: "", sourceAssembly: "Assembly-CSharp", sourceClassName: "FftTracker")]
public class OceanGridTracker : MonoBehaviour
{
    public Transform target;
    public float waterHeight = 0.0f;
    
    [Header("References")]
    public OceanGridGenerator gridGenerator;

    void Start()
    {
        if (gridGenerator == null) {
            gridGenerator = GetComponent<OceanGridGenerator>();
        }
    }

    void LateUpdate()
    {
        if (target != null && gridGenerator != null)
        {
            // 格子へのスナップは各LODの頂点側で行う。中心は連続追従させ、
            // スナップのたびに遠景の頂点位置やモーフ率が飛ぶことを防ぐ。
            transform.position = new Vector3(target.position.x, waterHeight, target.position.z);
            transform.rotation = Quaternion.identity;
        }
    }
}
