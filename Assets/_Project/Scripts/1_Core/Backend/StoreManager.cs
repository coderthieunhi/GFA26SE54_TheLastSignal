using System;
using System.Collections;
using System.Collections.Generic;
using System.Threading.Tasks;
using UnityEngine;

namespace TheLastSignal.Core.Backend
{
    /// <summary>
    /// WF-01 F-04: client-side cosmetic skin store session. Same shape as RoomManager/
    /// MatchmakingManager's own fetch/poll/event pattern - load the catalog, start a PayOS checkout
    /// (hands the player off to their system browser via Application.OpenURL, since Unity can't embed
    /// PayOS's hosted page), then poll the resulting transaction until it leaves PENDING.
    /// </summary>
    public class StoreManager : MonoBehaviour
    {
        public static StoreManager Instance { get; private set; }

        [Header("Polling")]
        [SerializeField] private float transactionPollIntervalSeconds = 2f;
        [SerializeField] private float transactionPollTimeoutSeconds = 600f; // 10 min - player completes payment externally
        [SerializeField] private int requestTimeoutSeconds = 10;

        public List<SkinDto> Catalog { get; private set; } = new List<SkinDto>();
        public bool IsAwaitingPayment => pollCoroutine != null;

        public event Action<List<SkinDto>> OnCatalogUpdated;
        public event Action<string> OnCheckoutStarted; // checkoutUrl
        public event Action<string> OnPurchaseCompleted; // skinId
        public event Action<string> OnPurchaseFailed; // reason
        public event Action<string> OnEquipped; // skinId
        public event Action<string> OnError;

        private const string EquippedSkinPrefPrefix = "TLS_EquippedSkin_";
        private static readonly string[] CanonicalSkinRoles = { "Engineer", "DroneOperator", "Logistics", "Shade" };

        private StoreApiClient apiClient;
        private Coroutine pollCoroutine;
        private string backendUrl = RoomManager.DefaultOnlineBackendUrl;

        private void Awake()
        {
            if (Instance != null && Instance != this)
            {
                Destroy(gameObject);
                return;
            }
            Instance = this;
        }

        private void OnDestroy()
        {
            StopPolling();
            if (Instance == this)
            {
                Instance = null;
            }
        }

        private StoreApiClient ResolveApiClient(string url)
        {
            if (!string.IsNullOrWhiteSpace(url))
            {
                string normalized = url.Trim();
                if (!normalized.StartsWith("http://", StringComparison.OrdinalIgnoreCase) &&
                    !normalized.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                {
                    normalized = "http://" + normalized;
                }
                normalized = normalized.TrimEnd('/');
                if (!string.Equals(normalized, backendUrl, StringComparison.OrdinalIgnoreCase))
                {
                    backendUrl = normalized;
                    apiClient = null;
                }
            }
            if (apiClient == null)
            {
                apiClient = new StoreApiClient(backendUrl, requestTimeoutSeconds);
            }
            return apiClient;
        }

        public async Task<bool> RefreshCatalogAsync(string backendUrlOverride = null)
        {
            if (!AuthSession.IsLoggedIn)
            {
                OnError?.Invoke(GameLocalization.Text("Vui lòng đăng nhập để mở cửa hàng.", "Please sign in before opening the store."));
                return false;
            }

            try
            {
                List<SkinDto> catalog = await ResolveApiClient(backendUrlOverride).GetCatalogAsync();
                Catalog = catalog ?? new List<SkinDto>();
                SyncEquippedSkinCache(Catalog);
                OnCatalogUpdated?.Invoke(Catalog);
                return true;
            }
            catch (RoomApiException ex)
            {
                Debug.LogWarning($"[StoreManager] Tải danh sách skin thất bại: {ex.Message}");
                OnError?.Invoke(ex.Message);
                return false;
            }
            catch (Exception ex)
            {
                Debug.LogError($"[StoreManager] Lỗi hệ thống khi tải danh sách skin: {ex.Message}");
                OnError?.Invoke(GameLocalization.Text("Không thể tải danh sách trang phục. Vui lòng thử lại.", "Could not load store catalog. Please try again."));
                return false;
            }
        }

        public async Task<bool> CheckoutAsync(string skinId, string backendUrlOverride = null)
        {
            if (!AuthSession.IsLoggedIn)
            {
                OnError?.Invoke(GameLocalization.Text("Vui lòng đăng nhập để mua trang phục.", "Please sign in before purchasing an outfit."));
                return false;
            }

            try
            {
                // Pass the backend URL through (mirrors RefreshCatalogAsync) so checkout can never fall
                // back to the localhost default if it's ever invoked before a catalog refresh.
                CheckoutResponseDto checkout = await ResolveApiClient(backendUrlOverride).CheckoutAsync(skinId);
                if (checkout == null || string.IsNullOrEmpty(checkout.checkoutUrl))
                {
                    OnError?.Invoke(GameLocalization.Text("Không nhận được liên kết thanh toán từ PayOS.", "Did not receive a PayOS checkout URL."));
                    return false;
                }

                Application.OpenURL(checkout.checkoutUrl);
                OnCheckoutStarted?.Invoke(checkout.checkoutUrl);
                StartPolling(checkout.transactionId, skinId);
                return true;
            }
            catch (RoomApiException ex)
            {
                Debug.LogWarning($"[StoreManager] Tạo đơn thanh toán thất bại: {ex.Message}");
                OnError?.Invoke(ex.Message);
                return false;
            }
            catch (Exception ex)
            {
                Debug.LogError($"[StoreManager] Lỗi hệ thống khi tạo đơn thanh toán: {ex.Message}");
                OnError?.Invoke(GameLocalization.Text("Không thể tạo đơn thanh toán. Vui lòng thử lại.", "Could not create checkout order. Please try again."));
                return false;
            }
        }

        public async Task<bool> EquipAsync(string skinId)
        {
            if (!AuthSession.IsLoggedIn)
            {
                OnError?.Invoke(GameLocalization.Text("Vui lòng đăng nhập để trang bị trang phục.", "Please sign in before equipping an outfit."));
                return false;
            }

            try
            {
                await ResolveApiClient(null).EquipAsync(skinId);
                CacheEquippedFromLocalCatalog(skinId);
                OnEquipped?.Invoke(skinId);
                await RefreshCatalogAsync();
                return true;
            }
            catch (RoomApiException ex)
            {
                Debug.LogWarning($"[StoreManager] Trang bị skin thất bại: {ex.Message}");
                OnError?.Invoke(ex.Message);
                return false;
            }
            catch (Exception ex)
            {
                Debug.LogError($"[StoreManager] Lỗi hệ thống khi trang bị skin: {ex.Message}");
                OnError?.Invoke(GameLocalization.Text("Không thể trang bị trang phục. Vui lòng thử lại.", "Could not equip outfit. Please try again."));
                return false;
            }
        }

        public void CancelAwaitingPayment()
        {
            StopPolling();
        }

        public void ClearCache()
        {
            StopPolling();
            Catalog = new List<SkinDto>();
            SyncEquippedSkinCache(null);
            OnCatalogUpdated?.Invoke(Catalog);
        }

        private void StartPolling(string transactionId, string skinId)
        {
            StopPolling();
            pollCoroutine = StartCoroutine(PollTransactionRoutine(transactionId, skinId));
        }

        private void StopPolling()
        {
            if (pollCoroutine != null)
            {
                StopCoroutine(pollCoroutine);
                pollCoroutine = null;
            }
        }

        private IEnumerator PollTransactionRoutine(string transactionId, string skinId)
        {
            WaitForSeconds wait = new WaitForSeconds(transactionPollIntervalSeconds);
            float elapsed = 0f;
            int consecutiveErrors = 0;

            while (elapsed < transactionPollTimeoutSeconds)
            {
                yield return wait;
                elapsed += transactionPollIntervalSeconds;

                Task<PaymentTransactionDto> task = ResolveApiClient(null).GetTransactionAsync(transactionId);
                while (!task.IsCompleted)
                {
                    yield return null;
                }

                if (task.IsFaulted)
                {
                    consecutiveErrors++;
                    Debug.LogWarning($"[StoreManager] Polling giao dịch lỗi ({consecutiveErrors} lần liên tiếp): {task.Exception?.GetBaseException().Message}");
                    if (consecutiveErrors >= 4)
                    {
                        pollCoroutine = null;
                        OnError?.Invoke(GameLocalization.Text("Mất kết nối với máy chủ khi đang chờ xác nhận thanh toán.", "Lost connection to server while waiting for payment confirmation."));
                        yield break;
                    }
                    continue;
                }

                consecutiveErrors = 0;
                PaymentTransactionDto tx = task.Result;
                if (tx == null) continue;

                if (tx.IsPaid)
                {
                    pollCoroutine = null;
                    CompletePurchaseAsync(skinId);
                    yield break;
                }

                if (tx.IsCancelled || tx.IsFailed)
                {
                    pollCoroutine = null;
                    OnPurchaseFailed?.Invoke(tx.IsCancelled
                        ? GameLocalization.Text("Giao dịch đã bị hủy.", "Transaction was cancelled.")
                        : GameLocalization.Text("Thanh toán thất bại.", "Payment failed."));
                    yield break;
                }
                // Still PENDING - keep polling.
            }

            pollCoroutine = null;
            OnPurchaseFailed?.Invoke(GameLocalization.Text(
                "Hết thời gian chờ xác nhận thanh toán. Vui lòng kiểm tra lại giao dịch sau.",
                "Timed out waiting for payment confirmation. Please check your transaction later."));
        }

        /// <summary>
        /// Called once a purchase settles PAID. Refresh so the skin reads as owned, announce the
        /// completion, then auto-equip it (EquipAsync re-refreshes and fires OnEquipped) - so the player
        /// goes Buy -> pay -> wearing it, with no second click. Fire-and-forget async void mirrors the
        /// existing `_ = RefreshCatalogAsync()` pattern; both awaited calls catch their own errors and
        /// surface them via OnError, so nothing escapes here.
        /// </summary>
        private async void CompletePurchaseAsync(string skinId)
        {
            string purchaseOwnerId = AuthSession.PlayerId;
            await RefreshCatalogAsync();   // skin now reads as owned
            if (this == null || !AuthSession.IsLoggedIn || !string.Equals(purchaseOwnerId, AuthSession.PlayerId, StringComparison.Ordinal))
            {
                return;
            }
            await EquipAsync(skinId);      // auto-equip: fires OnEquipped + re-refreshes catalog
            if (this == null || !AuthSession.IsLoggedIn || !string.Equals(purchaseOwnerId, AuthSession.PlayerId, StringComparison.Ordinal))
            {
                return;
            }
            OnPurchaseCompleted?.Invoke(skinId); // fired last so the "unlocked & equipped" message is the final state
        }

        public static string NormalizeSkinRole(string rawRole)
        {
            if (string.IsNullOrWhiteSpace(rawRole)) return string.Empty;
            string trimmed = rawRole.Trim();
            if (string.Equals(trimmed, "Monster", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(trimmed, "Shade", StringComparison.OrdinalIgnoreCase))
            {
                return "Shade";
            }
            if (string.Equals(trimmed, "LeadEngineer", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(trimmed, "Engineer", StringComparison.OrdinalIgnoreCase))
            {
                return "Engineer";
            }
            if (string.Equals(trimmed, "Mechanic", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(trimmed, "Logistics", StringComparison.OrdinalIgnoreCase))
            {
                return "Logistics";
            }
            if (string.Equals(trimmed, "DroneOperator", StringComparison.OrdinalIgnoreCase))
            {
                return "DroneOperator";
            }
            return trimmed;
        }

        public static string GetEquippedSkinCode(string roleName)
        {
            string canonical = NormalizeSkinRole(roleName);
            if (string.IsNullOrEmpty(canonical)) return string.Empty;

            if (Instance != null && Instance.Catalog != null)
            {
                for (int i = 0; i < Instance.Catalog.Count; i++)
                {
                    SkinDto skin = Instance.Catalog[i];
                    if (skin != null && skin.equipped &&
                        string.Equals(NormalizeSkinRole(skin.characterRole), canonical, StringComparison.OrdinalIgnoreCase))
                    {
                        return skin.code ?? string.Empty;
                    }
                }
            }

            return PlayerPrefs.GetString(EquippedSkinPrefPrefix + canonical, string.Empty);
        }

        private static void SyncEquippedSkinCache(List<SkinDto> catalog)
        {
            for (int r = 0; r < CanonicalSkinRoles.Length; r++)
            {
                PlayerPrefs.DeleteKey(EquippedSkinPrefPrefix + CanonicalSkinRoles[r]);
            }

            if (catalog != null)
            {
                for (int i = 0; i < catalog.Count; i++)
                {
                    SkinDto skin = catalog[i];
                    if (skin != null && skin.equipped && !string.IsNullOrEmpty(skin.code))
                    {
                        string role = NormalizeSkinRole(skin.characterRole);
                        if (!string.IsNullOrEmpty(role))
                        {
                            PlayerPrefs.SetString(EquippedSkinPrefPrefix + role, skin.code);
                        }
                    }
                }
            }

            PlayerPrefs.Save();
        }

        private void CacheEquippedFromLocalCatalog(string skinId)
        {
            if (Catalog == null || string.IsNullOrEmpty(skinId)) return;
            for (int i = 0; i < Catalog.Count; i++)
            {
                SkinDto s = Catalog[i];
                if (s != null && string.Equals(s.skinId, skinId, StringComparison.OrdinalIgnoreCase))
                {
                    string role = NormalizeSkinRole(s.characterRole);
                    if (!string.IsNullOrEmpty(role) && !string.IsNullOrEmpty(s.code))
                    {
                        PlayerPrefs.SetString(EquippedSkinPrefPrefix + role, s.code);
                        PlayerPrefs.Save();
                    }
                    break;
                }
            }
        }
    }
}
