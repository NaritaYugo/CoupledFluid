using System;
using UnityEngine;

namespace FluidSimulation
{
    [CreateAssetMenu(menuName = "CoupledFluid/Compute Shaders", fileName = "OceanComputeShaders")]
    public sealed class OceanComputeShaders : ScriptableObject
    {
        [Header("流体シミュレーション")]
        [SerializeField] private ComputeShader swe;
        [SerializeField] private ComputeShader apic;
        [SerializeField] private ComputeShader fft;
        [Header("線形ソルバ")]
        [SerializeField] private ComputeShader pcg;
        [SerializeField] private ComputeShader dotProduct;
        [SerializeField] private ComputeShader stencilMatrix;
        [Header("計測")]
        [SerializeField] private ComputeShader diagnostics;

        public ComputeShader Swe => swe;
        public ComputeShader Apic => apic;
        public ComputeShader Fft => fft;
        public ComputeShader Pcg => pcg;
        public ComputeShader DotProduct => dotProduct;
        public ComputeShader StencilMatrix => stencilMatrix;
        public ComputeShader Diagnostics => diagnostics;

        // ここではアセットの参照だけを保持する。実行用コピーは各ソルバが所有する
        public void Validate()
        {
            if (swe == null || apic == null || fft == null || pcg == null ||
                dotProduct == null || stencilMatrix == null || diagnostics == null)
                throw new InvalidOperationException($"{name} のComputeShader参照に未設定の項目があります。");
        }
    }
}
