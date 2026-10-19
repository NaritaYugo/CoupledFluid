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
}
