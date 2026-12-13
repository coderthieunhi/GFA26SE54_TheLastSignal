using System;
using System.Collections.Concurrent;
using System.Text;
using UnityEngine;
using UnityEngine.Networking;

namespace TheLastSignal.Core.Backend
{
    /// <summary>
    /// Lightweight UnityWebRequest-based Server-Sent Events (SSE) listener for /api/rooms/{roomCode}/events.
    /// Delivers room_update & room_closed frames immediately onto the Unity main thread and degrades
    /// gracefully to polling if disconnected or blocked by a proxy.
    /// </summary>
    public class RoomSseClient
    {
        private sealed class SseDownloadHandler : DownloadHandlerScript
        {
            private readonly StringBuilder lineBuffer = new StringBuilder();
            private readonly ConcurrentQueue<(string EventName, string Data)> queue;
            private string currentEvent = "message";
            private readonly StringBuilder currentData = new StringBuilder();

            public SseDownloadHandler(ConcurrentQueue<(string EventName, string Data)> queue)
                : base(new byte[4096])
            {
                this.queue = queue;
            }

            protected override bool ReceiveData(byte[] data, int dataLength)
            {
                if (data == null || dataLength <= 0)
                {
                    return true;
                }

                string chunk = Encoding.UTF8.GetString(data, 0, dataLength);
                for (int i = 0; i < chunk.Length; i++)
                {
                    char c = chunk[i];
                    if (c == '\r') continue;
                    if (c == '\n')
                    {
                        ProcessLine(lineBuffer.ToString());
                        lineBuffer.Clear();
                    }
                    else
                    {
                        lineBuffer.Append(c);
                    }
                }
                return true;
            }

            private void ProcessLine(string line)
            {
                if (string.IsNullOrEmpty(line))
                {
                    if (currentData.Length > 0)
                    {
                        queue.Enqueue((currentEvent, currentData.ToString()));
                        currentData.Clear();
                    }
                    currentEvent = "message";
                    return;
                }

                if (line[0] == ':')
                {
                    return; // SSE keepalive comment
                }

                if (line.StartsWith("event:", StringComparison.OrdinalIgnoreCase))
                {
                    currentEvent = line.Substring(6).Trim();
                    return;
                }

                if (line.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
                {
                    if (currentData.Length > 0) currentData.Append('\n');
                    currentData.Append(line.Substring(5).TrimStart());
                }
            }
        }

        private UnityWebRequest activeRequest;
        private readonly ConcurrentQueue<(string EventName, string Data)> eventQueue = new ConcurrentQueue<(string, string)>();

        public bool IsConnected { get; private set; }
        public string ActiveRoomCode { get; private set; }

        public event Action<RoomDto> OnRoomUpdated;
        public event Action OnRoomClosed;
        public event Action OnDisconnected;

        public void Connect(string baseUrl, string roomCode)
        {
            Disconnect();
            if (string.IsNullOrWhiteSpace(baseUrl) || string.IsNullOrWhiteSpace(roomCode) || string.IsNullOrEmpty(AuthSession.Token))
            {
                return;
            }

            ActiveRoomCode = roomCode.Trim().ToUpperInvariant();
            string url = $"{baseUrl.TrimEnd('/')}/api/rooms/{Uri.EscapeDataString(ActiveRoomCode)}/events";

            activeRequest = new UnityWebRequest(url, "GET");
            activeRequest.downloadHandler = new SseDownloadHandler(eventQueue);
            activeRequest.SetRequestHeader("Accept", "text/event-stream");
            activeRequest.SetRequestHeader("Cache-Control", "no-cache");
            activeRequest.SetRequestHeader("Authorization", "Bearer " + AuthSession.Token);
            activeRequest.timeout = 0; // Streaming endpoint stays open
            activeRequest.SendWebRequest();
            IsConnected = true;
        }

        public void PumpEvents()
        {
            if (activeRequest == null)
            {
                return;
            }

            while (eventQueue.TryDequeue(out var item))
            {
                if (string.Equals(item.EventName, "room_closed", StringComparison.OrdinalIgnoreCase))
                {
                    Disconnect();
                    OnRoomClosed?.Invoke();
                    return;
                }

                if (string.Equals(item.EventName, "room_update", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(item.Data))
                {
                    try
                    {
                        RoomDto room = JsonUtility.FromJson<RoomDto>(item.Data);
                        if (room != null && !string.IsNullOrEmpty(room.roomCode))
                        {
                            OnRoomUpdated?.Invoke(room);
                        }
                    }
                    catch (Exception ex)
                    {
                        Debug.LogWarning($"[RoomSseClient] Failed parsing room_update SSE payload: {ex.Message}");
                    }
                }
            }

            if (activeRequest != null && activeRequest.isDone)
            {
                Debug.Log($"[RoomSseClient] SSE stream ended (code={activeRequest.responseCode}, result={activeRequest.result}); falling back to polling.");
                Disconnect();
                OnDisconnected?.Invoke();
            }
        }

        public void Disconnect()
        {
            IsConnected = false;
            ActiveRoomCode = null;
            if (activeRequest != null)
            {
                try
                {
                    activeRequest.Abort();
                    activeRequest.Dispose();
                }
                catch
                {
                    // Safe teardown
                }
                activeRequest = null;
            }
            while (eventQueue.TryDequeue(out _)) { }
        }
    }
}
