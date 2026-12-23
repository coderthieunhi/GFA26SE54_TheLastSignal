using System;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.Networking;

namespace TheLastSignal.Core.Backend
{
    /// <summary>
    /// TLS-E03-S02: real implementation of <see cref="IBackendClient"/> against the Java/Spring Boot
    /// endpoints described in docs/pivot/02_BACKEND_CONTRACT.md — Bearer server-secret auth, endpoints
    /// under /api/v1/matches/{matchId}/... Not exercised by the spike itself (no backend exists yet),
    /// but implemented now so the Java side can build against a stable, already-agreed contract.
    /// Unreachable/erroring/timed-out calls are treated as rejections by the caller
    /// (ServerConnectionApproval), never as approvals — "fail closed" per the brief.
    /// </summary>
    public class HttpBackendClient : ITelemetryBackendClient
    {
        // Wire-format DTOs: field names intentionally match the JSON contract's camelCase keys exactly
        // (JsonUtility maps by exact field name, not by [JsonProperty]-style attributes).
        [Serializable]
        private class ValidateTokenRequestDto
        {
            public string joinToken;
            public ulong clientTransportId;
        }

        [Serializable]
        private class ValidateTokenResponseDto
        {
            public bool approved;
            public string reason;
            public string accountId;
            public string displayName;
            public string role;
            public int slotIndex;
        }

        [Serializable]
        private class HeartbeatRequestDto
        {
            public int connectedPlayerCount;
            public string sessionState;
            public float uptimeSeconds;
            public float serverFps;
            public float avgFrameTimeMs;
            public int activeReconnects;
            public int afkPlayerCount;
        }

        [Serializable]
        private class HeartbeatResponseDto
        {
            public bool acknowledged;
            public string directive; // absent/null in JSON when there is none; JsonUtility leaves it null.
        }

        [Serializable]
        private class MatchPlayerResultDto
        {
            public string accountId;
            public string role;
            public bool incapacitated;
            public string finalStatus;
            public int machinesRepaired;
            public int teammatesRevived;
            public bool afk;
        }

        [Serializable]
        private class MatchChatLogDto
        {
            public string id;
            public string timestamp;
            public string channel;
            public string sender;
            public string characterRole;
            public string message;
        }

        [Serializable]
        private class MatchResultRequestDto
        {
            public string outcome;
            public float durationSeconds;
            public string mapName;
            public string endedReason;
            public MatchPlayerResultDto[] players;
            public MatchChatLogDto[] chatLogs;
        }

        [Serializable]
        private class MatchResultResponseDto
        {
            public bool recorded;
            public bool duplicate;
        }

        private readonly string backendUrl;
        private readonly string matchId;
        private readonly string serverSecret;
        private readonly int timeoutSeconds;
        private static readonly HttpClient SyncShutdownHttpClient = new HttpClient();

        public HttpBackendClient(string backendUrl, string matchId, string serverSecret, int timeoutSeconds = 10)
        {
            this.backendUrl = (backendUrl ?? string.Empty).TrimEnd('/');
            this.matchId = matchId ?? string.Empty;
            this.serverSecret = serverSecret ?? string.Empty;
            this.timeoutSeconds = Mathf.Max(1, timeoutSeconds);
        }

        public async Task<MatchBalanceConfig> FetchMatchConfigAsync()
        {
            string url = $"{backendUrl}/api/v1/matches/{matchId}/config";
            try
            {
                (UnityWebRequest.Result outcome, string body, long statusCode) = await GetJsonAsync(url);
                if (outcome != UnityWebRequest.Result.Success || statusCode < 200 || statusCode >= 300 || string.IsNullOrWhiteSpace(body))
                {
                    Debug.LogWarning($"[HttpBackendClient] FetchMatchConfigAsync failed ({outcome}, HTTP {statusCode}); falling back to defaults.");
                    return null;
                }

                return GameBalanceRuntime.ParseJson(body);
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[HttpBackendClient] FetchMatchConfigAsync threw ({ex.GetType().Name}); falling back to defaults.");
                return null;
            }
        }

        public async Task<JoinTokenValidationResult> ValidateTokenAsync(string joinToken, ulong clientTransportId)
        {
            string url = $"{backendUrl}/api/v1/matches/{matchId}/validate-token";
            ValidateTokenRequestDto requestDto = new ValidateTokenRequestDto
            {
                joinToken = joinToken ?? string.Empty,
                clientTransportId = clientTransportId
            };

            UnityWebRequest.Result outcome = UnityWebRequest.Result.ConnectionError;
            string responseBody = string.Empty;
            long statusCode = 0;
            string payloadJson = JsonUtility.ToJson(requestDto);

            // Allow 1 transient retry on timeout/connection glitch (never retries a genuine Backend rejection)
            for (int attempt = 0; attempt < 2; attempt++)
            {
                try
                {
                    (outcome, responseBody, statusCode) = await PostJsonAsync(url, payloadJson);
                }
                catch (Exception ex)
                {
                    if (attempt == 0)
                    {
                        Debug.LogWarning($"[HttpBackendClient] ValidateTokenAsync threw ({ex.GetType().Name}) on attempt 1; retrying once...");
                        await Task.Delay(300);
                        continue;
                    }
                    Debug.LogWarning($"[HttpBackendClient] ValidateTokenAsync threw ({ex.GetType().Name}); treating as unreachable.");
                    return JoinTokenValidationResult.Reject(JoinTokenRejectReason.BackendUnreachable);
                }

                if (outcome == UnityWebRequest.Result.Success)
                {
                    break;
                }

                bool isTransient = outcome == UnityWebRequest.Result.ConnectionError ||
                                   statusCode == 0 ||
                                   statusCode >= 500;
                if (attempt == 0 && isTransient)
                {
                    Debug.LogWarning($"[HttpBackendClient] validate-token transient failure ({outcome}, HTTP {statusCode}); retrying once...");
                    await Task.Delay(300);
                    continue;
                }
                break;
            }

            if (outcome != UnityWebRequest.Result.Success)
            {
                Debug.LogWarning($"[HttpBackendClient] validate-token failed: {outcome}, HTTP {statusCode}. Failing closed.");
                return JoinTokenValidationResult.Reject(JoinTokenRejectReason.BackendUnreachable);
            }

            ValidateTokenResponseDto response;
            try
            {
                response = JsonUtility.FromJson<ValidateTokenResponseDto>(responseBody);
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[HttpBackendClient] validate-token response was not valid JSON ({ex.GetType().Name}). Failing closed.");
                return JoinTokenValidationResult.Reject(JoinTokenRejectReason.BackendUnreachable);
            }

            if (response == null)
            {
                Debug.LogWarning("[HttpBackendClient] validate-token returned null JSON DTO. Failing closed.");
                return JoinTokenValidationResult.Reject(JoinTokenRejectReason.BackendUnreachable);
            }

            if (!response.approved)
            {
                return JoinTokenValidationResult.Reject(ParseRejectReason(response.reason));
            }

            return JoinTokenValidationResult.Approve(response.accountId, response.displayName, response.role, response.slotIndex);
        }

        /// <summary>
        /// TLS-E03-S03: POST /api/v1/matches/{matchId}/heartbeat (docs/pivot/02_BACKEND_CONTRACT.md §3.2).
        /// Per the brief, a failed/unreachable backend must not crash or end the match — any failure here
        /// returns Acknowledged=false/Directive=None so the caller (ServerHeartbeatLoop) just retries next
        /// interval; it never throws out of this method.
        /// </summary>
        public Task<HeartbeatResult> SendHeartbeatAsync(int connectedPlayerCount, string sessionState, float uptimeSeconds)
        {
            return SendHeartbeatAsync(connectedPlayerCount, sessionState, uptimeSeconds, 0f, 0f, 0, 0);
        }

        public async Task<HeartbeatResult> SendHeartbeatAsync(
            int connectedPlayerCount,
            string sessionState,
            float uptimeSeconds,
            float serverFps,
            float avgFrameTimeMs,
            int activeReconnects,
            int afkPlayerCount)
        {
            string url = $"{backendUrl}/api/v1/matches/{matchId}/heartbeat";
            HeartbeatRequestDto requestDto = new HeartbeatRequestDto
            {
                connectedPlayerCount = connectedPlayerCount,
                sessionState = sessionState ?? string.Empty,
                uptimeSeconds = uptimeSeconds,
                serverFps = serverFps,
                avgFrameTimeMs = avgFrameTimeMs,
                activeReconnects = activeReconnects,
                afkPlayerCount = afkPlayerCount
            };

            UnityWebRequest.Result outcome;
            string responseBody;
            long statusCode;

            try
            {
                (outcome, responseBody, statusCode) = await PostJsonAsync(url, JsonUtility.ToJson(requestDto));
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[HttpBackendClient] SendHeartbeatAsync threw ({ex.GetType().Name}: {ex.Message}).");
                return new HeartbeatResult(acknowledged: false, directive: HeartbeatDirective.None);
            }

            if (outcome != UnityWebRequest.Result.Success)
            {
                Debug.LogWarning($"[HttpBackendClient] heartbeat failed: {outcome}, HTTP {statusCode}.");
                return new HeartbeatResult(acknowledged: false, directive: HeartbeatDirective.None);
            }

            HeartbeatResponseDto response;
            try
            {
                response = JsonUtility.FromJson<HeartbeatResponseDto>(responseBody);
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[HttpBackendClient] heartbeat response was not valid JSON ({ex.GetType().Name}).");
                return new HeartbeatResult(acknowledged: false, directive: HeartbeatDirective.None);
            }

            if (response == null)
            {
                Debug.LogWarning("[HttpBackendClient] heartbeat returned null JSON DTO.");
                return new HeartbeatResult(acknowledged: false, directive: HeartbeatDirective.None);
            }

            HeartbeatDirective directive = response.directive == "SHUTDOWN" ? HeartbeatDirective.Shutdown : HeartbeatDirective.None;
            return new HeartbeatResult(response.acknowledged, directive);
        }

        /// <summary>
        /// TLS-E03-S03: POST /api/v1/matches/{matchId}/result (docs/pivot/02_BACKEND_CONTRACT.md §3.3),
        /// with an "Idempotency-Key: {matchId}-result" header and bounded exponential-backoff retries (up
        /// to ~60s total) — "a match result must never be silently lost" per the contract doc. A 400
        /// (malformed payload) is treated as non-transient and not retried, since retrying the same bad
        /// payload can't help. Called at most once per match by GameManager regardless of outcome.
        /// </summary>
        public static string SerializeMatchResultForContract(MatchResult result)
        {
            MatchResult safeResult = result ?? new MatchResult();
            MatchPlayerResult[] srcPlayers = safeResult.Players ?? Array.Empty<MatchPlayerResult>();
            MatchPlayerResultDto[] playerDtos = new MatchPlayerResultDto[srcPlayers.Length];
            for (int i = 0; i < srcPlayers.Length; i++)
            {
                MatchPlayerResult p = srcPlayers[i];
                playerDtos[i] = new MatchPlayerResultDto
                {
                    accountId = p.AccountId,
                    role = p.Role,
                    incapacitated = p.Incapacitated,
                    finalStatus = p.FinalStatus,
                    machinesRepaired = p.MachinesRepaired,
                    teammatesRevived = p.TeammatesRevived,
                    afk = p.IsAfk
                };
            }

            MatchChatLogEntry[] srcLogs = safeResult.ChatLogs ?? Array.Empty<MatchChatLogEntry>();
            MatchChatLogDto[] chatDtos = new MatchChatLogDto[srcLogs.Length];
            for (int i = 0; i < srcLogs.Length; i++)
            {
                MatchChatLogEntry c = srcLogs[i];
                chatDtos[i] = new MatchChatLogDto
                {
                    id = c.Id,
                    timestamp = c.Timestamp,
                    channel = c.Channel,
                    sender = c.Sender,
                    characterRole = c.CharacterRole,
                    message = c.Message
                };
            }

            return JsonUtility.ToJson(new MatchResultRequestDto
            {
                outcome = safeResult.Outcome.ToString(),
                durationSeconds = safeResult.DurationSeconds,
                mapName = safeResult.MapName,
                endedReason = safeResult.EndedReason,
                players = playerDtos,
                chatLogs = chatDtos
            });
        }

        public async Task<bool> PostResultAsync(MatchResult result)
        {
            string url = $"{backendUrl}/api/v1/matches/{matchId}/result";
            string idempotencyKey = $"{matchId}-result";

            string jsonBody = SerializeMatchResultForContract(result);

            const float maxTotalWaitSeconds = 60f;
            float waited = 0f;
            float backoffSeconds = 2f;

            while (true)
            {
                UnityWebRequest.Result outcome;
                long statusCode;

                try
                {
                    (outcome, _, statusCode) = await PostJsonAsync(url, jsonBody, idempotencyKey);
                }
                catch (Exception ex)
                {
                    Debug.LogWarning($"[HttpBackendClient] PostResultAsync threw ({ex.GetType().Name}: {ex.Message}).");
                    outcome = UnityWebRequest.Result.ConnectionError;
                    statusCode = 0;
                }

                if (outcome == UnityWebRequest.Result.Success)
                {
                    Debug.Log($"[HttpBackendClient] Match result reported (HTTP {statusCode}).");
                    return true;
                }

                if (statusCode == 400)
                {
                    Debug.LogError($"[HttpBackendClient] Match result rejected as malformed (HTTP 400) — not retrying.");
                    return false;
                }

                if (waited >= maxTotalWaitSeconds)
                {
                    Debug.LogError($"[HttpBackendClient] Match result could not be delivered after {waited:F0}s of retries " +
                                    $"({outcome}, HTTP {statusCode}). Giving up — this result is at risk of being lost; manual follow-up needed.");
                    return false;
                }

                float delay = Mathf.Min(backoffSeconds, maxTotalWaitSeconds - waited);
                Debug.LogWarning($"[HttpBackendClient] Match result POST failed ({outcome}, HTTP {statusCode}); retrying in {delay:F0}s.");
                await Task.Delay(TimeSpan.FromSeconds(delay));
                waited += delay;
                backoffSeconds = Mathf.Min(backoffSeconds * 2f, 16f);
            }
        }

        /// <summary>
        /// Thread-safe synchronous best-effort result report for SIGTERM / ProcessExit / Application.quitting,
        /// avoiding UnityWebRequest main-thread deadlocks during abrupt process termination.
        /// </summary>
        public bool PostResultBestEffortSync(MatchResult result, int timeoutMs = 3000)
        {
            if (string.IsNullOrWhiteSpace(backendUrl) || string.IsNullOrWhiteSpace(matchId))
            {
                return false;
            }

            string url = $"{backendUrl}/api/v1/matches/{matchId}/result";
            string idempotencyKey = $"{matchId}-result";
            string jsonBody = SerializeMatchResultForContract(result);

            try
            {
                using var cts = new System.Threading.CancellationTokenSource(Mathf.Clamp(timeoutMs, 500, 10000));
                using var req = new HttpRequestMessage(HttpMethod.Post, url);
                req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", serverSecret);
                req.Headers.TryAddWithoutValidation("Idempotency-Key", idempotencyKey);
                req.Content = new StringContent(jsonBody, Encoding.UTF8, "application/json");

                using HttpResponseMessage resp = SyncShutdownHttpClient.SendAsync(req, cts.Token).GetAwaiter().GetResult();
                return resp.IsSuccessStatusCode;
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[HttpBackendClient] PostResultBestEffortSync failed ({ex.GetType().Name}: {ex.Message}).");
                return false;
            }
        }

        private async Task<(UnityWebRequest.Result outcome, string body, long statusCode)> GetJsonAsync(string url)
        {
            using UnityWebRequest request = UnityWebRequest.Get(url);
            request.SetRequestHeader("Authorization", $"Bearer {serverSecret}");
            request.timeout = timeoutSeconds;

            UnityWebRequestAsyncOperation operation = request.SendWebRequest();
            while (!operation.isDone)
            {
                await Task.Yield();
            }

            return (request.result, request.downloadHandler != null ? request.downloadHandler.text : string.Empty, request.responseCode);
        }

        private async Task<(UnityWebRequest.Result outcome, string body, long statusCode)> PostJsonAsync(string url, string jsonBody, string idempotencyKey = null)
        {
            using UnityWebRequest request = new UnityWebRequest(url, "POST");
            byte[] bodyRaw = Encoding.UTF8.GetBytes(jsonBody);
            request.uploadHandler = new UploadHandlerRaw(bodyRaw);
            request.downloadHandler = new DownloadHandlerBuffer();
            request.SetRequestHeader("Content-Type", "application/json");
            request.SetRequestHeader("Authorization", $"Bearer {serverSecret}");
            if (!string.IsNullOrEmpty(idempotencyKey))
            {
                request.SetRequestHeader("Idempotency-Key", idempotencyKey);
            }
            request.timeout = timeoutSeconds;

            UnityWebRequestAsyncOperation operation = request.SendWebRequest();
            while (!operation.isDone)
            {
                await Task.Yield();
            }

            return (request.result, request.downloadHandler != null ? request.downloadHandler.text : string.Empty, request.responseCode);
        }

        [Serializable]
        public class StandbyAssignmentDto
        {
            public bool assigned;
            public string matchId;
            public string serverSecret;
            public int maxPlayers;
        }

        public static async Task<StandbyAssignmentDto> PollStandbyAsync(
            string backendUrl,
            string standbyId,
            string standbySecret,
            int timeoutSeconds = 5)
        {
            if (string.IsNullOrWhiteSpace(backendUrl) || string.IsNullOrWhiteSpace(standbyId) || string.IsNullOrWhiteSpace(standbySecret))
            {
                return null;
            }
            string url = $"{backendUrl.TrimEnd('/')}/api/v1/matches/standby/{Uri.EscapeDataString(standbyId)}/poll";
            using UnityWebRequest request = new UnityWebRequest(url, "POST");
            request.uploadHandler = new UploadHandlerRaw(Encoding.UTF8.GetBytes("{}"));
            request.downloadHandler = new DownloadHandlerBuffer();
            request.SetRequestHeader("Content-Type", "application/json");
            request.SetRequestHeader("Authorization", $"Bearer {standbySecret}");
            request.timeout = Mathf.Max(2, timeoutSeconds);

            UnityWebRequestAsyncOperation op = request.SendWebRequest();
            while (!op.isDone)
            {
                await Task.Yield();
            }
            if (request.result != UnityWebRequest.Result.Success || request.responseCode < 200 || request.responseCode >= 300)
            {
                return null;
            }
            try
            {
                return JsonUtility.FromJson<StandbyAssignmentDto>(request.downloadHandler.text);
            }
            catch
            {
                return null;
            }
        }

        private static JoinTokenRejectReason ParseRejectReason(string reason)
        {
            switch (reason)
            {
                case "TOKEN_EXPIRED": return JoinTokenRejectReason.TokenExpired;
                case "TOKEN_ALREADY_USED": return JoinTokenRejectReason.TokenAlreadyUsed;
                case "TOKEN_WRONG_MATCH": return JoinTokenRejectReason.TokenWrongMatch;
                case "MATCH_FULL": return JoinTokenRejectReason.MatchFull;
                case "MATCH_NOT_FOUND": return JoinTokenRejectReason.MatchNotFound;
                default: return JoinTokenRejectReason.TokenInvalid;
            }
        }
    }
}
