using UnityEngine;
using TheLastSignal.Core.Backend;

namespace TheLastSignal.Entities.Player
{
    [CreateAssetMenu(menuName = "TheLastSignal/Configs/Flashlight Config", fileName = "FlashlightConfigSO")]
    public class FlashlightConfigSO : ScriptableObject
    {
        [SerializeField] private float range = 6f;
        [SerializeField] private float coneAngleDegrees = 40f;
        [SerializeField, Range(1f / 15f, 1f / 10f)] private float aimSendIntervalSeconds = 1f / 12f;

        public float Range => range;
        public float ConeAngleDegrees => coneAngleDegrees;
        public float AimSendIntervalSeconds => aimSendIntervalSeconds;

        public void ApplyRuntimeValues(GameBalanceConfig cfg)
        {
            if (cfg == null) return;
            range = Mathf.Max(1f, cfg.flashlightRange);
            coneAngleDegrees = Mathf.Clamp(cfg.flashlightConeAngle, 10f, 160f);
        }
    }
}
