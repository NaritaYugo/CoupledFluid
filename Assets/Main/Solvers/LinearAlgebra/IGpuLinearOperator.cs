using UnityEngine;
namespace FluidSimulation
{
    /// <summary>GPU上で動く正方行列の演算子。PCGでは対称正定値で、対角成分が正であることを前提とする。
    /// Multiplyは入出力に別々の3Dテクスチャを使い、CPUへの読み戻しは行わない。</summary>
    public interface IGpuLinearOperator
    {
        int Count { get; }
        Vector3Int Size { get; }
        void Multiply(RenderTexture input, RenderTexture output);
        void ExtractDiagonal(RenderTexture output);
    }
}
