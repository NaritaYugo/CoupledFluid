using UnityEngine;

namespace FluidSimulation
{
    internal sealed class ApicKernels
    {
        public readonly int PrepareSurfaceDensity, ClearGridWork, CompactGridTiles, FinishGridWork;
        public readonly int ResetScreenParticles, ClassifyScreenParticles, FinishScreenParticles;
        public readonly int ClassifyPressureCells, BuildPressureMatrix, Advect, ClearApicGrid, ClearApicVelocities, ClearPressureGrid, P2G, NormalizeVel, Divergence, ProjectFaces, G2P, Condense, BuildActiveList, SetupDispatchArgs;
        public ApicKernels(ComputeShader shader)
        {
            ClassifyPressureCells = RequiredKernel.Find(shader, "ClassifyPressureCells");
            BuildPressureMatrix = RequiredKernel.Find(shader, "BuildPressureMatrix");
            Advect = RequiredKernel.Find(shader, "Advect");
            ClearApicGrid = RequiredKernel.Find(shader, "ClearApicGrid");
            ClearApicVelocities = RequiredKernel.Find(shader, "ClearApicVelocities");
            ClearPressureGrid = RequiredKernel.Find(shader, "ClearPressureGrid");
            P2G = RequiredKernel.Find(shader, "P2G");
            NormalizeVel = RequiredKernel.Find(shader, "NormalizeVel");
            Divergence = RequiredKernel.Find(shader, "Divergence");
            ProjectFaces = RequiredKernel.Find(shader, "ProjectFaces");
            G2P = RequiredKernel.Find(shader, "G2P");
            PrepareSurfaceDensity = RequiredKernel.Find(shader, "PrepareSurfaceDensity");
            ResetScreenParticles = RequiredKernel.Find(shader, "ResetScreenParticles");
            ClassifyScreenParticles = RequiredKernel.Find(shader, "ClassifyScreenParticles");
            FinishScreenParticles = RequiredKernel.Find(shader, "FinishScreenParticles");
            ClearGridWork = RequiredKernel.Find(shader, "ClearGridWork");
            CompactGridTiles = RequiredKernel.Find(shader, "CompactGridTiles");
            FinishGridWork = RequiredKernel.Find(shader, "FinishGridWork");
            Condense = RequiredKernel.Find(shader, "Condense");

            BuildActiveList = RequiredKernel.Find(shader, "BuildActiveList");
            SetupDispatchArgs = RequiredKernel.Find(shader, "SetupDispatchArgs");
        }
    }
}
