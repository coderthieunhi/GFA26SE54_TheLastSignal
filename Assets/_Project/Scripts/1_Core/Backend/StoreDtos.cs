using System;
using System.Collections.Generic;

namespace TheLastSignal.Core.Backend
{
    /// <summary>WF-01 F-04: mirrors the backend's Store DTOs exactly (field names matter for
    /// JsonUtility). status stays a plain string for the same reason RoomDto.status/
    /// MatchmakingTicketDto.status do - JsonUtility doesn't deserialize Java enum names into a C#
    /// enum reliably. price/amount are VND whole-currency amounts, safely represented as double.</summary>
    [Serializable]
    public class SkinDto
    {
        public string skinId;
        public string code;
        public string name;
        public string characterRole;
        public double price;          // what the player pays (already discounted)
        public double originalPrice;  // list price before discount
        public int discountPercent;   // 0-100; for a strikethrough / "-X%" badge
        public string imageUrl;
        public bool owned;
        public bool equipped;

        public bool HasDiscount => discountPercent > 0 && originalPrice > price;
    }

    [Serializable]
    public class CheckoutRequest
    {
        public string skinId;
    }

    [Serializable]
    public class CheckoutResponseDto
    {
        public string transactionId;
        public string checkoutUrl;
        public string qrCode;
    }

    [Serializable]
    public class PaymentTransactionDto
    {
        public string transactionId;
        public string skinId;
        public double amount;
        public string status; // PENDING, PAID, CANCELLED, FAILED
        public string createdAt;
        public string paidAt;

        public bool IsPending => string.Equals(status, "PENDING", StringComparison.OrdinalIgnoreCase);
        public bool IsPaid => string.Equals(status, "PAID", StringComparison.OrdinalIgnoreCase);
        public bool IsCancelled => string.Equals(status, "CANCELLED", StringComparison.OrdinalIgnoreCase);
        public bool IsFailed => string.Equals(status, "FAILED", StringComparison.OrdinalIgnoreCase);
    }

    [Serializable]
    public class SkinListApiResponse : BaseApiResponse
    {
        public List<SkinDto> data;
    }

    [Serializable]
    public class CheckoutApiResponse : BaseApiResponse
    {
        public CheckoutResponseDto data;
    }

    [Serializable]
    public class PaymentTransactionApiResponse : BaseApiResponse
    {
        public PaymentTransactionDto data;
    }
}
