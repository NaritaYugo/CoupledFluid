using System;
using UnityEngine;
namespace FluidSimulation
{
    [Serializable]
    public sealed class FftOceanSettings
    {
        public int resolution = 256;
        public int lodCount = 3;
        public float[] domainSizes = new float[] { 20f, 80f, 320f };
        public float windSpeed = 12f;
        public float windDirection = 0f;
        public float fetch = 100000f;
        public float peakEnhancement = 3.3f;
        public float spreadStrength = 2f;
        public float[] lodAmplitudes = new float[] { 0.5f, 1f, 1f };

        public FftOceanSettings Copy() => JsonUtility.FromJson<FftOceanSettings>(JsonUtility.ToJson(this));
        public void Validate()
        {
            if (resolution < 8 || !Mathf.IsPowerOfTwo(resolution) || resolution > SystemInfo.maxTextureSize)
                throw new ArgumentException("FFT resolution must be a supported power of two, at least 8.");
            if (lodCount != 3 || domainSizes == null || domainSizes.Length != lodCount ||
            lodAmplitudes == null || lodAmplitudes.Length != lodCount)
                throw new ArgumentException("The current shader backend requires exactly three FFT cascades.");
            for (int i = 0; i < lodCount; i++)
                if (!(domainSizes[i] > 0) || !float.IsFinite(domainSizes[i]) || !float.IsFinite(lodAmplitudes[i]))
                    throw new ArgumentException("FFT domains must be finite and positive; amplitudes must be finite.");
            if (!(windSpeed > 0) || !(fetch > 0) || !(peakEnhancement > 0) || !float.IsFinite(windDirection) ||
            !float.IsFinite(spreadStrength)) throw new ArgumentException("Invalid spectrum parameters.");
        }
    }
}
