using UnityEngine;
namespace FluidSimulation
{
    [CreateAssetMenu(menuName = "REIMU/Simulation Profile", fileName = "OceanSimulationProfile")]
    public sealed class OceanSimulationProfile : ScriptableObject
    {
        [SerializeField] private OceanSimulationSettings settings = new();
        public OceanSimulationSettings CreateSnapshot()
        {
            settings.Validate();
            return settings.Copy();
        }
    }
}
