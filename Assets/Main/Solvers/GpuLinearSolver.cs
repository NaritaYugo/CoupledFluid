using System;
using UnityEngine;
namespace FluidSimulation
{
    public enum LinearSolverMethod { Pcg = 0, Jacobi = 1 }

    /// <summary>Reusable GPU workspace. Solve updates x in place; A/x/b are borrowed.
    /// No CPU readback or buffer allocation in Solve. Calls on an instance must be sequential.</summary>
    public sealed class GpuLinearSolver : IDisposable
    {
        public ComputeBuffer Residual => r; // borrowed, true b-Ax after either method
        public ComputeBuffer PcgScalars => scalars; // optional asynchronous diagnostics; see PCG.compute
        private readonly int count, groups;
        private readonly ComputeShader vectors, dot;
        private readonly ComputeBuffer r, z, p, q, diagonal, scalars, partialA, partialB;
        private readonly int initialResidual, precondition, copy, begin, alpha, updateXR, beta, updateP, jacobi, dotPartials, reducePartials;
        private bool disposed;
        public GpuLinearSolver(int count)
        {
            if (count < 1 || count > 256 * 65535) throw new ArgumentOutOfRangeException(nameof(count));
            this.count = count; groups = (count + 255) / 256;
            try
            {
                vectors = UnityEngine.Object.Instantiate(Resources.Load<ComputeShader>("LinearSolvers/PCG"));
                dot = UnityEngine.Object.Instantiate(Resources.Load<ComputeShader>("LinearSolvers/DotProduct"));
                initialResidual = RequiredKernel.Find(vectors, "InitialResidual"); precondition = RequiredKernel.Find(vectors, "Precondition");
                copy = RequiredKernel.Find(vectors, "CopyVector"); begin = RequiredKernel.Find(vectors, "BeginPcg");
                alpha = RequiredKernel.Find(vectors, "ComputeAlpha"); updateXR = RequiredKernel.Find(vectors, "UpdateSolutionAndResidual");
                beta = RequiredKernel.Find(vectors, "ComputeBeta"); updateP = RequiredKernel.Find(vectors, "UpdateDirection");
                jacobi = RequiredKernel.Find(vectors, "JacobiStep");
                dotPartials = RequiredKernel.Find(dot, "DotPartials"); reducePartials = RequiredKernel.Find(dot, "ReducePartials");
                r = Vector(); z = Vector(); p = Vector(); q = Vector(); diagonal = Vector(); scalars = new ComputeBuffer(5, 4);
                partialA = new ComputeBuffer(groups, 8); partialB = new ComputeBuffer(groups, 8);
                vectors.SetInt("_Count", count);
                Bind(initialResidual, "_Ax", q); Bind(initialResidual, "_R", r);
                Bind(precondition, "_R", r); Bind(precondition, "_Diagonal", diagonal); Bind(precondition, "_Z", z);
                Bind(copy, "_Input", z); Bind(copy, "_Output", p);
                Bind(updateXR, "_R", r); Bind(updateXR, "_P", p); Bind(updateXR, "_Q", q); Bind(updateXR, "_Scalars", scalars);
                Bind(updateP, "_Z", z); Bind(updateP, "_P", p); Bind(updateP, "_Scalars", scalars);
                Bind(jacobi, "_Ax", q); Bind(jacobi, "_Diagonal", diagonal);
                foreach (int k in new[] { begin, alpha, beta }) Bind(k, "_Scalars", scalars);
            }
            catch { Dispose(); throw; }
        }
        private ComputeBuffer Vector() => new ComputeBuffer(count, 4);
        private void Bind(int kernel, string name, ComputeBuffer buffer) => vectors.SetBuffer(kernel, name, buffer);
        public void Solve(IGpuLinearOperator a, ComputeBuffer x, ComputeBuffer b, int iterations,
            LinearSolverMethod method = LinearSolverMethod.Pcg, float relativeTolerance = 1e-5f, float absoluteTolerance = 1e-7f, float relaxation = 1f)
        {
            if (disposed) throw new ObjectDisposedException(nameof(GpuLinearSolver));
            if (a == null || a.Count != count || x == null || b == null || x.count != count || b.count != count ||
                x.stride != 4 || b.stride != 4 || ReferenceEquals(x, b)) throw new ArgumentException("A/x/b sizes must match; x and b cannot alias.");
            if (iterations < 0 || !float.IsFinite(relativeTolerance) || relativeTolerance < 0 || !float.IsFinite(absoluteTolerance) ||
                absoluteTolerance < 0 || !float.IsFinite(relaxation) || relaxation <= 0 || relaxation > 1 ||
                (method != LinearSolverMethod.Pcg && method != LinearSolverMethod.Jacobi)) throw new ArgumentOutOfRangeException(nameof(iterations));
            a.ExtractDiagonal(diagonal);
            Bind(initialResidual, "_B", b); Bind(updateXR, "_X", x); Bind(jacobi, "_X", x); Bind(jacobi, "_B", b);
            vectors.SetFloat("_RelativeTolerance", relativeTolerance); vectors.SetFloat("_AbsoluteTolerance", absoluteTolerance);
            vectors.SetFloat("_Relaxation", relaxation);
            if (method == LinearSolverMethod.Pcg)
            {
                a.Multiply(x, q);
                Dispatch(initialResidual);      // r = b - Ax
                Dispatch(precondition);         // z = r / diag(A)
                Dispatch(copy);                 // p = z
                Scalar(begin, Dot(r, z));         // rho = dot(r,z)
                for (int k = 0; k < iterations; k++)
                {
                    a.Multiply(p, q);            // q = Ap
                    Scalar(alpha, Dot(p, q));     // alpha = rho / dot(p,q)
                    Dispatch(updateXR);         // x += alpha*p; r -= alpha*q
                    Dispatch(precondition);     // z = r / diag(A)
                    Scalar(beta, Dot(r, z));      // beta = rhoNew/rho; rho = rhoNew
                    Dispatch(updateP);          // p = z + beta*p
                }
            }
            else
            {
                for (int k = 0; k < iterations; k++) { a.Multiply(x, q); Dispatch(jacobi); } // x += omega*(b-Ax)/diag(A)
            }
            a.Multiply(x, q); Dispatch(initialResidual); // true residual for comparable diagnostics
        }
        private void Dispatch(int kernel) => vectors.Dispatch(kernel, groups, 1, 1);
        private void Scalar(int kernel, ComputeBuffer result)
        {
            Bind(kernel, "_Dot", result); vectors.Dispatch(kernel, 1, 1, 1);
        }
        private ComputeBuffer Dot(ComputeBuffer a, ComputeBuffer b)
        {
            dot.SetInt("_Count", count); dot.SetBuffer(dotPartials, "_A", a); dot.SetBuffer(dotPartials, "_B", b);
            dot.SetBuffer(dotPartials, "_PartialOutput", partialA); dot.Dispatch(dotPartials, groups, 1, 1);
            int remaining = groups;
            ComputeBuffer input = partialA, output = partialB;
            while (remaining > 1)
            {
                dot.SetInt("_Count", remaining); dot.SetBuffer(reducePartials, "_PartialInput", input);
                dot.SetBuffer(reducePartials, "_PartialOutput", output);
                remaining = (remaining + 255) / 256; dot.Dispatch(reducePartials, remaining, 1, 1);
                (input, output) = (output, input);
            }
            return input;
        }
        public void Dispose()
        {
            if (disposed) return; disposed = true;
            r?.Release(); z?.Release(); p?.Release(); q?.Release(); diagonal?.Release(); scalars?.Release(); partialA?.Release(); partialB?.Release();
            UnityEngine.Object.Destroy(vectors); UnityEngine.Object.Destroy(dot);
        }
    }
}
