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
        [SerializeField] private string lockerTitle = "Technical Supply Locker";
        [SerializeField] private string lootFoundDescription = "Found: Backup Power Cell & Sterile Bandages.";
        [SerializeField] private bool isSearched = false;

        public bool IsSearched => isSearched;

        private string GetLocalizedLockerTitle()
        {
            if (string.IsNullOrEmpty(lockerTitle) ||
                lockerTitle == "Tủ Vật Tư Kỹ Thuật" ||
                lockerTitle == "Technical Supply Locker")
            {
                return TheLastSignal.Core.GameLocalization.Text("Tủ Vật Tư Kỹ Thuật", "Technical Supply Locker");
            }
            if (lockerTitle == "Tủ Vật Tư Kỹ Thuật A")
            {
                return TheLastSignal.Core.GameLocalization.Text("Tủ Vật Tư Kỹ Thuật A", "Technical Supply Locker A");
            }
            if (lockerTitle == "Tủ Cứu Thương B")
            {
                return TheLastSignal.Core.GameLocalization.Text("Tủ Cứu Thương B", "Medical Locker B");
            }
            return lockerTitle;
        }

        private void Awake()
        {
            UpdatePrompt();
        }

        public override string GetInteractionPrompt()
        {
            string title = GetLocalizedLockerTitle();
            if (!isSearched)
            {
                return TheLastSignal.Core.GameLocalization.Text($"[E] Lục Soát {title}", $"[E] Search {title}");
            }
            return TheLastSignal.Core.GameLocalization.Text($"[E] {title} (Đã Lục Soát - Trống)", $"[E] {title} (Searched - Empty)");
        }

        protected override void ProcessInteraction(PlayerController player)
        {
            string title = GetLocalizedLockerTitle();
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
                        ? TheLastSignal.Core.GameLocalization.Text(
                            "Tủ vật tư Node B: Dùng Băng Gạc Vô Trùng (+20 HP)",
                            "Node B Supply Locker: Used Sterile Bandage (+20 HP)")
                        : TheLastSignal.Core.GameLocalization.Text(
                            $"Tìm thấy vật tư dự phòng tại {title}",
                            $"Found emergency supplies in {title}"),
                    new Color(0.28f, 0.92f, 0.62f, 1f));
                Debug.Log($"<color=green>[Locker]</color> {player.name} opened {title}: {lootFoundDescription}");
            }
            else
            {
                HUDManager.ShowToast(
                    TheLastSignal.Core.GameLocalization.Text($"{title} đã trống.", $"{title} is empty."),
                    new Color(0.65f, 0.72f, 0.80f, 1f),
                    2.0f);
                Debug.Log($"[Locker] {title} was already searched; no useful items left.");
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
