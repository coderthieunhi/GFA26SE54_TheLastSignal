using System;
using System.Collections;
using System.Threading.Tasks;
using UnityEngine;

namespace TheLastSignal.Core.Backend
{
    /// <summary>
    /// WF-01 F-03: client-side matchmaking queue session. Same shape as RoomManager's own
    /// create/poll/event pattern - join the queue, poll the ticket until it leaves QUEUED, then either
    /// fire OnMatched(roomCode) (RoomLobbyUI hands off to RoomManager.AttachToMatchedRoomAsync) or
    /// surface the terminal CANCELLED/EXPIRED state via OnError.
    /// </summary>
    public class MatchmakingManager : MonoBehaviour
    {
        public static MatchmakingManager Instance { get; private set; }

        [Header("Polling")]
        [SerializeField] private float pollIntervalSeconds = 1.5f;
        [SerializeField] private int requestTimeoutSeconds = 5;

        public MatchmakingTicketDto CurrentTicket { get; private set; }
        public bool IsQueued => CurrentTicket != null && CurrentTicket.IsQueued;

        public event Action<MatchmakingTicketDto> OnTicketUpdated;
        public event Action<string> OnMatched;
        public event Action OnCancelled;
        public event Action<string> OnError;

        private MatchmakingApiClient apiClient;
        private Coroutine pollCoroutine;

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

        public async Task<bool> JoinQueueAsync(string backendUrl, string displayName)
        {
            if (!AuthSession.IsLoggedIn)
            {
                OnError?.Invoke(GameLocalization.Text("Vui lòng đăng nhập để tìm trận.", "Please sign in to join matchmaking."));
                return false;
            }

            if (string.IsNullOrWhiteSpace(displayName))
            {
                OnError?.Invoke(GameLocalization.Text("Vui lòng nhập tên hiển thị.", "Please enter a display name."));
                return false;
            }

            StopPolling();
            apiClient = new MatchmakingApiClient(backendUrl, requestTimeoutSeconds);

            try
            {
                MatchmakingTicketDto ticket = await apiClient.JoinQueueAsync(displayName.Trim());
                CurrentTicket = ticket;
                OnTicketUpdated?.Invoke(ticket);

                if (ticket.IsMatched)
                {
                    string matchedCode = ticket.roomCode;
                    CurrentTicket = null;
                    Debug.Log($"[MatchmakingManager] Ghép trận ngay lập tức! Phòng: {matchedCode}");
                    OnMatched?.Invoke(matchedCode);
                }
                else
                {
                    StartPolling();
                }
                return true;
            }
            catch (RoomApiException ex)
            {
                Debug.LogWarning($"[MatchmakingManager] Vào hàng chờ thất bại: {ex.Message}");
                OnError?.Invoke(ex.Message);
                return false;
            }
            catch (Exception ex)
            {
                Debug.LogError($"[MatchmakingManager] Lỗi hệ thống khi vào hàng chờ: {ex.Message}");
                OnError?.Invoke(GameLocalization.Text("Không thể bắt đầu tìm trận. Vui lòng thử lại.", "Could not start matchmaking. Please try again."));
                return false;
            }
        }

        public async Task<bool> CancelQueueAsync()
        {
            if (CurrentTicket == null || apiClient == null)
            {
                return true;
            }

            StopPolling();
            string ticketId = CurrentTicket.ticketId;
            CurrentTicket = null;

            try
            {
                await apiClient.CancelTicketAsync(ticketId);
                OnCancelled?.Invoke();
                return true;
            }
            catch (RoomApiException ex)
            {
                Debug.LogWarning($"[MatchmakingManager] Hủy vé thất bại: {ex.Message}");
                OnCancelled?.Invoke();
                return false;
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[MatchmakingManager] Hủy vé gặp lỗi: {ex.Message}");
                OnCancelled?.Invoke();
                return false;
            }
        }

        private void StartPolling()
        {
            StopPolling();
            pollCoroutine = StartCoroutine(PollTicketRoutine());
        }

        private void StopPolling()
        {
            if (pollCoroutine != null)
            {
                StopCoroutine(pollCoroutine);
                pollCoroutine = null;
            }
        }

        private IEnumerator PollTicketRoutine()
        {
            WaitForSeconds wait = new WaitForSeconds(pollIntervalSeconds);
            int consecutiveErrors = 0;

            while (CurrentTicket != null && CurrentTicket.IsQueued)
            {
                yield return wait;

                if (CurrentTicket == null) yield break;

                Task<MatchmakingTicketDto> task = apiClient.GetTicketAsync(CurrentTicket.ticketId);
                while (!task.IsCompleted)
                {
                    yield return null;
                }

                if (task.IsFaulted)
                {
                    consecutiveErrors++;
                    Debug.LogWarning($"[MatchmakingManager] Polling lỗi ({consecutiveErrors} lần liên tiếp): {task.Exception?.GetBaseException().Message}");

                    if (consecutiveErrors >= 4)
                    {
                        StopPolling();
                        CurrentTicket = null;
                        OnError?.Invoke(GameLocalization.Text("Mất kết nối với máy chủ khi đang tìm trận.", "Lost connection to server while matchmaking."));
                        yield break;
                    }
                    continue;
                }

                consecutiveErrors = 0;
                MatchmakingTicketDto fresh = task.Result;
                if (fresh == null) continue;

                CurrentTicket = fresh;
                OnTicketUpdated?.Invoke(fresh);

                if (fresh.IsMatched)
                {
                    string matchedCode = fresh.roomCode;
                    Debug.Log($"[MatchmakingManager] Đã ghép trận! Phòng: {matchedCode}");
                    StopPolling();
                    CurrentTicket = null;
                    OnMatched?.Invoke(matchedCode);
                    yield break;
                }

                if (fresh.IsCancelled || fresh.IsExpired)
                {
                    StopPolling();
                    CurrentTicket = null;
                    OnError?.Invoke(fresh.IsExpired
                        ? GameLocalization.Text("Đã hết thời gian tìm trận. Vui lòng thử lại.", "Matchmaking timed out. Please try again.")
                        : GameLocalization.Text("Đã hủy tìm trận.", "Matchmaking cancelled."));
                    yield break;
                }
            }
        }
    }
}
