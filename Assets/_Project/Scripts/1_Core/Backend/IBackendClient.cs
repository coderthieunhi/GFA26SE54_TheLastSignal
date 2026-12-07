using System.Threading.Tasks;

namespace TheLastSignal.Core.Backend
{
    public enum JoinTokenRejectReason
    {
        None,
        TokenInvalid,
        TokenExpired,
        TokenAlreadyUsed,
        TokenWrongMatch,
        MatchFull,
        MatchNotFound,
        BackendUnreachable
    }

    public readonly struct JoinTokenValidationResult
    {
        public readonly bool Approved;
        public readonly JoinTokenRejectReason Reason;
        public readonly string AccountId;
        public readonly string DisplayName;
        public readonly string Role;
        public readonly int SlotIndex;

        private JoinTokenValidationResult(bool approved, JoinTokenRejectReason reason, string accountId, string displayName, string role, int slotIndex)
        {
            Approved = approved;
            Reason = reason;
            AccountId = accountId;
            DisplayName = displayName;
            Role = role;
            SlotIndex = slotIndex;
        }

        public static JoinTokenValidationResult Approve(string accountId, string displayName, string role, int slotIndex) =>
            new JoinTokenValidationResult(true, JoinTokenRejectReason.None, accountId, displayName, role, slotIndex);

        public static JoinTokenValidationResult Reject(JoinTokenRejectReason reason) =>
            new JoinTokenValidationResult(false, reason, string.Empty, string.Empty, string.Empty, -1);
    }

    public enum HeartbeatDirective
    {
        None,
        Shutdown
    }

    public readonly struct HeartbeatResult
    {
        public readonly bool Acknowledged;
        public readonly HeartbeatDirective Directive;

        public HeartbeatResult(bool acknowledged, HeartbeatDirective directive)
        {
            Acknowledged = acknowledged;
            Directive = directive;
        }
    }

    public enum MatchOutcome
    {
        SurvivorVictory,
        ShadeVictory,
        Aborted
    }

    [System.Serializable]
    public struct MatchPlayerResult
    {
        public string AccountId;
        public string Role;
        public bool Incapacitated;
        public string FinalStatus;
        public int MachinesRepaired;
        public int TeammatesRevived;
    }

    [System.Serializable]
    public class MatchResult
    {
        public MatchOutcome Outcome;
        public float DurationSeconds;
        public string EndedReason;
        public MatchPlayerResult[] Players = System.Array.Empty<MatchPlayerResult>();
    }

    public interface IBackendClient
    {
        Task<GameBalanceConfig> FetchMatchConfigAsync();

        Task<JoinTokenValidationResult> ValidateTokenAsync(string joinToken, ulong clientTransportId);

        Task<HeartbeatResult> SendHeartbeatAsync(int connectedPlayerCount, string sessionState, float uptimeSeconds);

        Task<bool> PostResultAsync(MatchResult result);
    }
}
