using System;

namespace TheLastSignal.Core.Backend
{
    /// <summary>WF-01 F-03: mirrors the backend's MatchmakingTicketDto/JoinQueueRequest exactly (field
    /// names matter for JsonUtility). status stays a plain string for the same reason RoomDto.status
    /// does - JsonUtility doesn't deserialize Java enum names into a C# enum reliably.</summary>
    [Serializable]
    public class JoinQueueRequest
    {
        public string displayName;
    }

    [Serializable]
    public class MatchmakingTicketDto
    {
        public string ticketId;
        public string playerId;
        public string displayName;
        public string status; // QUEUED, MATCHED, CANCELLED, EXPIRED
        public string createdAt;
        public string roomCode;
        public int queuedCount; // WF-01 F-03: players currently in the queue, for a live "N/4 found" counter

        public bool IsQueued => string.Equals(status, "QUEUED", StringComparison.OrdinalIgnoreCase);
        public bool IsMatched => string.Equals(status, "MATCHED", StringComparison.OrdinalIgnoreCase);
        public bool IsCancelled => string.Equals(status, "CANCELLED", StringComparison.OrdinalIgnoreCase);
        public bool IsExpired => string.Equals(status, "EXPIRED", StringComparison.OrdinalIgnoreCase);
    }

    [Serializable]
    public class MatchmakingTicketApiResponse : BaseApiResponse
    {
        public MatchmakingTicketDto data;
    }
}
