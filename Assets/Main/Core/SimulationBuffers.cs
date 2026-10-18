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
        public ComputeBuffer voxelGrid;
        public ComputeBuffer edgeToVertexTable;
        public ComputeBuffer triangle;
        public ComputeBuffer drawArgs;
        public ComputeBuffer voxelDispatchArgs;
        public ComputeBuffer sweColumnDispatchArgs;
        public ComputeBuffer marchingDispatchArgs;
        public ComputeBuffer splashDrawArgs;
        public ComputeBuffer surfaceBounds;
        public ComputeBuffer triTable;
        public ComputeBuffer edgeTable;
        public ComputeBuffer voxelBlurA;
        public ComputeBuffer voxelBlurB;
        public ComputeBuffer voxelFinalDensity;
        public void Dispose()
        {
            apicParticle?.Release(); apicParticle = null;
            particleCounter?.Release(); particleCounter = null;
            activeParticleList?.Release(); activeParticleList = null;
            activeParticleCount?.Release(); activeParticleCount = null;
            particleDispatchArgs?.Release(); particleDispatchArgs = null;
            voxelGrid?.Release(); voxelGrid = null;
            edgeToVertexTable?.Release(); edgeToVertexTable = null;
            triangle?.Release(); triangle = null;
            drawArgs?.Release(); drawArgs = null;
            voxelDispatchArgs?.Release(); voxelDispatchArgs = null;
            sweColumnDispatchArgs?.Release(); sweColumnDispatchArgs = null;
            marchingDispatchArgs?.Release(); marchingDispatchArgs = null;
            splashDrawArgs?.Release(); splashDrawArgs = null;
            surfaceBounds?.Release(); surfaceBounds = null;
            triTable?.Release(); triTable = null;
            edgeTable?.Release(); edgeTable = null;
            voxelBlurA?.Release(); voxelBlurA = null;
            voxelBlurB?.Release(); voxelBlurB = null;
            voxelFinalDensity?.Release(); voxelFinalDensity = null;
        }
    }
}
