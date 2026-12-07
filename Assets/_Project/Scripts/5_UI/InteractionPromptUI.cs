using UnityEngine;
using TMPro;
using TheLastSignal.Core;
using TheLastSignal.Entities.Drone;
using TheLastSignal.Entities.Player;

namespace TheLastSignal.UI
{
    /// <summary>
    /// Displays the interaction prompt for the local player's currently targeted interactable object.
    /// Designed to be decoupled from game logic, per ARCHITECTURE_RULES.md Rule 2.
    /// </summary>
    public class InteractionPromptUI : MonoBehaviour
    {
        [Header("UI References")]
        [SerializeField] private TextMeshProUGUI promptText;
        [SerializeField] private GameObject promptContainer;

        [Header("Player Reference")]
        [Tooltip("Optional: If empty, will find PlayerController in scene (single-player prototype).")]
        [SerializeField] private PlayerController localPlayer;

        private float nextPlayerSearchTime;
        private Collider2D cachedHitCollider;
        private TheLastSignal.Entities.Environment.TaskLocation cachedTaskLoc;
        private TheLastSignal.Core.Interaction.IInteractable[] cachedInteractables;
        private TheLastSignal.Entities.Environment.ReactorCoreConsole cachedReactor;
        private string lastDisplayedPrompt;

        private void Start()
        {
            if (localPlayer == null)
            {
                localPlayer = PlayerController.Local ?? FindAnyObjectByType<PlayerController>();
            }

            if (promptText != null)
            {
                TMP_FontAsset sharedFont = HUDManager.GetSharedVietnameseFont();
                if (sharedFont != null)
                {
                    promptText.font = sharedFont;
                }
                promptText.textWrappingMode = TMPro.TextWrappingModes.NoWrap;
                promptText.enableAutoSizing = true;
                promptText.fontSizeMin = 11f;
                promptText.fontSizeMax = 15f;
                promptText.raycastTarget = false;
            }
            VietnameseUiFontUtility.EnsureValidFonts(gameObject);

            if (promptContainer != null)
            {
                if (promptContainer.TryGetComponent(out RectTransform promptRt))
                {
                    promptRt.sizeDelta = new Vector2(Mathf.Max(580f, promptRt.sizeDelta.x), Mathf.Max(46f, promptRt.sizeDelta.y));
                }
                if (promptContainer.TryGetComponent(out UnityEngine.UI.Image bgImg))
                {
                    bgImg.raycastTarget = false;
                }
                promptContainer.SetActive(false);
            }
        }

        private void Update()
        {
            if (PlayerController.Local != null && localPlayer != PlayerController.Local)
            {
                localPlayer = PlayerController.Local;
            }
            else if (localPlayer == null && Time.unscaledTime >= nextPlayerSearchTime)
            {
                nextPlayerSearchTime = Time.unscaledTime + 0.5f;
                localPlayer = FindAnyObjectByType<PlayerController>();
            }

            if (promptText == null) return;

            bool blockedByOverlay =
                localPlayer == null ||
                RoomLobbyUI.IsLobbyVisible ||
                PauseMenuUI.IsPaused ||
                HUDManager.IsEndMatchVisible ||
                HUDManager.IsAnyGameplayModalOpen ||
                SurvivorChatUI.IsTyping ||
                DroneController.IsLocalOperatorFlying ||
                (PlayerHealth.Local != null && !PlayerHealth.Local.IsAlive) ||
                !localPlayer.ControlEnabled ||
                localPlayer.IsMovementLocked ||
                (GameManager.Instance != null && !GameManager.Instance.IsPlaying);

            if (blockedByOverlay)
            {
                if (promptContainer != null && promptContainer.activeSelf)
                {
                    promptContainer.SetActive(false);
                }
                return;
            }

            var hit = localPlayer.CurrentInteractable;
            if (hit != null)
            {
                if (hit != cachedHitCollider)
                {
                    cachedHitCollider = hit;
                    cachedTaskLoc = hit.GetComponent<TheLastSignal.Entities.Environment.TaskLocation>()
                        ?? hit.GetComponentInParent<TheLastSignal.Entities.Environment.TaskLocation>();
                    cachedInteractables = cachedTaskLoc == null
                        ? hit.GetComponentsInParent<TheLastSignal.Core.Interaction.IInteractable>()
                        : null;
                    cachedReactor = cachedTaskLoc == null
                        ? (hit.GetComponentInParent<TheLastSignal.Entities.Environment.ReactorCoreConsole>()
                           ?? hit.GetComponentInParent<TheLastSignal.Entities.Environment.ReactorCoreInteractionProxy>()?.TargetReactor)
                        : null;
                }

                string prompt = null;

                if (cachedTaskLoc != null && cachedTaskLoc.CanInteract(localPlayer))
                {
                    prompt = cachedTaskLoc.InteractionPrompt;
                }
                else
                {
                    if (cachedInteractables != null)
                    {
                        for (int i = 0; i < cachedInteractables.Length; i++)
                        {
                            if (cachedInteractables[i] != null && cachedInteractables[i].CanInteract(localPlayer))
                            {
                                prompt = cachedInteractables[i].InteractionPrompt;
                                break;
                            }
                        }
                    }

                    if (string.IsNullOrEmpty(prompt) && !localPlayer.IsMonster && GameManager.Instance != null && GameManager.Instance.CurrentState == GameSessionState.Gameplay)
                    {
                        if (cachedReactor != null && !cachedReactor.IsActivated && GameManager.Instance.RepairedMachinesCount < GameManager.Instance.RequiredRepairs)
                        {
                            prompt = TheLastSignal.Core.GameLocalization.IsEnglish
                                ? $"Reactor Core Locked ({GameManager.Instance.RepairedMachinesCount}/{GameManager.Instance.RequiredRepairs} stations repaired)"
                                : $"Lò Phản Ứng Đang Khóa (Đã sửa {GameManager.Instance.RepairedMachinesCount}/{GameManager.Instance.RequiredRepairs} trạm)";
                        }
                    }
                }

                if (!string.IsNullOrEmpty(prompt))
                {
                    if (promptContainer != null && !promptContainer.activeSelf)
                    {
                        promptContainer.SetActive(true);
                    }

                    if (!string.Equals(lastDisplayedPrompt, prompt, System.StringComparison.Ordinal))
                    {
                        lastDisplayedPrompt = prompt;
                        promptText.text = prompt;
                    }
                }
                else
                {
                    if (promptContainer != null && promptContainer.activeSelf)
                    {
                        promptContainer.SetActive(false);
                    }
                }
            }
            else
            {
                cachedHitCollider = null;
                cachedTaskLoc = null;
                cachedInteractables = null;
                cachedReactor = null;
                if (promptContainer != null && promptContainer.activeSelf)
                {
                    promptContainer.SetActive(false);
                }
            }
        }
    }
}
