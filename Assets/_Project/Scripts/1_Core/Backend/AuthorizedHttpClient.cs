using System;
using System.Text;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.Networking;

namespace TheLastSignal.Core.Backend
{
    /// <summary>
    /// Shared authorized JSON HTTP transport helper with proactive JWT refresh and single 401 retry.
    /// </summary>
    public static class AuthorizedHttpClient
    {
        public readonly struct Response
        {
            public readonly UnityWebRequest.Result Result;
            public readonly long StatusCode;
            public readonly string Body;
            public readonly string Error;

            public Response(UnityWebRequest.Result result, long statusCode, string body, string error)
            {
                Result = result;
                StatusCode = statusCode;
                Body = body;
                Error = error;
            }
        }

        public static async Task<Response> SendJsonAsync(
            string baseUrl,
            string url,
            string method,
            string jsonBody,
            int timeoutSeconds)
        {
            await AuthSession.EnsureValidTokenAsync(baseUrl);
            Response resp = await ExecuteOnceAsync(url, method, jsonBody, timeoutSeconds);
            if (resp.StatusCode == 401)
            {
                if (await AuthSession.TryRefreshAsync(baseUrl))
                {
                    resp = await ExecuteOnceAsync(url, method, jsonBody, timeoutSeconds);
                }
                else if (AuthSession.IsLoggedIn && !string.IsNullOrEmpty(AuthSession.RefreshToken))
                {
                    AuthSession.Clear();
                }
            }
            return resp;
        }

        private static async Task<Response> ExecuteOnceAsync(string url, string method, string jsonBody, int timeoutSeconds)
        {
            using UnityWebRequest request = new UnityWebRequest(url, method);
            if (!string.IsNullOrEmpty(jsonBody))
            {
                byte[] bodyRaw = Encoding.UTF8.GetBytes(jsonBody);
                request.uploadHandler = new UploadHandlerRaw(bodyRaw);
            }
            request.downloadHandler = new DownloadHandlerBuffer();
            request.SetRequestHeader("Content-Type", "application/json");
            if (!string.IsNullOrEmpty(AuthSession.Token))
            {
                request.SetRequestHeader("Authorization", "Bearer " + AuthSession.Token);
            }
            request.timeout = Mathf.Max(1, timeoutSeconds);

            UnityWebRequestAsyncOperation operation = request.SendWebRequest();
            while (!operation.isDone)
            {
                await Task.Yield();
            }

            string responseText = request.downloadHandler != null ? request.downloadHandler.text : string.Empty;
            return new Response(request.result, request.responseCode, responseText, request.error);
        }
    }
}
