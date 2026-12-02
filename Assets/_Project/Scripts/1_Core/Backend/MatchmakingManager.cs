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
                OnError?.Invoke("Vui lòng đăng nhập trước khi xếp hàng ghép trận.");
                return false;
            }

            if (string.IsNullOrWhiteSpace(displayName))
            {
                OnError?.Invoke("Vui lòng nhập tên người chơi.");
                return false;
            }

            apiClient = new MatchmakingApiClient(backendUrl, requestTimeoutSeconds);

            try
            {
                MatchmakingTicketDto ticket = await apiClient.JoinQueueAsync(displayName.Trim());
                CurrentTicket = ticket;
                OnTicketUpdated?.Invoke(ticket);

                if (ticket.IsMatched)
                {
                    Debug.Log($"[MatchmakingManager] Ghép trận ngay lập tức! Phòng: {ticket.roomCode}");
                    OnMatched?.Invoke(ticket.roomCode);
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
                OnError?.Invoke($"Lỗi bất ngờ: {ex.Message}");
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
                        OnError?.Invoke("Mất kết nối với máy chủ khi đang xếp hàng ghép trận.");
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
                    Debug.Log($"[MatchmakingManager] Đã ghép trận! Phòng: {fresh.roomCode}");
                    StopPolling();
                    OnMatched?.Invoke(fresh.roomCode);
                    yield break;
                }

                if (fresh.IsCancelled || fresh.IsExpired)
                {
                    StopPolling();
                    OnError?.Invoke(fresh.IsExpired ? "Vé xếp hàng đã quá hạn." : "Vé xếp hàng đã bị hủy.");
                    yield break;
                }
            }
        }
    }
}
