using UnityEngine;
using UnityEngine.Rendering.Universal;

namespace TheLastSignal.Entities.Environment.VisualPass
{
    public class VP_ConsoleProximityPulse : MonoBehaviour
    {
        [SerializeField] private Light2D targetLight;
        [SerializeField] private float proximityRange = 2.8f;
        [SerializeField] private float baseIntensity = 1.25f;

        private Transform _playerTransform;

        private void Start()
        {
            if (TheLastSignal.Core.Bootstrap.GameBootstrap.CurrentMode == TheLastSignal.Core.Bootstrap.LaunchMode.DedicatedServer)
            {
                enabled = false;
                return;
            }
            if (targetLight == null)
            {
                targetLight = GetComponent<Light2D>();
            }
            FindPlayer();
        }

        private void FindPlayer()
        {
            var local = TheLastSignal.Entities.Player.PlayerController.Local;
            if (local != null)
            {
                _playerTransform = local.transform;
            }
        }

        private void Update()
        {
            if (targetLight == null) return;
            if (!TheLastSignal.Juice.SceneLight2DCuller.IsNearMainCamera(transform.position, 8f))
            {
                if (targetLight.enabled) targetLight.enabled = false;
                return;
            }
            if (!targetLight.enabled) targetLight.enabled = true;

            if (_playerTransform == null)
            {
                FindPlayer();
            }

            float dist = (_playerTransform != null) ? Vector2.Distance(transform.position, _playerTransform.position) : 999f;
            bool isNear = dist <= proximityRange;

            float pulseSpeed = isNear ? 3.5f : 1.2f;
            float pulseAmount = isNear ? 0.35f : 0.08f;
            float pulse = Mathf.Sin(Time.time * pulseSpeed) * pulseAmount;

            targetLight.intensity = Mathf.Max(0.2f, baseIntensity + pulse);
        }
    }
}
