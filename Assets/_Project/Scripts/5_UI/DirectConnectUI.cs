using System;
using System.Text;
using Unity.Netcode;
using UnityEngine;
using UnityEngine.UI;
using TMPro;
using TheLastSignal.Core;
using TheLastSignal.Core.Bootstrap;

namespace TheLastSignal.UI
{
    /// <summary>
    /// TLS-E03-S02: lets a Client connect directly to a Dedicated Server by IP:port + join token,
    /// instead of Relay + room code. Entirely additive — builds its own small UI at runtime (same
    /// pattern LobbyUI already uses for its dynamic copy button/player rows) as a child of whatever
    /// GameObject it's attached to, so the existing Host/Join menu (LobbyUI) is never touched or
    /// replaced ("keep the existing menu intact").
    /// </summary>
    public class DirectConnectUI : MonoBehaviour
    {
        [SerializeField] private NetworkManagerExt networkManagerExt;

        private TMP_InputField ipField;
        private TMP_InputField portField;
        private TMP_InputField tokenField;
        private Button connectButton;
        private TextMeshProUGUI statusText;
        private GameObject panelRoot;

        private bool isConnecting;

        private void Awake()
        {
            // TLS-E03-S01: a Dedicated Server never shows any connect UI (ARCHITECTURE_RULES.md Rule 2/4).
            if (GameBootstrap.CurrentMode == LaunchMode.DedicatedServer)
            {
                gameObject.SetActive(false);
                return;
            }

            // Never build/show the legacy DirectConnect panel when NGO loads a scene mid-session.
            if (NetworkManager.Singleton != null && NetworkManager.Singleton.IsListening && !NetworkManager.Singleton.IsServer)
            {
                gameObject.SetActive(false);
                return;
            }

            if (networkManagerExt == null)
            {
                networkManagerExt = FindAnyObjectByType<NetworkManagerExt>();
            }

            BuildUi();
        }

        private void OnEnable()
        {
            GameLocalization.OnLanguageChanged -= HandleLanguageChanged;
            GameLocalization.OnLanguageChanged += HandleLanguageChanged;
        }

        private void OnDisable()
        {
            GameLocalization.OnLanguageChanged -= HandleLanguageChanged;
        }

        private void HandleLanguageChanged(GameLanguage _)
        {
            if (GameBootstrap.CurrentMode == LaunchMode.DedicatedServer) return;

            string ip = ipField != null ? ipField.text : string.Empty;
            string port = portField != null ? portField.text : string.Empty;
            string token = tokenField != null ? tokenField.text : string.Empty;

            if (connectButton != null)
            {
                connectButton.onClick.RemoveListener(OnConnectButtonPressed);
            }
            if (panelRoot != null)
            {
                Destroy(panelRoot);
                panelRoot = null;
            }

            BuildUi();
            if (ipField != null) ipField.text = ip;
            if (portField != null) portField.text = port;
            if (tokenField != null) tokenField.text = token;
            SetControlsInteractable(!isConnecting);
        }

        private void Start()
        {
            if (NetworkManager.Singleton != null)
            {
                NetworkManager.Singleton.OnClientConnectedCallback += HandleConnected;
                NetworkManager.Singleton.OnClientDisconnectCallback += HandleDisconnected;
            }
        }

        private void OnDestroy()
        {
            if (NetworkManager.Singleton != null)
            {
                NetworkManager.Singleton.OnClientConnectedCallback -= HandleConnected;
                NetworkManager.Singleton.OnClientDisconnectCallback -= HandleDisconnected;
            }

            if (connectButton != null)
            {
                connectButton.onClick.RemoveListener(OnConnectButtonPressed);
            }
        }

        private void OnConnectButtonPressed()
        {
            if (networkManagerExt == null || isConnecting || (NetworkManager.Singleton?.IsListening ?? false))
            {
                return;
            }

            string ip = ipField != null ? ipField.text.Trim() : string.Empty;
            string portText = portField != null ? portField.text.Trim() : string.Empty;
            string token = tokenField != null ? tokenField.text : string.Empty;

            if (string.IsNullOrEmpty(ip))
            {
                SetStatus(TheLastSignal.Core.GameLocalization.Text("Vui lòng nhập IP máy chủ.", "Please enter a server IP."), isError: true);
                return;
            }

            if (string.IsNullOrEmpty(portText))
            {
                SetStatus(TheLastSignal.Core.GameLocalization.Text("Vui lòng nhập cổng kết nối.", "Please enter a port."), isError: true);
                return;
            }

            if (!ushort.TryParse(portText, out ushort port) || port == 0)
            {
                SetStatus(TheLastSignal.Core.GameLocalization.Text($"\"{portText}\" không phải cổng hợp lệ (1-65535).", $"\"{portText}\" is not a valid port (1-65535)."), isError: true);
                return;
            }

            byte[] tokenBytes = Encoding.UTF8.GetBytes(token ?? string.Empty);

            isConnecting = true;
            SetControlsInteractable(false);
            SetStatus(TheLastSignal.Core.GameLocalization.Text($"Đang kết nối tới {ip}:{port}...", $"Connecting to {ip}:{port}..."), isError: false);

            if (!networkManagerExt.ConnectDirect(ip, port, tokenBytes))
            {
                isConnecting = false;
                SetControlsInteractable(true);
                SetStatus(TheLastSignal.Core.GameLocalization.Text("Không thể kết nối tới máy chủ.", "Could not connect to the server."), isError: true);
            }

            // Success/failure beyond this point is reported by NGO's own callbacks — see
            // HandleConnected/HandleDisconnected — since connection + server-side token approval both
            // happen asynchronously after StartClient() returns.
        }

        private void HandleConnected(ulong clientId)
        {
            if (NetworkManager.Singleton != null && clientId != NetworkManager.Singleton.LocalClientId)
            {
                return;
            }

            if (!isConnecting)
            {
                return;
            }

            isConnecting = false;
            SetControlsInteractable(true);
            SetStatus(TheLastSignal.Core.GameLocalization.Text("Đã kết nối.", "Connected."), isError: false);
        }

        private void HandleDisconnected(ulong clientId)
        {
            if (NetworkManager.Singleton != null &&
                NetworkManager.Singleton.IsServer &&
                clientId != NetworkManager.Singleton.LocalClientId)
            {
                return;
            }

            if (NetworkManager.Singleton != null &&
                !NetworkManager.Singleton.IsServer &&
                clientId != NetworkManager.Singleton.LocalClientId &&
                clientId != 0)
            {
                return;
            }

            bool wasConnecting = isConnecting;
            isConnecting = false;
            SetControlsInteractable(true);

            if (wasConnecting)
            {
                networkManagerExt?.Shutdown();
            }

            string reason = NetworkManager.Singleton != null ? NetworkManager.Singleton.DisconnectReason : string.Empty;
            SetStatus(
                string.IsNullOrEmpty(reason)
                    ? (wasConnecting
                        ? TheLastSignal.Core.GameLocalization.Text("Kết nối thất bại hoặc bị từ chối.", "Connection failed or was refused.")
                        : TheLastSignal.Core.GameLocalization.Text("Đã ngắt kết nối khỏi máy chủ.", "Disconnected from server."))
                    : GameLocalization.LocalizeDisconnectReason(reason),
                isError: true);
        }

        private void SetControlsInteractable(bool interactable)
        {
            if (connectButton != null)
            {
                connectButton.interactable = interactable;
            }
        }

        private void SetStatus(string message, bool isError)
        {
            if (statusText == null)
            {
                return;
            }

            statusText.text = isError ? $"<color=#FF5555>{message}</color>" : message;
        }

        // ---------------------------------------------------------------- Self-built UI

        private void BuildUi()
        {
            GameObject root = new GameObject("DirectConnectPanel", typeof(RectTransform));
            panelRoot = root;
            root.transform.SetParent(transform, false);
            RectTransform rootRect = root.GetComponent<RectTransform>();
            rootRect.sizeDelta = new Vector2(440f, 260f);

            VerticalLayoutGroup layout = root.AddComponent<VerticalLayoutGroup>();
            layout.spacing = 6f;
            layout.childForceExpandWidth = false;
            layout.childControlWidth = false;
            layout.childAlignment = TextAnchor.UpperLeft;

            CreateLabel(root.transform, TheLastSignal.Core.GameLocalization.Text("Kết Nối Máy Chủ", "Server Connect"));
            ipField = CreateInputField(root.transform, TheLastSignal.Core.GameLocalization.Text("IP Máy chủ (vd: 127.0.0.1)", "Server IP (e.g. 127.0.0.1)"));
            portField = CreateInputField(root.transform, TheLastSignal.Core.GameLocalization.Text("Cổng (vd: 7777)", "Port (e.g. 7777)"));
            portField.characterLimit = 5;
            portField.contentType = TMP_InputField.ContentType.IntegerNumber;
            tokenField = CreateInputField(root.transform, TheLastSignal.Core.GameLocalization.Text("Mã Truy Cập", "Access Code"));

            connectButton = CreateButton(root.transform, TheLastSignal.Core.GameLocalization.Text("Kết nối", "Connect"));
            connectButton.onClick.AddListener(OnConnectButtonPressed);

            statusText = CreateLabel(root.transform, string.Empty);
            VietnameseUiFontUtility.EnsureValidFonts(root);
        }

        private TextMeshProUGUI CreateLabel(Transform parent, string text)
        {
            GameObject go = new GameObject("Label", typeof(RectTransform));
            go.transform.SetParent(parent, false);
            go.GetComponent<RectTransform>().sizeDelta = new Vector2(420f, 28f);

            TextMeshProUGUI tmp = go.AddComponent<TextMeshProUGUI>();
            tmp.text = text;
            tmp.fontSize = 18;
            tmp.textWrappingMode = TextWrappingModes.Normal;
            tmp.color = Color.white;
            tmp.raycastTarget = false;
            return tmp;
        }

        private TMP_InputField CreateInputField(Transform parent, string placeholder)
        {
            GameObject go = new GameObject("InputField", typeof(RectTransform), typeof(Image));
            go.transform.SetParent(parent, false);
            go.GetComponent<RectTransform>().sizeDelta = new Vector2(420f, 32f);
            go.GetComponent<Image>().color = new Color(1f, 1f, 1f, 0.1f);

            TMP_InputField field = go.AddComponent<TMP_InputField>();

            GameObject textArea = new GameObject("Text Area", typeof(RectTransform));
            textArea.transform.SetParent(go.transform, false);
            RectTransform textAreaRect = textArea.GetComponent<RectTransform>();
            textAreaRect.anchorMin = Vector2.zero;
            textAreaRect.anchorMax = Vector2.one;
            textAreaRect.offsetMin = new Vector2(8f, 2f);
            textAreaRect.offsetMax = new Vector2(-8f, -2f);

            GameObject textGo = new GameObject("Text", typeof(RectTransform));
            textGo.transform.SetParent(textArea.transform, false);
            RectTransform textRect = textGo.GetComponent<RectTransform>();
            textRect.anchorMin = Vector2.zero;
            textRect.anchorMax = Vector2.one;
            textRect.offsetMin = Vector2.zero;
            textRect.offsetMax = Vector2.zero;

            TextMeshProUGUI text = textGo.AddComponent<TextMeshProUGUI>();
            text.fontSize = 16;
            text.color = Color.white;
            text.raycastTarget = false;

            GameObject placeholderGo = new GameObject("Placeholder", typeof(RectTransform));
            placeholderGo.transform.SetParent(textArea.transform, false);
            RectTransform placeholderRect = placeholderGo.GetComponent<RectTransform>();
            placeholderRect.anchorMin = Vector2.zero;
            placeholderRect.anchorMax = Vector2.one;
            placeholderRect.offsetMin = Vector2.zero;
            placeholderRect.offsetMax = Vector2.zero;

            TextMeshProUGUI placeholderText = placeholderGo.AddComponent<TextMeshProUGUI>();
            placeholderText.text = placeholder;
            placeholderText.fontSize = 16;
            placeholderText.fontStyle = FontStyles.Italic;
            placeholderText.color = new Color(1f, 1f, 1f, 0.5f);
            placeholderText.raycastTarget = false;

            field.textViewport = textAreaRect;
            field.textComponent = text;
            field.placeholder = placeholderText;

            return field;
        }

        private Button CreateButton(Transform parent, string label)
        {
            GameObject go = new GameObject("Button", typeof(RectTransform), typeof(Image), typeof(Button));
            go.transform.SetParent(parent, false);
            go.GetComponent<RectTransform>().sizeDelta = new Vector2(180f, 36f);
            go.GetComponent<Image>().color = new Color(0.2f, 0.4f, 0.8f, 1f);

            Button button = go.GetComponent<Button>();
            button.targetGraphic = go.GetComponent<Image>();

            GameObject textGo = new GameObject("Text", typeof(RectTransform));
            textGo.transform.SetParent(go.transform, false);
            RectTransform textRect = textGo.GetComponent<RectTransform>();
            textRect.anchorMin = Vector2.zero;
            textRect.anchorMax = Vector2.one;
            textRect.offsetMin = Vector2.zero;
            textRect.offsetMax = Vector2.zero;

            TextMeshProUGUI text = textGo.AddComponent<TextMeshProUGUI>();
            text.text = label;
            text.fontSize = 18;
            text.alignment = TextAlignmentOptions.Center;
            text.color = Color.white;
            text.raycastTarget = false;

            return button;
        }
    }
}
