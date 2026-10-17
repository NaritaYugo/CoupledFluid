using System;
using UnityEngine;
namespace FluidSimulation
{
    // Fluid adapter: constructs the dimensionless Poisson stencil A ~= -dx^2 Laplacian.
    // b = -dx^2 div(u*) / dt (existing SWE theta factor retained), x = pressure.
    internal sealed class ApicPressureSolver : IDisposable
    {
        private readonly SimulationState state;
        private readonly GpuStencilMatrix matrix;
        private readonly GpuLinearSolver solver;
        private readonly ComputeBuffer cellTypes;
        private bool disposed;
        public ApicPressureSolver(SimulationState state)
        {
            this.state = state;
            try
            {
                matrix = new GpuStencilMatrix(new Vector3Int(state.apicGridRes.x, state.apicGridRes.z, state.apicGridRes.y));
                solver = new GpuLinearSolver(matrix.Count);
                cellTypes = new ComputeBuffer(matrix.Count, 4);
                state.pressureResidual = solver.Residual;
            }
            catch { Dispose(); throw; }
        }
        public void Solve(Vector3Int groups)
        {
            var shader = state.apicCS;
            int classify = state.apicKernels.ClassifyPressureCells, build = state.apicKernels.BuildPressureMatrix;
            shader.SetBuffer(classify, "_ApicMassInt", state.buffers.apicGridMass);
            shader.SetTexture(classify, "TerrainHeightMap", state.terrainHeightMap);
            shader.SetBuffer(classify, "_PressureCellType", cellTypes);
            shader.Dispatch(classify, groups.x, groups.y, groups.z);
            shader.SetBuffer(build, "_PressureCellType", cellTypes);
            shader.SetBuffer(build, "_PressureCoefficients", matrix.Coefficients);
            shader.SetBuffer(build, "_ApicDivergence", state.buffers.apicDivergence);
            var settings = state.settings.Pressure;
            shader.SetFloat("_PressureDiagonalShift", settings.DiagonalShift);
            shader.Dispatch(build, groups.x, groups.y, groups.z);
            solver.Solve(matrix, state.buffers.apicPressureWrite, state.buffers.apicDivergence, settings.Iterations,
                settings.Method, settings.RelativeTolerance, settings.AbsoluteTolerance, settings.JacobiRelaxation);

            int project = state.apicKernels.ProjectFaces;
            shader.SetTexture(project, "_ApicXVelocity", state.textures.xVelocity);
            shader.SetTexture(project, "_ApicYVelocity", state.textures.yVelocity);
            shader.SetTexture(project, "_ApicZVelocity", state.textures.zVelocity);
            shader.SetBuffer(project, "_PressureCellType", cellTypes);
            shader.SetBuffer(project, "_ApicPressure_W", state.buffers.apicPressureWrite);
            shader.Dispatch(project, (state.apicGridRes.x + 8) / 8,
                (state.apicGridRes.z + 8) / 8, (state.apicGridRes.y + 8) / 8);
        }
        public void Dispose()
        {
            if (disposed) return; disposed = true;
            state.pressureResidual = null;
            cellTypes?.Release(); solver?.Dispose(); matrix?.Dispose();
        }
    }
}
