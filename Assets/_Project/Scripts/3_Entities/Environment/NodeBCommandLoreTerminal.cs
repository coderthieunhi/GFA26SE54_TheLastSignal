using UnityEngine;
using UnityEngine.Rendering.Universal;
using TheLastSignal.Core.Interaction;
using TheLastSignal.Entities.Player;

namespace TheLastSignal.Entities.Environment
{
    /// <summary>
    /// NW Tactical Command lore console at Node B.
    /// Provides station surveillance status and audio-visual incident logs.
    /// </summary>
    [RequireComponent(typeof(Collider2D))]
    public class NodeBCommandLoreTerminal : InteractableBase
    {
        [Header("Lore Logs")]
        [TextArea(2, 5)]
        [SerializeField] private string[] logs = new string[]
        {
            "NHẬT KÝ CA TRỰC #042: Cảnh báo áp suất đường ống làm mát Vent Shaft phía Đông sụt giảm bất thường. Đã phát hiện vết cào xé kim loại tại ngã tư Node B...",
            "CẢNH BÁO KHẨN: Cửa khoang Cargo Hold phía Bắc đã bị cạy phá từ bên trong. Mọi nhân viên sơ tán về phía Airlock ngay lập tức...",
            "TRUYỀN TIN CUỐI: 'Hệ thống radar phát hiện chuyển động trong đường ống kỹ thuật. Đừng lại gần cửa thông gió khi đèn báo chuyển đỏ!'"
        };

        private int currentLogIndex = 0;

        [Header("Visual Feedback")]
        [SerializeField] private Light2D screenGlow;

        private void Awake()
        {
            if (screenGlow == null)
            {
                var glowGo = GameObject.Find("Light_NodeB_Command_CRT_Glow");
                if (glowGo != null) screenGlow = glowGo.GetComponent<Light2D>();
            }

            UpdatePrompt();
        }

        public override string GetInteractionPrompt()
        {
            int total = logs != null ? logs.Length : 0;
            return TheLastSignal.Core.GameLocalization.Text(
                $"[E] Nhật Ký Chỉ Huy Trạm ({currentLogIndex + 1}/{total})",
                $"[E] Station Command Logs ({currentLogIndex + 1}/{total})");
        }

        protected override void ProcessInteraction(PlayerController player)
        {
            if (logs != null && logs.Length > 0)
            {
                string log = logs[currentLogIndex];
                Debug.Log($"<color=yellow>[Terminal Lệnh Node B]</color> (Mục {currentLogIndex + 1}/{logs.Length}):\n\"{log}\"");
                currentLogIndex = (currentLogIndex + 1) % logs.Length;
                UpdatePrompt();

                if (screenGlow != null)
                {
                    screenGlow.intensity = 0.95f;
                }
            }
        }

        protected override void OnInteractionFailed(PlayerController player)
        {
            Debug.LogWarning($"[NodeBCommandLoreTerminal] {player.name} không thể đọc nhật ký lệnh.");
        }

        private void UpdatePrompt()
        {
            int total = logs != null ? logs.Length : 0;
            promptMessage = TheLastSignal.Core.GameLocalization.Text(
                $"[E] Nhật Ký Chỉ Huy Trạm ({currentLogIndex + 1}/{total})",
                $"[E] Station Command Logs ({currentLogIndex + 1}/{total})");
        }
    }
}
