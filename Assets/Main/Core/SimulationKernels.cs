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
        public readonly int Advect, ClearApicGrid, P2G, NormalizeVel, Divergence, G2P, Condense, BuildDiag, InitCG, DotProductPrecon, InitRTr, ApplyA, DotProductGeneric, CalculateAlpha, UpdatePR, CalculateBeta, UpdateD, BuildActiveList, SetupDispatchArgs, SetupMeshDrawArgs;
        public ApicKernels(ComputeShader shader)
        {
            Advect = RequiredKernel.Find(shader, "Advect");
            ClearApicGrid = RequiredKernel.Find(shader, "ClearApicGrid");
            P2G = RequiredKernel.Find(shader, "P2G");
            NormalizeVel = RequiredKernel.Find(shader, "NormalizeVel");
            Divergence = RequiredKernel.Find(shader, "Divergence");
            G2P = RequiredKernel.Find(shader, "G2P");
            Condense = RequiredKernel.Find(shader, "Condense");
            BuildDiag = RequiredKernel.Find(shader, "BuildDiag");
            InitCG = RequiredKernel.Find(shader, "InitCG");
            DotProductPrecon = RequiredKernel.Find(shader, "DotProductPrecon");
            InitRTr = RequiredKernel.Find(shader, "InitRTr");
            ApplyA = RequiredKernel.Find(shader, "ApplyA");
            DotProductGeneric = RequiredKernel.Find(shader, "DotProductGeneric");
            CalculateAlpha = RequiredKernel.Find(shader, "CalculateAlpha");
            UpdatePR = RequiredKernel.Find(shader, "UpdatePR");
            CalculateBeta = RequiredKernel.Find(shader, "CalculateBeta");
            UpdateD = RequiredKernel.Find(shader, "UpdateD");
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
        public readonly int ClearVoxelGrid, SplatParticles, SplatSWE, BlurX, BlurY, BlurZ, MarchingCubes;
        public VoxelizerKernels(ComputeShader shader)
        {
            ClearVoxelGrid = RequiredKernel.Find(shader, "ClearVoxelGrid");
            SplatParticles = RequiredKernel.Find(shader, "SplatParticles");
            SplatSWE = RequiredKernel.Find(shader, "SplatSWE");
            BlurX = RequiredKernel.Find(shader, "BlurX");
            BlurY = RequiredKernel.Find(shader, "BlurY");
            BlurZ = RequiredKernel.Find(shader, "BlurZ");
            MarchingCubes = RequiredKernel.Find(shader, "MarchingCubes");
        }
    }
}
