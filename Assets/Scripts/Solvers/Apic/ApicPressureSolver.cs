using System;
using UnityEngine;
namespace FluidSimulation
{
    // 流体側の橋渡しとして、無次元化したポアソン方程式のステンシル A ≒ -dx^2 ∇² を組み立てる
    // b = -dx^2 div(u*) / dt （既存のSWEのtheta係数は維持）、xは圧力
    internal sealed class ApicPressureSolver : IDisposable
    {
        private readonly SimulationState state;
        private readonly GpuStencilMatrix matrix;
        private readonly GpuLinearSolver solver;
        private bool disposed;
        public ApicPressureSolver(SimulationState state, ComputeShader matrixShader,
            ComputeShader vectorShader, ComputeShader dotShader)
        {
            this.state = state;
            try
            {
                matrix = new GpuStencilMatrix(new Vector3Int(state.apicGridRes.x, state.apicGridRes.z, state.apicGridRes.y), matrixShader, state.apicWork);
                solver = new GpuLinearSolver(matrix.Size, vectorShader, dotShader, state.apicWork);
                state.pressureResidual = solver.Residual;
            }
            catch { Dispose(); throw; }
        }
        // 活動一覧を更新する前に、前回の行列と残差を消す
        public void ClearGrid()
        {
            matrix.Clear();
            solver.ClearResidual();
        }

        public void Solve()
        {
            var shader = state.apicCS;
            var settings = state.settings.Pressure;
            int classify = state.apicKernels.ClassifyPressureCells, build = state.apicKernels.BuildPressureMatrix;
            using (state.gpuTimings.Measure(SimulationGpuTimings.Stage.ApicPressureBuild))
            {
                shader.SetTexture(classify, "_ApicCellMassRead", state.textures.cellMass);
                shader.SetTexture(classify, "TerrainHeightMap", state.terrainHeightMap);
                shader.SetTexture(classify, "_PressureCellType", state.textures.pressureCellType);
                state.apicWork.Dispatch(shader, classify);
                shader.SetTexture(build, "_PressureCellTypeRead", state.textures.pressureCellType);
                shader.SetTexture(build, "_PressureCoefficients", matrix.Coefficients);
                shader.SetTexture(build, "_ApicDivergence", state.textures.divergence);
                shader.SetFloat("_PressureDiagonalShift", settings.DiagonalShift);
                state.apicWork.Dispatch(shader, build);
            }

            using (state.gpuTimings.Measure(SimulationGpuTimings.Stage.ApicPressureIterate))
            {
                solver.Solve(matrix, state.textures.pressure, state.textures.divergence, settings.Iterations,
                    settings.Method, settings.RelativeTolerance, settings.AbsoluteTolerance, settings.JacobiRelaxation);
            }

            using (state.gpuTimings.Measure(SimulationGpuTimings.Stage.ApicPressureProject))
            {
                int project = state.apicKernels.ProjectFaces;
                shader.SetTexture(project, "_ApicXVelocity", state.textures.xVelocity);
                shader.SetTexture(project, "_ApicYVelocity", state.textures.yVelocity);
                shader.SetTexture(project, "_ApicZVelocity", state.textures.zVelocity);
                shader.SetTexture(project, "_PressureCellTypeRead", state.textures.pressureCellType);
                shader.SetTexture(project, "_ApicPressureRead", state.textures.pressure);
                state.apicWork.Dispatch(shader, project);
            }
        }
        public void Dispose()
        {
            if (disposed) return; disposed = true;
            state.pressureResidual = null;
            solver?.Dispose(); matrix?.Dispose();
        }
    }
}
