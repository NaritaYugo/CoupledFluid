using System;
using UnityEngine;
namespace FluidSimulation
{
    internal sealed class SimulationBuffers : IDisposable
    {
        public ComputeBuffer apicParticle;
        public ComputeBuffer deltaH;
        public ComputeBuffer deltaHu;
        public ComputeBuffer deltaHv;
        public ComputeBuffer sweStateRead;
        public ComputeBuffer sweStateWrite;
        public ComputeBuffer apicGridMass;
        public ComputeBuffer apicGridVelX;
        public ComputeBuffer apicGridVelY;
        public ComputeBuffer apicGridVelZ;
        public ComputeBuffer apicDivergence;
        public ComputeBuffer apicPressureWrite;
        public ComputeBuffer particleCounter;
        public ComputeBuffer pcgR;
        public ComputeBuffer pcgP;
        public ComputeBuffer pcgQ;
        public ComputeBuffer pcgPrecon;
        public ComputeBuffer pcgDotResult;
        public ComputeBuffer pcgScalars;
        public ComputeBuffer activeParticleList;
        public ComputeBuffer activeParticleCount;
        public ComputeBuffer particleDispatchArgs;
        public ComputeBuffer voxelGrid;
        public ComputeBuffer voxelMomX;
        public ComputeBuffer voxelMomY;
        public ComputeBuffer voxelMomZ;
        public ComputeBuffer edgeToVertexTable;
        public ComputeBuffer triangle;
        public ComputeBuffer drawArgs;
        public ComputeBuffer triTable;
        public ComputeBuffer edgeTable;
        public ComputeBuffer voxelBlurA;
        public ComputeBuffer voxelBlurB;
        public ComputeBuffer voxelFinalDensity;
        public void Dispose()
        {
            apicParticle?.Release(); apicParticle = null;
            deltaH?.Release(); deltaH = null;
            deltaHu?.Release(); deltaHu = null;
            deltaHv?.Release(); deltaHv = null;
            sweStateRead?.Release(); sweStateRead = null;
            sweStateWrite?.Release(); sweStateWrite = null;
            apicGridMass?.Release(); apicGridMass = null;
            apicGridVelX?.Release(); apicGridVelX = null;
            apicGridVelY?.Release(); apicGridVelY = null;
            apicGridVelZ?.Release(); apicGridVelZ = null;
            apicDivergence?.Release(); apicDivergence = null;
            apicPressureWrite?.Release(); apicPressureWrite = null;
            particleCounter?.Release(); particleCounter = null;
            pcgR?.Release(); pcgR = null;
            pcgP?.Release(); pcgP = null;
            pcgQ?.Release(); pcgQ = null;
            pcgPrecon?.Release(); pcgPrecon = null;
            pcgDotResult?.Release(); pcgDotResult = null;
            pcgScalars?.Release(); pcgScalars = null;
            activeParticleList?.Release(); activeParticleList = null;
            activeParticleCount?.Release(); activeParticleCount = null;
            particleDispatchArgs?.Release(); particleDispatchArgs = null;
            voxelGrid?.Release(); voxelGrid = null;
            voxelMomX?.Release(); voxelMomX = null;
            voxelMomY?.Release(); voxelMomY = null;
            voxelMomZ?.Release(); voxelMomZ = null;
            edgeToVertexTable?.Release(); edgeToVertexTable = null;
            triangle?.Release(); triangle = null;
            drawArgs?.Release(); drawArgs = null;
            triTable?.Release(); triTable = null;
            edgeTable?.Release(); edgeTable = null;
            voxelBlurA?.Release(); voxelBlurA = null;
            voxelBlurB?.Release(); voxelBlurB = null;
            voxelFinalDensity?.Release(); voxelFinalDensity = null;
        }
    }
}
