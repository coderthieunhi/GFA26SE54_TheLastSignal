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
        public event Action OnTimedOut; // WF-01 F-03: ticket EXPIRED (no match in time) - UI offers "search again"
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

            try
            {
                await apiClient.CancelTicketAsync(ticketId);
                // Only now, with the server's confirmation, do we treat the ticket as gone.
                CurrentTicket = null;
                OnCancelled?.Invoke();
                return true;
            }
            catch (RoomApiException ex)
            {
                bool isTerminalClientError = ex.StatusCode >= 400 && ex.StatusCode < 500 && ex.StatusCode != 401 && ex.StatusCode != 429;
                if (isTerminalClientError)
                {
                    // The server explicitly rejected cancel because the ticket is already terminal/gone.
                    Debug.LogWarning($"[MatchmakingManager] Hủy vé bị từ chối (vé đã kết thúc): {ex.Message}");
                    CurrentTicket = null;
                    OnCancelled?.Invoke();
                    return true;
                }

                // Connection error (0), auth (401), rate-limit (429), or server error (5xx): ticket may still be QUEUED.
                Debug.LogWarning($"[MatchmakingManager] Hủy vé chưa xác nhận được (HTTP {ex.StatusCode}), tiếp tục theo dõi: {ex.Message}");
                if (CurrentTicket != null)
                {
                    OnTicketUpdated?.Invoke(CurrentTicket);
                    StartPolling();
                }
                return false;
            }
            catch (Exception ex)
            {
                // We never reached the server (network/timeout): the ticket may still be QUEUED, so we must
                // NOT claim a cancel we can't confirm (that would strand a ghost ticket + risk a surprise
                // match). Resume polling instead - the next poll observes the true state (CANCELLED -> back
                // out, still QUEUED -> stays queued) and self-heals, and the Cancel button stays available.
                Debug.LogWarning($"[MatchmakingManager] Hủy vé không xác nhận được, tiếp tục theo dõi: {ex.Message}");
                if (CurrentTicket != null)
                {
                    OnTicketUpdated?.Invoke(CurrentTicket);
                    StartPolling();
                }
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

                if (fresh.IsExpired)
                {
                    StopPolling();
                    CurrentTicket = null;
                    OnTimedOut?.Invoke();
                    yield break;
                }

                if (fresh.IsCancelled)
                {
                    StopPolling();
                    CurrentTicket = null;
                    OnCancelled?.Invoke();
                    yield break;
                }
            }
        }
    }
}
