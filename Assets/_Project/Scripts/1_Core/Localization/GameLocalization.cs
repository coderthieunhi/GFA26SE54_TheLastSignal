using System;
using UnityEngine;

namespace TheLastSignal.Core
{
    public enum GameLanguage
    {
        Vietnamese = 0,
        English = 1
    }

    /// <summary>
    /// Lightweight bilingual localization manager (Vietnamese / English) persisted via PlayerPrefs.
    /// UI panels and interactable prompts query Text(vi, en) or subscribe to OnLanguageChanged.
    /// </summary>
    public static class GameLocalization
    {
        private const string LanguagePrefKey = "TLS_Language_v2";

        private static bool initialized;
        private static GameLanguage currentLanguage = GameLanguage.English;

        public static event Action<GameLanguage> OnLanguageChanged;

        public static GameLanguage CurrentLanguage
        {
            get
            {
                EnsureInitialized();
                return currentLanguage;
            }
        }

        public static bool IsEnglish => CurrentLanguage == GameLanguage.English;

        public static void SetLanguage(GameLanguage language)
        {
            EnsureInitialized();
            if (currentLanguage == language) return;

            currentLanguage = language;
            PlayerPrefs.SetInt(LanguagePrefKey, (int)currentLanguage);
            PlayerPrefs.Save();
            OnLanguageChanged?.Invoke(currentLanguage);
        }

        public static string Text(string vietnamese, string english)
        {
            return IsEnglish ? english : vietnamese;
        }

        /// <summary>
        /// Converts raw scene station/door/room names (e.g. "PowerRelayBay", "Door_CargoHold_North", "CargoHold 02")
        /// into clean localized names in both Vietnamese and English.
        /// </summary>
        public static string LocalizeStationName(string rawName)
        {
            if (string.IsNullOrWhiteSpace(rawName))
            {
                return Text("Khu Vực", "Sector");
            }

            string trimmed = rawName.Trim();
            if (trimmed.StartsWith("Door_", StringComparison.OrdinalIgnoreCase))
            {
                trimmed = trimmed.Substring(5);
            }

            // Detect trailing direction suffix (_North, North, _South, South, _East, East, _West, West)
            string dirVi = null;
            string dirEn = null;
            string basePart = trimmed;

            string[] dirs = { "North", "South", "East", "West" };
            for (int i = 0; i < dirs.Length; i++)
            {
                string d = dirs[i];
                if (basePart.EndsWith("_" + d, StringComparison.OrdinalIgnoreCase) ||
                    basePart.EndsWith(" " + d, StringComparison.OrdinalIgnoreCase))
                {
                    basePart = basePart.Substring(0, basePart.Length - d.Length - 1).Trim();
                    dirVi = d switch
                    {
                        "North" => "Phía Bắc",
                        "South" => "Phía Nam",
                        "East" => "Phía Đông",
                        "West" => "Phía Tây",
                        _ => null
                    };
                    dirEn = d;
                    break;
                }
            }

            // Detect optional trailing numeric suffix (e.g. "CargoHold 02", "CargoHold_02")
            string numSuffix = null;
            string normalized = basePart.Replace("_", " ").Trim();
            int lastSpace = normalized.LastIndexOf(' ');
            if (lastSpace > 0)
            {
                string tail = normalized.Substring(lastSpace + 1);
                bool allDigits = tail.Length > 0;
                for (int i = 0; i < tail.Length; i++)
                {
                    if (!char.IsDigit(tail[i])) { allDigits = false; break; }
                }
                if (allDigits)
                {
                    numSuffix = tail;
                    normalized = normalized.Substring(0, lastSpace).Trim();
                }
            }

            string compact = normalized.Replace(" ", "").ToLowerInvariant();
            string viBase;
            string enBase;

            switch (compact)
            {
                case "medbay":
                case "medical":
                    viBase = "Phòng Y Tế"; enBase = "Med Bay"; break;
                case "crewquarters":
                case "quarters":
                case "bedroom":
                    viBase = "Khu Thủy Thủ"; enBase = "Crew Quarters"; break;
                case "saferoom":
                    viBase = "Phòng An Toàn"; enBase = "Safe Room"; break;
                case "consolealpha":
                case "alpha":
                    viBase = "Phòng Điều Khiển Alpha"; enBase = "Console Alpha"; break;
                case "messhall":
                case "cafeteria":
                    viBase = "Nhà Ăn"; enBase = "Mess Hall"; break;
                case "cargohold":
                case "cargo":
                    viBase = "Kho Hàng"; enBase = "Cargo Hold"; break;
                case "deepstorage":
                case "storage":
                    viBase = "Kho Chứa Sâu"; enBase = "Deep Storage"; break;
                case "ventshaft":
                case "vent":
                    viBase = "Hành Lang Thông Gió"; enBase = "Vent Shaft"; break;
                case "powerrelaybay":
                case "powerrelay":
                case "relaybay":
                    viBase = "Khoang Trạm Phụ"; enBase = "Power Relay Bay"; break;
                case "airlock":
                    viBase = "Khoang Khí Áp"; enBase = "Airlock"; break;
                case "reactorcore":
                case "reactor":
                    viBase = "Lò Phản Ứng"; enBase = "Reactor Core"; break;
                case "nodea":
                    viBase = "Trạm Điện Node A"; enBase = "Node A Power"; break;
                case "nodeb":
                    viBase = "Ngã Tư Node B"; enBase = "Node B Junction"; break;
                case "stasis":
                case "stasischamber":
                    viBase = "Buồng Ngủ Đông"; enBase = "Stasis Chamber"; break;
                case "door":
                    viBase = "Khu Vực"; enBase = "Sector"; break;
                default:
                    string spaced = SplitPascalCase(normalized);
                    viBase = spaced;
                    enBase = spaced;
                    break;
            }

            string result = IsEnglish ? enBase : viBase;
            if (!string.IsNullOrEmpty(numSuffix))
            {
                result = $"{result} {numSuffix}";
            }
            if (!string.IsNullOrEmpty(dirEn))
            {
                result = IsEnglish ? $"{result} {dirEn}" : $"{result} {dirVi}";
            }
            return result;
        }

        public static string LocalizeRole(SurvivorRole role)
        {
            return role switch
            {
                SurvivorRole.Engineer => Text("Kỹ Sư", "Engineer"),
                SurvivorRole.Logistics => Text("Hậu Cần", "Logistics"),
                _ => Text("Điều Khiển Drone", "Drone Operator")
            };
        }

        public static string LocalizeRoleKey(string rawKey)
        {
            if (string.IsNullOrWhiteSpace(rawKey))
            {
                return Text("Phi Hành Đoàn", "Crew");
            }

            string compact = rawKey.Trim().Replace("_", "").Replace(" ", "").ToLowerInvariant();
            return compact switch
            {
                "engineer" => Text("Kỹ Sư", "Engineer"),
                "droneoperator" or "droneop" or "mechanic" => Text("Điều Khiển Drone", "Drone Operator"),
                "logistics" or "logisticsofficer" => Text("Hậu Cần", "Logistics"),
                "shade" or "theshade" or "monster" => "The Shade",
                _ => rawKey.Trim()
            };
        }

        public static string LocalizeDisconnectReason(string rawReason)
        {
            if (string.IsNullOrWhiteSpace(rawReason))
            {
                return Text("Đã mất kết nối với máy chủ.", "Disconnected from server.");
            }

            string lower = rawReason.Trim().ToLowerInvariant();
            if (lower.Contains("full"))
            {
                return Text("Phòng hoặc trận đấu đã đủ người.", "Room or match is full.");
            }
            if (lower.Contains("already in use"))
            {
                return Text("Tài khoản này đang được kết nối ở nơi khác.", "This session is already connected elsewhere.");
            }
            if (lower.Contains("expired"))
            {
                return Text("Phiên kết nối đã hết hạn. Vui lòng thử lại.", "Connection session expired. Please try again.");
            }
            if (lower.Contains("rejected") || lower.Contains("token") || lower.Contains("unauthorized"))
            {
                return Text("Xác thực kết nối thất bại. Vui lòng thử lại.", "Connection authentication failed. Please try again.");
            }
            if (lower.Contains("unreachable") || lower.Contains("timeout"))
            {
                return Text("Không thể kết nối tới máy chủ. Vui lòng kiểm tra mạng.", "Could not reach server. Please check your connection.");
            }
            if (lower.Contains("started"))
            {
                return Text("Trận đấu đã bắt đầu.", "Match has already started.");
            }
            if (lower.Contains("host"))
            {
                return Text("Chủ phòng đã đóng phiên chơi.", "The host ended the session.");
            }
            if (lower.Contains("kick") || lower.Contains("removed"))
            {
                return Text("Bạn đã bị mời khỏi phòng.", "You were removed from the room.");
            }

            return IsEnglish ? rawReason.Trim() : "Kết nối bị gián đoạn. Vui lòng thử lại.";
        }

        public static string LocalizeFriendlyServerError(int statusCode, string fallbackVi, string fallbackEn)
        {
            return statusCode switch
            {
                0 => Text("Không thể kết nối tới máy chủ. Vui lòng kiểm tra mạng.", "Could not connect to the server. Please check your connection."),
                401 => Text("Phiên đăng nhập đã hết hạn. Vui lòng đăng nhập lại.", "Session expired. Please sign in again."),
                403 => Text("Bạn không có quyền thực hiện thao tác này.", "You do not have permission to perform this action."),
                404 => Text("Không tìm thấy dữ liệu hoặc phòng chơi.", "Requested room or data was not found."),
                408 or 504 => Text("Máy chủ phản hồi quá lâu. Vui lòng thử lại.", "Server request timed out. Please try again."),
                >= 500 => Text("Máy chủ đang gặp sự cố. Vui lòng thử lại sau.", "Server error occurred. Please try again later."),
                _ => Text(fallbackVi, fallbackEn)
            };
        }

        private static string SplitPascalCase(string input)
        {
            if (string.IsNullOrEmpty(input)) return input;
            var sb = new System.Text.StringBuilder(input.Length + 6);
            for (int i = 0; i < input.Length; i++)
            {
                char c = input[i];
                if (i > 0 && char.IsUpper(c) && !char.IsWhiteSpace(input[i - 1]) && !char.IsUpper(input[i - 1]))
                {
                    sb.Append(' ');
                }
                sb.Append(c);
            }
            return sb.ToString();
        }

        private static void EnsureInitialized()
        {
            if (initialized) return;
            initialized = true;
            int saved = PlayerPrefs.GetInt(LanguagePrefKey, (int)GameLanguage.English);
            currentLanguage = saved == (int)GameLanguage.Vietnamese
                ? GameLanguage.Vietnamese
                : GameLanguage.English;
        }
    }
}
