using System;
using System.Runtime.InteropServices;
using UnityEngine;
namespace FluidSimulation
{
    internal sealed class SimulationBuffers : IDisposable
    {
        public ComputeBuffer apicParticle;
        public ComputeBuffer particleCounter;
        public ComputeBuffer activeParticleList;
        public ComputeBuffer activeParticleCount;
        public ComputeBuffer particleDispatchArgs;
        public ComputeBuffer particleDrawArgs;
        public ComputeBuffer sweSignalSpeed;

        public SimulationBuffers(int particleCapacity)
        {
            try
            {
                apicParticle = new ComputeBuffer(particleCapacity, Marshal.SizeOf<ApicParticle>(), ComputeBufferType.Default);
                apicParticle.SetData(new ApicParticle[particleCapacity]);
                // 前回の探索開始位置と、今回の更新で予約した粒子枠数。
                particleCounter = new ComputeBuffer(2, sizeof(uint));
                particleCounter.SetData(new uint[] { 0, 0 });
                activeParticleList = new ComputeBuffer(particleCapacity, sizeof(uint), ComputeBufferType.Append);
                activeParticleCount = new ComputeBuffer(1, sizeof(uint), ComputeBufferType.Raw);
                particleDispatchArgs = new ComputeBuffer(3, sizeof(uint), ComputeBufferType.IndirectArguments);
                particleDrawArgs = new ComputeBuffer(4, sizeof(uint), ComputeBufferType.IndirectArguments);
                particleDrawArgs.SetData(new uint[] { 0, 1, 0, 0 });
                // CPUへ返す最大特性速度と最大重力波速だけをバッファにする。
                sweSignalSpeed = new ComputeBuffer(1, sizeof(float) * 2);
                sweSignalSpeed.SetData(new Vector2[] { Vector2.zero });
            }
            catch { Dispose(); throw; }
        }

        public void Dispose()
        {
            apicParticle?.Release(); apicParticle = null;
            particleCounter?.Release(); particleCounter = null;
            activeParticleList?.Release(); activeParticleList = null;
            activeParticleCount?.Release(); activeParticleCount = null;
            particleDispatchArgs?.Release(); particleDispatchArgs = null;
            particleDrawArgs?.Release(); particleDrawArgs = null;
            sweSignalSpeed?.Release(); sweSignalSpeed = null;
        }
    }
}
