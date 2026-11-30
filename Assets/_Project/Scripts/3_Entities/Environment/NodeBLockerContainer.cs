using UnityEngine;
using TheLastSignal.Core.Interaction;
using TheLastSignal.Entities.Player;
using TheLastSignal.UI;

namespace TheLastSignal.Entities.Environment
{
    /// <summary>
    /// Searchable South Storage Locker container at Node B.
    /// Provides emergency scrap, filters, and field supplies on inspection.
    /// </summary>
    [RequireComponent(typeof(Collider2D))]
    public class NodeBLockerContainer : InteractableBase
    {
        [Header("Locker Settings")]
        [SerializeField] private string lockerTitle = "Tủ Vật Tư Kỹ Thuật";
        [SerializeField] private string lootFoundDescription = "Tìm thấy: Pin Năng Lượng Dự Phòng & Băng Gạc Vô Trùng.";
        [SerializeField] private bool isSearched = false;

        public bool IsSearched => isSearched;

        private void Awake()
        {
            UpdatePrompt();
        }

        public override string GetInteractionPrompt()
        {
            return promptMessage;
        }

        protected override void ProcessInteraction(PlayerController player)
        {
            if (!isSearched)
            {
                isSearched = true;
                bool healed = false;
                if (player != null && player.TryGetComponent(out PlayerHealth health) && health.IsAlive && health.CurrentHealth < health.MaxHealth)
                {
                    health.HealFromClient(20f);
                    healed = true;
                }

                HUDManager.ShowToast(
                    healed
                        ? "Tủ vật tư Node B: Dùng Băng Gạc Vô Trùng (+20 HP)"
                        : $"Tìm thấy vật tư dự phòng tại {lockerTitle}",
                    new Color(0.28f, 0.92f, 0.62f, 1f));
                Debug.Log($"<color=green>[Locker]</color> {player.name} mở {lockerTitle}: {lootFoundDescription}");
            }
            else
            {
                HUDManager.ShowToast($"{lockerTitle} đã trống.", new Color(0.65f, 0.72f, 0.80f, 1f), 2.0f);
                Debug.Log($"[Locker] {lockerTitle} đã được lục soát trước đó, không còn vật phẩm hữu dụng.");
            }

            UpdatePrompt();
        }

        public void ResetLocker()
        {
            isSearched = false;
            UpdatePrompt();
        }

        protected override void OnInteractionFailed(PlayerController player)
        {
            Debug.LogWarning($"[NodeBLockerContainer] {player.name} không thể mở {lockerTitle}.");
        }

        public void ConfigureLocker(string title, string lootDesc)
        {
            lockerTitle = title;
            lootFoundDescription = lootDesc;
            UpdatePrompt();
        }

        private void UpdatePrompt()
        {
            if (!isSearched)
            {
                promptMessage = TheLastSignal.Core.GameLocalization.Text($"[E] Lục Soát {lockerTitle}", $"[E] Search {lockerTitle}");
            }
            else
            {
                promptMessage = TheLastSignal.Core.GameLocalization.Text($"[E] {lockerTitle} (Đã Lục Soát - Trống)", $"[E] {lockerTitle} (Searched - Empty)");
            }
        }
    }
}
