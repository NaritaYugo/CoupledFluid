using System;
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
        public void Dispose()
        {
            apicParticle?.Release(); apicParticle = null;
            particleCounter?.Release(); particleCounter = null;
            activeParticleList?.Release(); activeParticleList = null;
            activeParticleCount?.Release(); activeParticleCount = null;
            particleDispatchArgs?.Release(); particleDispatchArgs = null;
            particleDrawArgs?.Release(); particleDrawArgs = null;
        }
    }
}
