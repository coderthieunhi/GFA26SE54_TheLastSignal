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
        [Header("Lore Logs (Vietnamese & English)")]
        [TextArea(2, 5)]
        [SerializeField] private string[] logs = new string[]
        {
            "NHẬT KÝ CA TRỰC #042: Cảnh báo áp suất đường ống làm mát Hành Lang Thông Gió phía Đông sụt giảm bất thường. Đã phát hiện vết cào xé kim loại tại Ngã Tư Node B...",
            "CẢNH BÁO KHẨN: Cửa Kho Hàng phía Bắc đã bị cạy phá từ bên trong. Mọi người sơ tán về Khoang Khí Áp ngay lập tức...",
            "TRUYỀN TIN CUỐI: 'Hệ thống radar phát hiện chuyển động trong ống kỹ thuật. Tránh xa cửa thông gió khi đèn báo chuyển đỏ!'"
        };

        private static readonly string[] logsEn = new string[]
        {
            "SHIFT LOG #042: Abnormal coolant pressure drop detected in East Vent Shaft. Metallic claw marks found at Node B Junction...",
            "EMERGENCY ALERT: North Cargo Hold door has been pried open from the inside. All personnel evacuate to Airlock immediately...",
            "FINAL TRANSMISSION: 'Radar detects movement inside maintenance ducts. Stay away from vents when warning lights turn red!'"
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

        protected override bool CheckCustomConditions(PlayerController player)
        {
            return player != null && !player.IsMonster;
        }

        public void ResetTerminal()
        {
            currentLogIndex = 0;
            UpdatePrompt();
        }

        protected override void ProcessInteraction(PlayerController player)
        {
            if (logs != null && logs.Length > 0)
            {
                string viLog = logs[currentLogIndex];
                string enLog = currentLogIndex < logsEn.Length ? logsEn[currentLogIndex] : viLog;
                string body = TheLastSignal.Core.GameLocalization.Text(viLog, enLog);
                TheLastSignal.UI.HUDManager.ShowToast(
                    TheLastSignal.Core.GameLocalization.Text(
                        $"Nhật ký #{currentLogIndex + 1}/{logs.Length}: {body}",
                        $"Log #{currentLogIndex + 1}/{logs.Length}: {body}"),
                    new Color(1f, 0.85f, 0.35f, 1f),
                    5.0f);
                Debug.Log($"<color=yellow>[Terminal Lệnh Node B]</color> (Mục {currentLogIndex + 1}/{logs.Length}):\n\"{viLog}\"");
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
