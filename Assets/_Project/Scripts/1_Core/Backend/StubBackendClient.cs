using System.Threading.Tasks;
using UnityEngine;

namespace TheLastSignal.Core.Backend
{
    public class StubBackendClient : IBackendClient
    {
        private readonly string expectedToken;
        private readonly bool acceptAnyToken;

        public StubBackendClient(string expectedToken, bool acceptAnyToken = false)
        {
            this.expectedToken = expectedToken ?? string.Empty;
            this.acceptAnyToken = acceptAnyToken;

            if (acceptAnyToken)
            {
                Debug.LogWarning("[StubBackendClient] acceptAnyToken is ON - every join token will be approved " +
                                  "regardless of value. Demo-only opt-in (-stubAcceptAny).");
            }
        }

        public Task<GameBalanceConfig> FetchMatchConfigAsync()
        {
            return Task.FromResult(new GameBalanceConfig());
        }

        public Task<JoinTokenValidationResult> ValidateTokenAsync(string joinToken, ulong clientTransportId)
        {
            bool matches = acceptAnyToken || (!string.IsNullOrEmpty(expectedToken) && joinToken == expectedToken);

            JoinTokenValidationResult result = matches
                ? JoinTokenValidationResult.Approve(
                    accountId: $"stub-{clientTransportId}",
                    displayName: $"Player{clientTransportId}",
                    role: "Unassigned",
                    slotIndex: 0)
                : JoinTokenValidationResult.Reject(JoinTokenRejectReason.TokenInvalid);

            if (matches && acceptAnyToken)
            {
                Debug.LogWarning($"[StubBackendClient] ValidateTokenAsync(client={clientTransportId}): APPROVED via acceptAnyToken bypass.");
            }
            else
            {
                Debug.Log($"[StubBackendClient] ValidateTokenAsync(client={clientTransportId}): {(matches ? "APPROVED" : "REJECTED (TokenInvalid)")}.");
            }

            return Task.FromResult(result);
        }

        public Task<HeartbeatResult> SendHeartbeatAsync(int connectedPlayerCount, string sessionState, float uptimeSeconds)
        {
            Debug.Log($"[StubBackendClient] Heartbeat (stub, no-op): players={connectedPlayerCount}, state={sessionState}, uptime={uptimeSeconds:F0}s.");
            return Task.FromResult(new HeartbeatResult(acknowledged: true, directive: HeartbeatDirective.None));
        }

        public Task<bool> PostResultAsync(MatchResult result)
        {
            Debug.Log($"[StubBackendClient] Match result (stub, no-op): outcome={result.Outcome}, duration={result.DurationSeconds:F0}s, players={result.Players.Length}.");
            return Task.FromResult(true);
        }
    }
}
