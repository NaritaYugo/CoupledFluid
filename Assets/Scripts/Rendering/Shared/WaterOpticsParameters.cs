using UnityEngine;

namespace FluidSimulation
{
    // 距離や照明に依存しない係数を、マテリアルの設定変更時だけ求める。
    internal sealed class WaterOpticsParameters
    {
        private Color waterColor, absorptionColor;
        private Vector4 settings;
        private bool initialized;
        private Vector3 absorption = Vector3.zero, scattering = Vector3.zero, attenuation = Vector3.zero;
        private Vector3 bottomFactor = Vector3.zero, columnFactor = Vector3.zero;
        private Vector4 deepReflectance;

        public void Invalidate() => initialized = false;

        public void Update(Material material)
        {
            Color nextWater = material.GetColor("_WaterColor");
            Color nextAbsorption = material.GetColor("_AbsorptionColor");
            var nextSettings = new Vector4(material.GetFloat("_Density"),
                material.GetFloat("_SingleScattering"), material.GetFloat("_ScatteringAnisotropy"),
                (float)QualitySettings.activeColorSpace);
            if (initialized && waterColor.Equals(nextWater) && absorptionColor.Equals(nextAbsorption)
                && settings.Equals(nextSettings)) return;

            waterColor = nextWater;
            absorptionColor = nextAbsorption;
            settings = nextSettings;
            initialized = true;

            // ShaderLabのColorと同じ色空間で係数を計算する。SetVectorでは再変換されない。
            bool linear = QualitySettings.activeColorSpace == ColorSpace.Linear;
            Color water = linear ? waterColor.linear : waterColor;
            Color absorb = linear ? absorptionColor.linear : absorptionColor;
            // 位相関数の極限g=±1を避ける。0付近は式を有理化し、近似への切り替えを不要にする。
            float g = Mathf.Clamp(settings.z, -0.9f, 0.9f);
            float root = Mathf.Sqrt(1f + g * g);
            float backFraction = (1f - g) / (root * (1f + g + root));
            bool deepSaturated = true;
            for (int channel = 0; channel < 3; channel++)
            {
                // 負の係数は減衰ではなく増幅になるため、マテリアルから取得する時点で除く。
                absorption[channel] = Mathf.Max(absorb[channel], 0f) * Mathf.Max(settings.x, 0f);
                scattering[channel] = Mathf.Clamp01(water[channel]) * Mathf.Max(settings.y, 0f);
                float backscattering = scattering[channel] * backFraction;
                float k = absorption[channel] + backscattering;
                // 完全に透明なチャンネルだけは0/0になる。k>0なら比は必ず0～1。
                float u = k > 0f ? backscattering / k : 0f;
                attenuation[channel] = k;
                bottomFactor[channel] = 1f + 1.1f * (Mathf.Sqrt(1f + 4.9f * u) - 1f);
                columnFactor[channel] = 1.2f * Mathf.Sqrt(1f + 2f * u);
                deepReflectance[channel] = (0.070f + 0.155f * Mathf.Pow(u, 0.752f)) * u;
                // 太陽が真上の場合でも十分減衰していれば、1-exp(-光学距離)はfloatで1。
                deepSaturated &= k * 100000f * (1f + columnFactor[channel]) >= 80f;
            }
            deepReflectance.w = deepSaturated ? 1f : 0f;
            Apply(material);
        }

        public void Apply(Material material)
        {
            material.SetVector("_WaterAbsorptionCoefficient", absorption);
            material.SetVector("_WaterScatteringCoefficient", scattering);
            material.SetVector("_OceanAttenuation", attenuation);
            material.SetVector("_OceanBottomFactor", bottomFactor);
            material.SetVector("_OceanColumnFactor", columnFactor);
            material.SetVector("_OceanDeepReflectance", deepReflectance);
        }
    }
}
