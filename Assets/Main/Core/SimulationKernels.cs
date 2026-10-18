using UnityEngine;
namespace FluidSimulation
{
    internal static class RequiredKernel
    {
        public static int Find(ComputeShader shader, string name)
        {
            if (shader == null || !shader.HasKernel(name))
                throw new System.ArgumentException($"Required compute kernel '{name}' is missing.");
            return shader.FindKernel(name);
        }
    }

    internal sealed class ApicKernels
    {
        public readonly int ClassifyPressureCells, BuildPressureMatrix, Advect, ClearApicGrid, ClearApicVelocities, ClearPressureGrid, P2G, NormalizeVel, Divergence, ProjectFaces, G2P, Condense, BuildActiveList, SetupDispatchArgs, SetupMeshDrawArgs;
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
            Condense = RequiredKernel.Find(shader, "Condense");

            BuildActiveList = RequiredKernel.Find(shader, "BuildActiveList");
            SetupDispatchArgs = RequiredKernel.Find(shader, "SetupDispatchArgs");
            SetupMeshDrawArgs = RequiredKernel.Find(shader, "SetupMeshDrawArgs");
        }
    }
    internal sealed class SweKernels
    {
        public readonly int ClearIntermediates, InitSwe, UpdateSwe, Sublimate, ApplyCondensation, InteractSwe, ShiftSweGrid;
        public SweKernels(ComputeShader shader)
        {
            ClearIntermediates = RequiredKernel.Find(shader, "ClearIntermediates");
            InitSwe = RequiredKernel.Find(shader, "InitSwe");
            UpdateSwe = RequiredKernel.Find(shader, "UpdateSwe");
            Sublimate = RequiredKernel.Find(shader, "Sublimate");
            ApplyCondensation = RequiredKernel.Find(shader, "ApplyCondensation");
            InteractSwe = RequiredKernel.Find(shader, "InteractSwe");
            ShiftSweGrid = RequiredKernel.Find(shader, "ShiftSweGrid");
        }
    }
    internal sealed class VoxelizerKernels
    {
        public readonly int ClearVoxelGrid, SplatParticles, BuildSWEColumnHeights, SplatSWE, BlurX, BlurY, BlurZ, MarchingCubes;
        public readonly int SetupSurfaceDispatchArgs, AccumulateSurfaceBounds, FinalizeSurfaceDispatchArgs;
        public VoxelizerKernels(ComputeShader shader)
        {
            ClearVoxelGrid = RequiredKernel.Find(shader, "ClearVoxelGrid");
            SplatParticles = RequiredKernel.Find(shader, "SplatParticles");
            BuildSWEColumnHeights = RequiredKernel.Find(shader, "BuildSWEColumnHeights");
            SplatSWE = RequiredKernel.Find(shader, "SplatSWE");
            BlurX = RequiredKernel.Find(shader, "BlurX");
            BlurY = RequiredKernel.Find(shader, "BlurY");
            BlurZ = RequiredKernel.Find(shader, "BlurZ");
            MarchingCubes = RequiredKernel.Find(shader, "MarchingCubes");
            SetupSurfaceDispatchArgs = RequiredKernel.Find(shader, "SetupSurfaceDispatchArgs");
            AccumulateSurfaceBounds = RequiredKernel.Find(shader, "AccumulateSurfaceBounds");
            FinalizeSurfaceDispatchArgs = RequiredKernel.Find(shader, "FinalizeSurfaceDispatchArgs");
        }
    }
}
