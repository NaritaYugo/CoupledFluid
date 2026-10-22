using UnityEngine;
namespace FluidSimulation
{
    public interface IOceanWaveField
    {
        bool IsReady { get; }
        Texture GetDisplacement(int cascade);
        float GetDomainSize(int cascade);
    }
}
