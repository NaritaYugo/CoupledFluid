using System;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
namespace FluidSimulation
{
    public enum LinearSolverMethod { Pcg = 0, Jacobi = 1 }

    /// <summary>再利用できる3DのGPU作業領域。Solveはxを直接更新し、A・x・bは呼び出し側から借りる。</summary>
    public sealed class GpuLinearSolver : IDisposable
    {
        public RenderTexture Residual => r; // 借用。どちらの解法でも真の残差 b-Ax を保持する。
        private readonly int count, groups;
        private readonly Vector3Int size;
        private readonly GpuGridWork work;
        private readonly int clearResidual;
        private readonly ComputeShader vectors, dot;
        private readonly RenderTexture r, z, p, q, diagonal;
        private readonly ComputeBuffer scalars, partialA, partialB;
        private readonly int initialResidual, initializePcg, begin, alpha, updatePcgState, beta, updateP, jacobi;
        private readonly int dotPartials, reducePartials, finishReduction;
        private bool disposed;
        public GpuLinearSolver(Vector3Int size, ComputeShader vectorShader, ComputeShader dotShader)
            : this(size, vectorShader, dotShader, null) { }
        internal GpuLinearSolver(Vector3Int size, ComputeShader vectorShader, ComputeShader dotShader, GpuGridWork work)
        {
            if (vectorShader == null) throw new ArgumentNullException(nameof(vectorShader));
            if (dotShader == null) throw new ArgumentNullException(nameof(dotShader));
            int count = checked(size.x * size.y * size.z);
            if (count < 1 || count > 256 * 65535) throw new ArgumentOutOfRangeException(nameof(count));
            if (work != null && work.Size != size) throw new ArgumentException("Grid work size mismatch.", nameof(work));
            this.work = work;
            this.size = size; this.count = count; groups = work != null ? work.MaxVectorGroups : (count + 255) / 256;
            try
            {
                vectors = UnityEngine.Object.Instantiate(vectorShader);
                dot = UnityEngine.Object.Instantiate(dotShader);
                initialResidual = RequiredKernel.Find(vectors, "InitialResidual"); initializePcg = RequiredKernel.Find(vectors, "InitializePcg");
                begin = RequiredKernel.Find(vectors, "BeginPcg");
                alpha = RequiredKernel.Find(vectors, "ComputeAlpha"); updatePcgState = RequiredKernel.Find(vectors, "UpdatePcgState");
                beta = RequiredKernel.Find(vectors, "ComputeBeta"); updateP = RequiredKernel.Find(vectors, "UpdateDirection");
                jacobi = RequiredKernel.Find(vectors, "JacobiStep");
                clearResidual = RequiredKernel.Find(vectors, "ClearResidual");
                dotPartials = RequiredKernel.Find(dot, "DotPartials"); reducePartials = RequiredKernel.Find(dot, "ReducePartials");
                finishReduction = RequiredKernel.Find(dot, "FinishReduction");
                r = Vector("PCG residual"); z = Vector("PCG preconditioned");
                p = Vector("PCG direction"); q = Vector("PCG matrix product");
                diagonal = Vector("PCG diagonal"); scalars = new ComputeBuffer(5, 4);
                partialA = new ComputeBuffer(groups, 8); partialB = new ComputeBuffer(groups, 8);
                vectors.SetInt("_Count", count);
                vectors.SetInts("_Size", size.x, size.y, size.z);
                dot.SetInts("_Size", size.x, size.y, size.z);
                Bind(initialResidual, "_Ax", q); Bind(initialResidual, "_R", r);
                Bind(initializePcg, "_Ax", q); Bind(initializePcg, "_R", r); Bind(initializePcg, "_P", p);
                Bind(initializePcg, "_Diagonal", diagonal); Bind(initializePcg, "_Z", z);
                BindScalar(initializePcg, "_PartialOutput", partialA);
                Bind(updatePcgState, "_R", r); Bind(updatePcgState, "_PRead", p); Bind(updatePcgState, "_QRead", q);
                Bind(updatePcgState, "_Diagonal", diagonal); Bind(updatePcgState, "_Z", z);
                BindScalar(updatePcgState, "_Scalars", scalars); BindScalar(updatePcgState, "_PartialOutput", partialA);
                Bind(updateP, "_ZRead", z); Bind(updateP, "_P", p); BindScalar(updateP, "_Scalars", scalars);
                Bind(jacobi, "_Ax", q); Bind(jacobi, "_Diagonal", diagonal);
                foreach (int k in new[] { begin, alpha, beta }) BindScalar(k, "_Scalars", scalars);
                dot.SetTexture(dotPartials, "_A", p); dot.SetTexture(dotPartials, "_B", q);
                dot.SetBuffer(dotPartials, "_PartialOutput", partialA);
                Bind(clearResidual, "_R", r);
                vectors.DisableKeyword("GRID_WORK_ACTIVE"); dot.DisableKeyword("GRID_WORK_ACTIVE");
                if (work != null)
                {
                    vectors.Dispatch(clearResidual, (count + 255) / 256, 1, 1);
                    foreach (int k in new[] { initialResidual, initializePcg, updatePcgState, updateP, jacobi, clearResidual })
                        work.Bind(vectors, k);
                    work.Bind(dot, dotPartials);
                    work.Bind(dot, reducePartials, false);
                    work.Bind(dot, finishReduction, false);
                }
            }
            catch { Dispose(); throw; }
        }
        private RenderTexture Vector(string name) => GpuTextureFactory.Create(size, GraphicsFormat.R32_SFloat, name);
        private void Bind(int kernel, string name, RenderTexture texture) => vectors.SetTexture(kernel, name, texture);
        private void BindScalar(int kernel, string name, ComputeBuffer buffer) => vectors.SetBuffer(kernel, name, buffer);
        public void Solve(IGpuLinearOperator a, RenderTexture x, RenderTexture b, int iterations,
            LinearSolverMethod method = LinearSolverMethod.Pcg, float relativeTolerance = 1e-5f, float absoluteTolerance = 1e-7f, float relaxation = 1f)
        {
            if (disposed) throw new ObjectDisposedException(nameof(GpuLinearSolver));
            if (a == null || a.Size != size || !Matches(x) || !Matches(b) || ReferenceEquals(x, b))
                throw new ArgumentException("A/x/b volume sizes must match; x and b cannot alias.");
            if (iterations < 0 || !float.IsFinite(relativeTolerance) || relativeTolerance < 0 || !float.IsFinite(absoluteTolerance) ||
                absoluteTolerance < 0 || !float.IsFinite(relaxation) || relaxation <= 0 || relaxation > 1 ||
                (method != LinearSolverMethod.Pcg && method != LinearSolverMethod.Jacobi)) throw new ArgumentOutOfRangeException(nameof(iterations));
            a.ExtractDiagonal(diagonal);
            Bind(initialResidual, "_B", b);
            vectors.SetFloat("_RelativeTolerance", relativeTolerance); vectors.SetFloat("_AbsoluteTolerance", absoluteTolerance);
            vectors.SetFloat("_Relaxation", relaxation);
            if (method == LinearSolverMethod.Pcg)
            {
                Bind(initializePcg, "_B", b); Bind(updatePcgState, "_X", x);
                a.Multiply(x, q);
                Dispatch(initializePcg);        // r = b - Ax、z = r / diag(A)、p = z と内積の部分和
                Scalar(begin, ReduceDot());    // 初期内積: rho = dot(r,z)
                for (int k = 0; k < iterations; k++)
                {
                    a.Multiply(p, q);           // q = Ap
                    Scalar(alpha, DotDirectionAndProduct()); // ステップ幅: alpha = rho / dot(p,q)
                    Dispatch(updatePcgState);  // x += alpha*p、r -= alpha*q、z = r / diag(A) と内積の部分和
                    Scalar(beta, ReduceDot()); // 方向の係数: beta = rhoNew/rho; rho = rhoNew
                    Dispatch(updateP);          // 探索方向の更新: p = z + beta*p
                }
            }
            else
            {
                Bind(jacobi, "_X", x); Bind(jacobi, "_B", b);
                for (int k = 0; k < iterations; k++) { a.Multiply(x, q); Dispatch(jacobi); } // Jacobi更新: x += omega*(b-Ax)/diag(A)
            }
            a.Multiply(x, q); Dispatch(initialResidual); // 解法間で比較できる真の残差を計算する。
        }
        private bool Matches(RenderTexture texture) => texture != null && texture.dimension == TextureDimension.Tex3D &&
            texture.width == size.x && texture.height == size.y && texture.volumeDepth == size.z;
        internal void ClearResidual() => Dispatch(clearResidual);
        private void Dispatch(int kernel)
        {
            if (work != null) work.Dispatch(vectors, kernel, true);
            else vectors.Dispatch(kernel, groups, 1, 1);
        }
        private void Scalar(int kernel, ComputeBuffer result)
        {
            BindScalar(kernel, "_Dot", result); vectors.Dispatch(kernel, 1, 1, 1);
        }
        private ComputeBuffer DotDirectionAndProduct()
        {
            dot.SetInt("_Count", count);
            if (work != null) work.Dispatch(dot, dotPartials, true);
            else dot.Dispatch(dotPartials, groups, 1, 1);
            return ReduceDot();
        }
        private ComputeBuffer ReduceDot()
        {
            int remaining = groups, level = 0;
            ComputeBuffer input = partialA, output = partialB;
            // 大きい配列は従来どおり並列に集約し、最後の4096個以下は1グループで完結させる。
            // 256スレッドが最大16個ずつ読み、少量の部分和のための追加Dispatchを省く。
            while (remaining > 4096)
            {
                dot.SetInt("_Count", remaining); dot.SetInt("_GridReductionLevel", level++); dot.SetBuffer(reducePartials, "_PartialInput", input);
                dot.SetBuffer(reducePartials, "_PartialOutput", output);
                remaining = (remaining + 255) / 256; dot.Dispatch(reducePartials, remaining, 1, 1);
                (input, output) = (output, input);
            }
            // 活動領域が空でも、部分和0を明示して前フレームの値を残さない。
            if (remaining > 1 || work != null)
            {
                dot.SetInt("_Count", remaining); dot.SetInt("_GridReductionLevel", level);
                dot.SetBuffer(finishReduction, "_PartialInput", input); dot.SetBuffer(finishReduction, "_PartialOutput", output);
                dot.Dispatch(finishReduction, 1, 1, 1);
                input = output;
            }
            return input;
        }
        public void Dispose()
        {
            if (disposed) return; disposed = true;
            Release(r); Release(z); Release(p); Release(q); Release(diagonal);
            scalars?.Release(); partialA?.Release(); partialB?.Release();
            UnityEngine.Object.Destroy(vectors); UnityEngine.Object.Destroy(dot);
        }
        private static void Release(RenderTexture texture)
        {
            if (texture == null) return;
            texture.Release(); UnityEngine.Object.Destroy(texture);
        }
    }
}
