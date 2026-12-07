using UnityEngine;
using TheLastSignal.Core.Interaction;
using TheLastSignal.Entities.Player;
using TheLastSignal.UI;

namespace TheLastSignal.Entities.Environment
{
    /// <summary>
    /// Interactive dropped technician datapad with glowing cracked screen.
    /// Environmental storytelling lore carrier dropped in blood trail.
    /// </summary>
    [RequireComponent(typeof(Collider2D))]
    public class NodeBTechDatapad : InteractableBase
    {
        [Header("Datapad Lore")]
        [TextArea(2, 4)]
        [SerializeField] private string transmission = "GHI CHÚ CHƯA GỬI: '...Nó không phải là hỏng hóc kỹ thuật thông thường. Nó đang săn chúng tôi. Tôi đã ngắt mạch trạm Junction để làm chậm bước chân của nó... Chúa phù hộ chúng ta.'";

        private void Awake()
        {
            promptMessage = "[E] Inspect Dropped Datapad";
        }

        public override string GetInteractionPrompt()
        {
            bool read = promptMessage.Contains("Đã Đọc") || promptMessage.Contains("Read");
            return TheLastSignal.Core.GameLocalization.Text(
                read ? "[E] Datapad Bỏ Rơi (Đã Đọc)" : "[E] Kiểm Tra Datapad Bỏ Rơi",
                read ? "[E] Dropped Datapad (Read)" : "[E] Inspect Dropped Datapad");
        }

        protected override bool CheckCustomConditions(PlayerController player)
        {
            return player != null && !player.IsMonster;
        }

        protected override void ProcessInteraction(PlayerController player)
        {
            HUDManager.ShowToast(
                TheLastSignal.Core.GameLocalization.Text(
                    "Datapad: 'Tôi đã ngắt mạch Node B để làm chậm nó...'",
                    "Datapad: 'I tripped the Node B breaker to slow it down...'"),
                new Color(1.0f, 0.45f, 0.40f, 1f),
                4.2f);
            Debug.Log($"<color=red>[Datapad Kỹ Thuật Viên]</color> {player.name} kiểm tra màn hình vỡ:\n\"{transmission}\"");
            promptMessage = "[E] Dropped Datapad (Read)";
        }

        public void ResetDatapad()
        {
            promptMessage = "[E] Inspect Dropped Datapad";
        }

        protected override void OnInteractionFailed(PlayerController player)
        {
            Debug.LogWarning($"[NodeBTechDatapad] {player.name} không thể với tới datapad.");
        }
    }
}
