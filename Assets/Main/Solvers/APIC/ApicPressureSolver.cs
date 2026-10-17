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
        private bool disposed;
        public ApicPressureSolver(SimulationState state)
        {
            this.state = state;
            try
            {
                matrix = new GpuStencilMatrix(new Vector3Int(state.apicGridRes.x, state.apicGridRes.z, state.apicGridRes.y));
                solver = new GpuLinearSolver(matrix.Size);
                state.pressureResidual = solver.Residual;
            }
            catch { Dispose(); throw; }
        }
        public void Solve(Vector3Int groups)
        {
            var shader = state.apicCS;
            int classify = state.apicKernels.ClassifyPressureCells, build = state.apicKernels.BuildPressureMatrix;
            shader.SetTexture(classify, "_ApicCellMassRead", state.textures.cellMass);
            shader.SetTexture(classify, "TerrainHeightMap", state.terrainHeightMap);
            shader.SetTexture(classify, "_PressureCellType", state.textures.pressureCellType);
            shader.Dispatch(classify, groups.x, groups.y, groups.z);
            shader.SetTexture(build, "_PressureCellTypeRead", state.textures.pressureCellType);
            shader.SetTexture(build, "_PressureCoefficients", matrix.Coefficients);
            shader.SetTexture(build, "_ApicDivergence", state.textures.divergence);
            var settings = state.settings.Pressure;
            shader.SetFloat("_PressureDiagonalShift", settings.DiagonalShift);
            shader.Dispatch(build, groups.x, groups.y, groups.z);
            solver.Solve(matrix, state.textures.pressure, state.textures.divergence, settings.Iterations,
                settings.Method, settings.RelativeTolerance, settings.AbsoluteTolerance, settings.JacobiRelaxation);

            int project = state.apicKernels.ProjectFaces;
            shader.SetTexture(project, "_ApicXVelocity", state.textures.xVelocity);
            shader.SetTexture(project, "_ApicYVelocity", state.textures.yVelocity);
            shader.SetTexture(project, "_ApicZVelocity", state.textures.zVelocity);
            shader.SetTexture(project, "_PressureCellTypeRead", state.textures.pressureCellType);
            shader.SetTexture(project, "_ApicPressureRead", state.textures.pressure);
            shader.Dispatch(project, (state.apicGridRes.x + 8) / 8,
                (state.apicGridRes.z + 8) / 8, (state.apicGridRes.y + 8) / 8);
        }
        public void Dispose()
        {
            if (disposed) return; disposed = true;
            state.pressureResidual = null;
            solver?.Dispose(); matrix?.Dispose();
        }
    }
}
