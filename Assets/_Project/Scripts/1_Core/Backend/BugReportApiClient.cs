using System;
using System.Text;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.Networking;

namespace TheLastSignal.Core.Backend
{
    /// <summary>
    /// Client-side API helper submitting player bug & incident reports to
    /// POST /api/v1/reports (CreateBugReportRequest.java) with player JWT authentication.
    /// </summary>
    public class BugReportApiClient
    {
        [Serializable]
        private class CreateBugReportRequestDto
        {
            public string category;
            public string severity;
            public string title;
            public string description;
            public string clientLog;
        }

        [Serializable]
        private class BugReportErrorResponseDto
        {
            public bool success;
            public string message;
        }

        private readonly string backendUrl;
        private readonly int timeoutSeconds;

        public BugReportApiClient(string backendUrl, int timeoutSeconds = 10)
        {
            this.backendUrl = GameBalanceRuntime.NormalizeBaseUrl(backendUrl);
            this.timeoutSeconds = Mathf.Clamp(timeoutSeconds, 3, 30);
        }

        public async Task<(bool Success, string Message)> SubmitReportAsync(
            string category,
            string severity,
            string title,
            string description,
            string clientLog)
        {
            if (!AuthSession.IsLoggedIn || string.IsNullOrWhiteSpace(AuthSession.Token))
            {
                return (false, GameLocalization.Text(
                    "Vui lòng đăng nhập tài khoản trước khi gửi báo lỗi.",
                    "Please sign in before submitting a bug report."));
            }

            if (string.IsNullOrWhiteSpace(title) || string.IsNullOrWhiteSpace(description))
            {
                return (false, GameLocalization.Text(
                    "Vui lòng nhập đầy đủ tiêu đề và mô tả sự cố.",
                    "Please enter both a title and a description."));
            }

            string cleanTitle = title.Trim();
            if (cleanTitle.Length > 200)
            {
                cleanTitle = cleanTitle.Substring(0, 200);
            }

            string url = $"{backendUrl}/api/v1/reports";
            CreateBugReportRequestDto payload = new CreateBugReportRequestDto
            {
                category = string.IsNullOrWhiteSpace(category) ? "GAMEPLAY" : category.Trim().ToUpperInvariant(),
                severity = string.IsNullOrWhiteSpace(severity) ? "MEDIUM" : severity.Trim().ToUpperInvariant(),
                title = cleanTitle,
                description = description.Trim(),
                clientLog = clientLog ?? string.Empty
            };

            string json = JsonUtility.ToJson(payload);

            try
            {
                using UnityWebRequest req = new UnityWebRequest(url, "POST");
                byte[] bytes = Encoding.UTF8.GetBytes(json);
                req.uploadHandler = new UploadHandlerRaw(bytes);
                req.downloadHandler = new DownloadHandlerBuffer();
                req.SetRequestHeader("Content-Type", "application/json");
                req.SetRequestHeader("Authorization", $"Bearer {AuthSession.Token}");
                req.timeout = timeoutSeconds;

                UnityWebRequestAsyncOperation op = req.SendWebRequest();
                while (!op.isDone)
                {
                    await Task.Yield();
                }

                string body = req.downloadHandler != null ? req.downloadHandler.text : string.Empty;
                if (req.result == UnityWebRequest.Result.Success && req.responseCode >= 200 && req.responseCode < 300)
                {
                    return (true, GameLocalization.Text(
                        "Đã gửi báo lỗi lên máy chủ thành công. Cảm ơn bạn!",
                        "Bug report submitted successfully. Thank you!"));
                }

                string serverMsg = TryExtractErrorMessage(body);
                if (!string.IsNullOrEmpty(serverMsg))
                {
                    return (false, serverMsg);
                }

                if (req.responseCode == 401 || req.responseCode == 403)
                {
                    return (false, GameLocalization.Text(
                        "Phiên đăng nhập đã hết hạn. Vui lòng đăng nhập lại.",
                        "Session expired. Please sign in again."));
                }

                return (false, GameLocalization.Text(
                    $"Gửi báo lỗi thất bại (HTTP {req.responseCode}).",
                    $"Failed to submit bug report (HTTP {req.responseCode})."));
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[BugReportApiClient] SubmitReportAsync error: {ex.Message}");
                return (false, GameLocalization.Text(
                    "Không thể kết nối máy chủ để gửi báo lỗi.",
                    "Could not reach the backend server."));
            }
        }

        private static string TryExtractErrorMessage(string body)
        {
            if (string.IsNullOrWhiteSpace(body)) return string.Empty;
            try
            {
                BugReportErrorResponseDto dto = JsonUtility.FromJson<BugReportErrorResponseDto>(body);
                return dto != null && !string.IsNullOrWhiteSpace(dto.message) ? dto.message : string.Empty;
            }
            catch
            {
                return string.Empty;
            }
        }
    }
}
