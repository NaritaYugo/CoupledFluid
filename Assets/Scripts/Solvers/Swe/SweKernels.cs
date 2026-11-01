using UnityEngine;

namespace FluidSimulation
{
    internal sealed class SweKernels
    {
        public readonly int ClearIntermediates, InitSwe, UpdateSwe, Sublimate, ApplyCondensation, InteractSwe, ShiftSweGrid;
        public readonly int MeasureSignalSpeed, ReduceSignalSpeed, UpdateFoam, BeginSublimation;
        public SweKernels(ComputeShader shader)
        {
            ClearIntermediates = RequiredKernel.Find(shader, "ClearIntermediates");
            InitSwe = RequiredKernel.Find(shader, "InitSwe");
            UpdateSwe = RequiredKernel.Find(shader, "UpdateSwe");
            UpdateFoam = RequiredKernel.Find(shader, "UpdateSweFoam");
            BeginSublimation = RequiredKernel.Find(shader, "BeginSublimation");
            Sublimate = RequiredKernel.Find(shader, "Sublimate");
            ApplyCondensation = RequiredKernel.Find(shader, "ApplyCondensation");
            InteractSwe = RequiredKernel.Find(shader, "InteractSwe");
            ShiftSweGrid = RequiredKernel.Find(shader, "ShiftSweGrid");
            MeasureSignalSpeed = RequiredKernel.Find(shader, "MeasureSweSignalSpeed");
            ReduceSignalSpeed = RequiredKernel.Find(shader, "ReduceSweSignalSpeed");
        }
    }
}
