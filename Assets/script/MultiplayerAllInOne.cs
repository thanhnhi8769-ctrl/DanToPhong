using UnityEngine;
using UnityEngine.UI;
using UnityEngine.EventSystems;
using System.Collections.Generic;
using System.Threading.Tasks;
using Photon.Voice.Unity;
#if ENABLE_INPUT_SYSTEM
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.UI;
#endif

[DisallowMultipleComponent]
public class MultiplayerAllInOne : MonoBehaviour
{
    private const int MAX_MESSAGES = 40;
    private const float CHAT_POLL_INTERVAL = 1f;
    private const int MIC_SAMPLE_RATE = 16000;
    private const int MIC_CLIP_SECONDS = 10;

    public static bool DangGoChat { get; private set; }

    [Header("Cài đặt UI")]
    public Font customFont;
    [Tooltip("Bật: vừa vào scene game là mở sẵn khung chat luôn.")]
    public bool moSanKhungChatKhiVaoGame = true;
    [Tooltip("Bật: nghe lại tiếng mic thu được trên máy của bạn (loopback).")]
    public bool ngheLaiMicTaiMay = true;

    [Header("UI - Runtime")]
    private Canvas canvas;
    private GameObject chatPanel;
    private Button chatButton;
    private Button micButton;
    private Text chatButtonText;
    private Text micText;
    private Text historyText;
    private InputField inputField;
    private ScrollRect scrollRect;
    private Text roomStatusText;

    private int unreadCount = 0;
    private GameObject notifBadge;
    private Text notifText;

    private readonly List<string> messages = new List<string>();
    private Font defaultFont;
    private Sprite roundedSprite;
    private Texture2D roundedTexture;

    private string trangThaiCuoi;
    private string phongCuoi = string.Empty;
    private bool scrollDirty = false;
    private bool historyDirty = false;
    private float nextChatPoll;
    private bool pollingChat;
    private bool sendingChat;
    private long lastChatMessageId;

    private bool micDangBat = false;
    private string tenMicDangDung = null;
    private AudioSource micAudioSource;
    private Recorder voiceRecorder;
    private VoiceConnection voiceConn;
    private string voiceStatusCuoi;
    private float nextVoiceFind;
    private float nextMicLog;

    private readonly Color hudGray = new Color(0.15f, 0.15f, 0.15f, 0.85f);
    private readonly Color micActiveColor = new Color(0.12f, 0.58f, 0.28f, 0.92f);
    private readonly Color hudPanel = new Color(0.08f, 0.08f, 0.10f, 0.94f);
    private readonly Color hudHeader = new Color(0.18f, 0.18f, 0.22f, 1f);
    private readonly Color hudInput = new Color(0.04f, 0.04f, 0.05f, 0.95f);
    private readonly Color white = new Color(0.95f, 0.95f, 0.95f, 1f);
    private readonly Color softText = new Color(0.7f, 0.75f, 0.8f, 1f);

    private const string TEXT_CHAT = "CHAT";
    private const string TEXT_MIC_ON = "MIC ON";
    private const string TEXT_MIC_OFF = "MIC OFF";
    private int soNguoiCuoi = -1;
    private int soNguoiVoice = 0;

    private Sprite TaoSpriteBoGoc(int size, int bk)
    {
        roundedTexture = new Texture2D(size, size, TextureFormat.RGBA32, false);
        roundedTexture.wrapMode = TextureWrapMode.Clamp;
        roundedTexture.filterMode = FilterMode.Bilinear;

        Color32[] px = new Color32[size * size];
        float h = size * 0.5f;

        for (int y = 0; y < size; y++)
        {
            for (int x = 0; x < size; x++)
            {
                float qx = Mathf.Abs(x + 0.5f - h) - (h - bk);
                float qy = Mathf.Abs(y + 0.5f - h) - (h - bk);
                float ox = Mathf.Max(qx, 0f), oy = Mathf.Max(qy, 0f);
                float d = Mathf.Sqrt(ox * ox + oy * oy) + Mathf.Min(Mathf.Max(qx, qy), 0f) - bk;
                byte a = (byte)(Mathf.Clamp01(0.5f - d) * 255f);
                px[y * size + x] = new Color32(255, 255, 255, a);
            }
        }

        roundedTexture.SetPixels32(px);
        roundedTexture.Apply(false, true);

        return Sprite.Create(roundedTexture, new Rect(0, 0, size, size), new Vector2(0.5f, 0.5f),
            100f, 0, SpriteMeshType.FullRect, new Vector4(bk, bk, bk, bk));
    }

    private void Start()
    {
        if (customFont != null) defaultFont = customFont;
        else
        {
            defaultFont = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
            if (defaultFont == null) defaultFont = Resources.GetBuiltinResource<Font>("Arial.ttf");
            if (defaultFont == null) defaultFont = Font.CreateDynamicFontFromOSFont("Arial", 14);
        }

        roundedSprite = TaoSpriteBoGoc(64, 14);

        micAudioSource = gameObject.AddComponent<AudioSource>();
        micAudioSource.loop = true;
        micAudioSource.playOnAwake = false;

        DamBaoVoiceRecorder();
        ChuanBiVoice();

        TaoEventSystem();
        TaoCanvas();
        phongCuoi = LauncherArgs.Room ?? string.Empty;
        CapNhatTrangThaiPhong();
        CapNhatNutMic();

        ThemTinNhanHeThong("Hệ thống Chat và Mic đã sẵn sàng!");
    }

    private void OnEnable()
    {
        TcpGameplaySync.PlayerDisconnected += HandlePlayerDisconnected;
    }

    private void OnDisable()
    {
        TcpGameplaySync.PlayerDisconnected -= HandlePlayerDisconnected;
        DangGoChat = false;
        TatMic();
    }

    private void HandlePlayerDisconnected(string eventType, string username)
    {
        if (this == null) return;
        string ten = string.IsNullOrWhiteSpace(username) ? "Một người chơi" : username.Trim();
        string loai = string.Equals(eventType, "PLAYER_LEFT", System.StringComparison.OrdinalIgnoreCase)
            ? "đã rời phòng."
            : "đã mất kết nối.";
        ThemTinNhanHeThong($"{ten} {loai}");
    }

    private static bool NhanPhimEnter()
    {
#if ENABLE_INPUT_SYSTEM && !ENABLE_LEGACY_INPUT_MANAGER
        var kb = Keyboard.current;
        return kb != null && (kb.enterKey.wasPressedThisFrame || kb.numpadEnterKey.wasPressedThisFrame);
#elif ENABLE_INPUT_SYSTEM
        var kb = Keyboard.current;
        bool newInput = kb != null && (kb.enterKey.wasPressedThisFrame || kb.numpadEnterKey.wasPressedThisFrame);
        bool oldInput = Input.GetKeyDown(KeyCode.Return) || Input.GetKeyDown(KeyCode.KeypadEnter);
        return newInput || oldInput;
#else
        return Input.GetKeyDown(KeyCode.Return) || Input.GetKeyDown(KeyCode.KeypadEnter);
#endif
    }

    private void Update()
    {
        CapNhatVoice();

        string phongHienTai = LauncherArgs.Room ?? string.Empty;
        if (!string.Equals(phongCuoi, phongHienTai, System.StringComparison.Ordinal))
        {
            phongCuoi = phongHienTai;
            lastChatMessageId = 0;
            nextChatPoll = 0f;
            CapNhatTrangThaiPhong();
        }

        if (!pollingChat && Time.unscaledTime >= nextChatPoll && !string.IsNullOrWhiteSpace(phongHienTai))
            PollChatAsync();

        bool dangMo = chatPanel != null && chatPanel.activeSelf;
        bool dangGo = dangMo && inputField != null && inputField.isFocused;
        DangGoChat = dangGo;

        if (dangGo && InputEscapeUtility.TryConsume())
        {
            ThoatKhoiFocusChat();
            return;
        }

        if (dangMo && NhanPhimEnter())
        {
            if (inputField != null && !string.IsNullOrWhiteSpace(inputField.text))
            {
                GuiTinNhan();
            }
            else if (inputField != null && !inputField.isFocused)
            {
                FocusOChat();
            }
        }
    }

    public static bool DongChatNeuDangGo()
    {
        MultiplayerAllInOne chat = FindFirstObjectByType<MultiplayerAllInOne>();
        if (chat == null || chat.chatPanel == null || !chat.chatPanel.activeSelf ||
            chat.inputField == null || !chat.inputField.isFocused)
        {
            DangGoChat = false;
            return false;
        }
        chat.ThoatKhoiFocusChat();
        return true;
    }

    private void ThoatKhoiFocusChat()
    {
        if (inputField != null) inputField.DeactivateInputField();
        if (EventSystem.current != null) EventSystem.current.SetSelectedGameObject(null);
        DangGoChat = false;
    }

    private void LateUpdate()
    {
        if (!scrollDirty || scrollRect == null || chatPanel == null || !chatPanel.activeInHierarchy) return;

        scrollDirty = false;
        LayoutRebuilder.ForceRebuildLayoutImmediate(scrollRect.content);
        scrollRect.verticalNormalizedPosition = 0f;
    }

    private void FocusOChat()
    {
        if (inputField == null) return;
        inputField.Select();
        inputField.ActivateInputField();
    }

    private void TaoEventSystem()
    {
        EventSystem[] all = FindObjectsByType<EventSystem>(FindObjectsInactive.Include, FindObjectsSortMode.None);
        if (all != null && all.Length > 0)
        {
            all[0].gameObject.SetActive(true);
            all[0].enabled = true;
            for (int i = 1; i < all.Length; i++)
                Destroy(all[i].gameObject);
            return;
        }

        GameObject obj = new GameObject("MultiplayerEventSystem");
        obj.AddComponent<EventSystem>();
#if ENABLE_INPUT_SYSTEM
        obj.AddComponent<InputSystemUIInputModule>();
#else
        obj.AddComponent<StandaloneInputModule>();
#endif
    }

    private void DamBaoVoiceRecorder()
    {
        if (voiceRecorder == null)
            voiceRecorder = FindFirstObjectByType<Recorder>();

        if (voiceRecorder != null)
        {
            voiceRecorder.RecordWhenJoined = true;
            voiceRecorder.RecordingEnabled = true;
            if (!micDangBat)
                voiceRecorder.TransmitEnabled = false;
        }
    }

    private void ChuanBiVoice()
    {
        if (voiceConn == null) voiceConn = FindFirstObjectByType<VoiceConnection>();
        if (voiceRecorder == null) voiceRecorder = FindFirstObjectByType<Recorder>();

        

        if (voiceRecorder != null)
        {
            if (Microphone.devices.Length > 0)
                voiceRecorder.MicrophoneDevice = new Photon.Voice.DeviceInfo(Microphone.devices[0]);
            voiceRecorder.RecordingEnabled = true;
            voiceRecorder.InterestGroup = 0;
            voiceRecorder.VoiceDetection = false;
        }
    }

    private bool recorderDaKhoiDong;

    private void CapNhatVoice()
    {
        if ((voiceConn == null || voiceRecorder == null || voiceConn.Client == null) && Time.unscaledTime >= nextVoiceFind)
        {
            nextVoiceFind = Time.unscaledTime + 1f;
            voiceConn = null;
            voiceRecorder = null;
            ChuanBiVoice();
        }

        if (voiceConn == null || voiceRecorder == null || voiceConn.Client == null) return;

        bool vaoPhong = voiceConn.Client.InRoom;

        CapNhatSoNguoi(vaoPhong);

        voiceRecorder.TransmitEnabled = micDangBat && vaoPhong;

        if (!micDangBat)
        {
            recorderDaKhoiDong = false;
            return;
        }

        if (vaoPhong && !recorderDaKhoiDong)
        {
            recorderDaKhoiDong = true;
            voiceRecorder.RecordingEnabled = false;
            voiceRecorder.RecordingEnabled = true;
        }

        string status = vaoPhong
            ? "Voice đã kết nối (vùng " + voiceConn.Client.CloudRegion + ")"
            : "Voice chưa vào phòng";

        if (status != voiceStatusCuoi)
        {
            voiceStatusCuoi = status;
            Debug.Log("[Voice] " + status);
            ThemTinNhanHeThong(status);
        }
    }

    private void CapNhatSoNguoi(bool vaoPhong)
    {
        if (!vaoPhong)
        {
            soNguoiCuoi = -1;
            if (soNguoiVoice != 0)
            {
                soNguoiVoice = 0;
                CapNhatTrangThaiPhong();
            }
            return;
        }

        int n = voiceConn.Client.CurrentRoom.PlayerCount;
        if (n == soNguoiCuoi) return;

        if (soNguoiCuoi >= 0)
        {
            if (n > soNguoiCuoi)
                ThemTinNhanHeThong("Có người vào phòng. Hiện có " + n + " người.");
            else
                ThemTinNhanHeThong("Có người đã rời phòng. Còn lại " + n + " người.");
        }

        soNguoiCuoi = n;
        soNguoiVoice = n;
        CapNhatTrangThaiPhong();
    }
    private void ToggleMic()
    {
        if (micDangBat)
        {
            TatMic();
            ThemTinNhanHeThong("Đã tắt MIC.");
            return;
        }

        if (Microphone.devices.Length == 0)
        {
            ThemTinNhanHeThong("Không tìm thấy thiết bị microphone nào trên máy.");
            return;
        }

        ChuanBiVoice();
        if (voiceRecorder == null || voiceConn == null)
        {
            ThemTinNhanHeThong("Thiếu Recorder hoặc VoiceConnection trong scene.");
            return;
        }

        micDangBat = true;
        voiceStatusCuoi = null;
        CapNhatNutMic();
        ThemTinNhanHeThong("Đã bật MIC: " + Microphone.devices[0]);
    }

    private void TatMic()
    {
        if (voiceRecorder != null) voiceRecorder.TransmitEnabled = false;
        micDangBat = false;
        CapNhatNutMic();
    }
    private void CapNhatNutMic()
    {
        if (micText != null) micText.text = micDangBat ? TEXT_MIC_ON : TEXT_MIC_OFF;
        if (micButton != null)
        {
            Color targetColor = micDangBat ? micActiveColor : hudGray;
            Image image = micButton.GetComponent<Image>();
            if (image != null) image.color = targetColor;

            ColorBlock colors = micButton.colors;
            colors.normalColor = targetColor;
            colors.highlightedColor = new Color(targetColor.r + 0.12f, targetColor.g + 0.12f, targetColor.b + 0.12f, targetColor.a);
            colors.pressedColor = new Color(targetColor.r - 0.1f, targetColor.g - 0.1f, targetColor.b - 0.1f, targetColor.a);
            colors.selectedColor = targetColor;
            micButton.colors = colors;
        }
    }

    private void CapNhatTrangThaiPhong()
    {
        if (roomStatusText == null) return;

        string trangThai = !string.IsNullOrWhiteSpace(LauncherArgs.Room)
            ? "TCP ROOM: " + LauncherArgs.Room + (soNguoiVoice > 0 ? "  |  " + soNguoiVoice + " người" : "")
            : "SOLO";

        if (trangThai == trangThaiCuoi) return;

        trangThaiCuoi = trangThai;
        roomStatusText.text = trangThai;
    }

    private void TaoCanvas()
    {
        GameObject obj = new GameObject("MultiplayerOverlay", typeof(RectTransform), typeof(Canvas), typeof(CanvasScaler), typeof(GraphicRaycaster));
        canvas = obj.GetComponent<Canvas>();
        canvas.renderMode = RenderMode.ScreenSpaceOverlay;
        canvas.sortingOrder = 5000;

        CanvasScaler scaler = obj.GetComponent<CanvasScaler>();
        scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
        scaler.referenceResolution = new Vector2(1920, 1080);
        scaler.matchWidthOrHeight = 0.5f;

        TaoNutMic(new Vector2(96, 20));
        TaoNutChat(new Vector2(176, 20));

        TaoKhungChat();
    }

    private void TaoNutChat(Vector2 position)
    {
        chatButton = TaoIconButton(TEXT_CHAT, position, new Vector2(70, 40), hudGray, canvas.transform, 15, Vector2.zero);
        chatButtonText = chatButton.GetComponentInChildren<Text>();

        notifBadge = TaoPanelCon("NotifBadge", chatButton.transform, new Vector2(1, 1), new Vector2(1, 1), new Vector2(0.5f, 0.5f), new Vector2(-5, -5), new Vector2(22, 22), new Color(0.9f, 0.2f, 0.2f, 1f));
        notifBadge.GetComponent<Image>().raycastTarget = false;
        notifText = TaoText(notifBadge.transform, "0", 12, Vector2.zero, Vector2.zero, TextAnchor.MiddleCenter);
        Stretch(notifText.rectTransform, 0, 0, 0, 0);
        notifText.fontStyle = FontStyle.Bold;
        notifBadge.SetActive(false);

        chatButton.onClick.AddListener(() =>
        {
            if (chatPanel == null) return;
            bool show = !chatPanel.activeSelf;
            chatPanel.SetActive(show);

            if (show)
            {
                if (historyDirty) LamMoiLichSu();
                else CapNhatScroll();

                FocusOChat();

                unreadCount = 0;
                if (notifBadge != null) notifBadge.SetActive(false);
            }
            else
            {
                DangGoChat = false;
            }
        });
    }

    private void TaoNutMic(Vector2 position)
    {
        micButton = TaoIconButton(TEXT_MIC_OFF, position, new Vector2(70, 40), hudGray, canvas.transform, 14, Vector2.zero);
        micText = micButton.GetComponentInChildren<Text>();
        micButton.onClick.AddListener(ToggleMic);
    }

    private void TaoKhungChat()
    {
        chatPanel = TaoPanel("ChatPanel", new Vector2(96, 70), new Vector2(360, 280), hudPanel, Vector2.zero);

        GameObject header = TaoPanelCon("Header", chatPanel.transform, new Vector2(0, 1), new Vector2(1, 1), new Vector2(0.5f, 1), new Vector2(0, 0), new Vector2(0, 38), hudHeader);

        Text title = TaoText(header.transform, "PHÒNG CHAT", 14, Vector2.zero, Vector2.zero, TextAnchor.MiddleCenter);
        Stretch(title.rectTransform, 0, 0, 0, 10);
        title.fontStyle = FontStyle.Bold;

        roomStatusText = TaoText(header.transform, "CHƯA KẾT NỐI", 11, new Vector2(0, -20), new Vector2(360, 18), TextAnchor.MiddleCenter);
        roomStatusText.color = softText;

        GameObject viewport = new GameObject("ChatViewport", typeof(RectTransform), typeof(RectMask2D));
        viewport.transform.SetParent(chatPanel.transform, false);
        RectTransform viewportRect = viewport.GetComponent<RectTransform>();
        viewportRect.anchorMin = new Vector2(0, 0);
        viewportRect.anchorMax = new Vector2(1, 1);
        viewportRect.offsetMin = new Vector2(10, 52);
        viewportRect.offsetMax = new Vector2(-10, -42);

        GameObject scrollObj = new GameObject("ChatScroll", typeof(RectTransform), typeof(ScrollRect));
        scrollObj.transform.SetParent(viewport.transform, false);
        Stretch(scrollObj.GetComponent<RectTransform>(), 0, 0, 0, 0);
        Image scrollHit = scrollObj.AddComponent<Image>();
        scrollHit.color = new Color(0f, 0f, 0f, 0f);
        scrollHit.raycastTarget = true;
        scrollRect = scrollObj.GetComponent<ScrollRect>();
        scrollRect.horizontal = false;
        scrollRect.vertical = true;
        scrollRect.movementType = ScrollRect.MovementType.Clamped;
        scrollRect.scrollSensitivity = 35f;
        scrollRect.viewport = viewportRect;

        GameObject content = new GameObject("Content", typeof(RectTransform), typeof(ContentSizeFitter));
        content.transform.SetParent(scrollObj.transform, false);
        RectTransform contentRect = content.GetComponent<RectTransform>();
        contentRect.anchorMin = new Vector2(0, 1);
        contentRect.anchorMax = new Vector2(1, 1);
        contentRect.pivot = new Vector2(0.5f, 1);
        contentRect.anchoredPosition = Vector2.zero;
        contentRect.sizeDelta = new Vector2(0, 0);
        content.GetComponent<ContentSizeFitter>().verticalFit = ContentSizeFitter.FitMode.PreferredSize;
        VerticalLayoutGroup vlg = content.AddComponent<VerticalLayoutGroup>();
        vlg.childControlWidth = true;
        vlg.childControlHeight = true;
        vlg.childForceExpandWidth = true;
        vlg.childForceExpandHeight = false;

        GameObject history = new GameObject("HistoryText", typeof(RectTransform), typeof(Text));
        history.transform.SetParent(content.transform, false);
        RectTransform historyRect = history.GetComponent<RectTransform>();
        historyRect.anchorMin = new Vector2(0, 1);
        historyRect.anchorMax = new Vector2(1, 1);
        historyRect.pivot = new Vector2(0.5f, 1);
        historyRect.anchoredPosition = Vector2.zero;
        historyRect.sizeDelta = new Vector2(0, 0);

        historyText = history.GetComponent<Text>();
        historyText.font = defaultFont;
        historyText.fontSize = 15;
        historyText.color = white;
        historyText.alignment = TextAnchor.UpperLeft;
        historyText.horizontalOverflow = HorizontalWrapMode.Wrap;
        historyText.verticalOverflow = VerticalWrapMode.Overflow;
        historyText.supportRichText = true;
        historyText.lineSpacing = 1.2f;
        historyText.raycastTarget = false;
        
        scrollRect.content = contentRect;

        GameObject inputBg = TaoPanelCon("InputBackground", chatPanel.transform, new Vector2(0, 0), new Vector2(1, 0), new Vector2(0.5f, 0), new Vector2(0, 8), new Vector2(-75, 38), hudInput);
        inputBg.GetComponent<Image>().raycastTarget = true;

        inputField = inputBg.AddComponent<InputField>();
        inputField.lineType = InputField.LineType.SingleLine;

        inputField.customCaretColor = true;
        inputField.caretColor = Color.white;
        inputField.caretWidth = 3;
        inputField.caretBlinkRate = 0.85f;
        inputField.selectionColor = new Color(1f, 1f, 1f, 0.25f);

        Text inputText = TaoText(inputBg.transform, "", 14, new Vector2(10, 0), Vector2.zero, TextAnchor.MiddleLeft);
        Stretch(inputText.rectTransform, 10, 0, -10, 0);

        Text placeholder = TaoText(inputBg.transform, "Nhập tin nhắn...", 14, new Vector2(10, 0), Vector2.zero, TextAnchor.MiddleLeft);
        Stretch(placeholder.rectTransform, 10, 0, -10, 0);
        placeholder.color = softText;

        inputField.textComponent = inputText;
        inputField.placeholder = placeholder;

        inputField.onEndEdit.AddListener((text) =>
        {
            if (NhanPhimEnter() && !string.IsNullOrWhiteSpace(text))
                GuiTinNhan();
        });

        Button sendButton = TaoIconButton("GỬI", new Vector2(-8, 8), new Vector2(55, 38), hudHeader, chatPanel.transform, 13, new Vector2(1, 0));
        sendButton.onClick.AddListener(GuiTinNhan);

        chatPanel.SetActive(moSanKhungChatKhiVaoGame);
    }

    private void GuiTinNhan()
    {
        if (sendingChat || inputField == null || string.IsNullOrWhiteSpace(inputField.text)) return;

        string msg = inputField.text.Trim();
        if (msg.Length > 120) msg = msg.Substring(0, 120);
        inputField.text = "";
        FocusOChat();

        if (msg == "/echo")
        {
            if (voiceRecorder == null) ChuanBiVoice();
            if (voiceRecorder != null)
            {
                voiceRecorder.DebugEchoMode = !voiceRecorder.DebugEchoMode;
                ThemTinNhanHeThong("Echo " + (voiceRecorder.DebugEchoMode ? "BẬT" : "TẮT"));
            }
            else
            {
                ThemTinNhanHeThong("Không tìm thấy Recorder.");
            }
            return;
        }

        string room = LauncherArgs.Room;
        if (string.IsNullOrWhiteSpace(room))
        {
            string tenHienThi = string.IsNullOrWhiteSpace(LauncherArgs.User) ? "Bạn" : LauncherArgs.User;
            ThemTinNhan(tenHienThi, msg, false);
            return;
        }

        _ = SendChatAsync(room, msg);
    }

    private async Task SendChatAsync(string roomId, string message)
    {
        sendingChat = true;
        try
        {
            if (!ServerClient.Ready)
                await ServerClient.ConnectAsync();

            Resp response = await ServerClient.CallAsync(new Req
            {
                command = "CHAT_SEND",
                roomId = roomId,
                chatMessage = message
            });

            if (this == null) return;

            if (response == null || !response.success)
            {
                string loi = response != null && !string.IsNullOrWhiteSpace(response.message)
                    ? response.message
                    : (!string.IsNullOrWhiteSpace(ServerClient.LastConnectionError) ? ServerClient.LastConnectionError : "Chat send failed.");
                ThemTinNhanHeThong(loi);
            }
            else
            {
                nextChatPoll = 0f;
            }
        }
        catch (System.Exception ex)
        {
            Debug.LogWarning("[TCP chat] " + ex.GetType().Name + ": " + ex.Message);
            if (this != null) ThemTinNhanHeThong("Chat send failed.");
        }
        finally
        {
            sendingChat = false;
        }
    }

    private async void PollChatAsync()
    {
        pollingChat = true;
        nextChatPoll = Time.unscaledTime + CHAT_POLL_INTERVAL;
        string roomId = (LauncherArgs.Room ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(roomId))
        {
            pollingChat = false;
            return;
        }

        try
        {
            if (!ServerClient.Ready)
                await ServerClient.ConnectAsync();

            Resp response = await ServerClient.CallAsync(new Req
            {
                command = "CHAT_POLL",
                roomId = roomId,
                afterMessageId = lastChatMessageId
            });
            if (this == null || response == null || !response.success || response.chatMessages == null)
                return;

            bool coTinMoi = false;
            foreach (RoomChatMessageDto message in response.chatMessages)
            {
                if (message == null || message.messageId <= lastChatMessageId)
                    continue;
                lastChatMessageId = message.messageId;
                ThemTinNhan(message.username, message.message, false);
                coTinMoi = true;
            }

            if (coTinMoi && chatPanel != null && chatPanel.activeSelf)
                CapNhatScroll();
        }
        catch (System.Exception ex)
        {
            Debug.LogWarning("[TCP chat] " + ex.GetType().Name);
        }
        finally
        {
            pollingChat = false;
        }
    }

    private void ThemTinNhanHeThong(string message) => ThemTinNhan("HỆ THỐNG", message, true);

    private void ThemTinNhan(string playerName, string message, bool systemMessage)
    {
        playerName = (playerName ?? "Player").Replace("\n", " ").Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;");
        message = (message ?? "").Replace("\n", " ").Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;");

        string line = systemMessage
            ? $"<color=#AAAAAA><i>● {playerName}: {message}</i></color>"
            : $"<color=#FFD54F><b>{playerName}:</b></color> {message}";

        messages.Add(line);
        if (messages.Count > MAX_MESSAGES) messages.RemoveAt(0);

        if (chatPanel != null && chatPanel.activeSelf) LamMoiLichSu();
        else historyDirty = true;

        if (!systemMessage && chatPanel != null && !chatPanel.activeSelf)
        {
            unreadCount++;
            if (notifBadge != null)
            {
                notifBadge.SetActive(true);
                notifText.text = unreadCount > 99 ? "99+" : unreadCount.ToString();
            }
        }
    }

    private void LamMoiLichSu()
    {
        historyDirty = false;
        if (historyText == null) return;

        historyText.text = string.Join("\n", messages);
        scrollDirty = true;
    }

    private void CapNhatScroll()
    {
        scrollDirty = true;
    }

    private Button TaoIconButton(string textVal, Vector2 position, Vector2 size, Color color, Transform parent, int fontSize, Vector2 anchorPivot)
    {
        GameObject obj = new GameObject("IconButton", typeof(RectTransform), typeof(Image), typeof(Button));
        obj.transform.SetParent(parent, false);
        RectTransform rect = obj.GetComponent<RectTransform>();
        rect.anchorMin = rect.anchorMax = rect.pivot = anchorPivot;
        rect.anchoredPosition = position;
        rect.sizeDelta = size;

        Image image = obj.GetComponent<Image>();
        image.color = color;
        if (roundedSprite != null) { image.sprite = roundedSprite; image.type = Image.Type.Sliced; }

        Button button = obj.GetComponent<Button>();
        button.targetGraphic = image;

        ColorBlock colors = button.colors;
        colors.normalColor = color;
        colors.highlightedColor = new Color(color.r + 0.12f, color.g + 0.12f, color.b + 0.12f, color.a);
        colors.pressedColor = new Color(color.r - 0.1f, color.g - 0.1f, color.b - 0.1f, color.a);
        colors.selectedColor = color;
        button.colors = colors;

        Text text = TaoText(obj.transform, textVal, fontSize, Vector2.zero, Vector2.zero, TextAnchor.MiddleCenter);
        Stretch(text.rectTransform, 0, 0, 0, 0);
        text.fontStyle = FontStyle.Bold;

        return button;
    }

    private Text TaoText(Transform parent, string value, int size, Vector2 position, Vector2 dimensions, TextAnchor alignment)
    {
        GameObject obj = new GameObject("Text", typeof(RectTransform), typeof(Text));
        obj.transform.SetParent(parent, false);
        RectTransform rect = obj.GetComponent<RectTransform>();
        rect.anchorMin = rect.anchorMax = rect.pivot = new Vector2(0, 1);
        rect.anchoredPosition = position;
        rect.sizeDelta = dimensions;

        Text txt = obj.GetComponent<Text>();
        txt.font = defaultFont;
        txt.text = value;
        txt.fontSize = size;
        txt.color = white;
        txt.alignment = alignment;
        txt.supportRichText = true;
        txt.raycastTarget = false;
        return txt;
    }

    private GameObject TaoPanel(string name, Vector2 position, Vector2 size, Color color, Vector2 anchorPivot)
    {
        GameObject obj = new GameObject(name, typeof(RectTransform), typeof(Image));
        obj.transform.SetParent(canvas.transform, false);
        RectTransform rect = obj.GetComponent<RectTransform>();
        rect.anchorMin = rect.anchorMax = rect.pivot = anchorPivot;
        rect.anchoredPosition = position;
        rect.sizeDelta = size;

        Image image = obj.GetComponent<Image>();
        image.color = color;
        image.raycastTarget = false;
        if (roundedSprite != null) { image.sprite = roundedSprite; image.type = Image.Type.Sliced; }
        return obj;
    }

    private GameObject TaoPanelCon(string name, Transform parent, Vector2 anchorMin, Vector2 anchorMax, Vector2 pivot, Vector2 position, Vector2 size, Color color)
    {
        GameObject obj = new GameObject(name, typeof(RectTransform), typeof(Image));
        obj.transform.SetParent(parent, false);
        RectTransform rect = obj.GetComponent<RectTransform>();
        rect.anchorMin = anchorMin;
        rect.anchorMax = anchorMax;
        rect.pivot = pivot;
        rect.anchoredPosition = position;
        rect.sizeDelta = size;

        Image image = obj.GetComponent<Image>();
        image.color = color;
        image.raycastTarget = false;
        if (roundedSprite != null) { image.sprite = roundedSprite; image.type = Image.Type.Sliced; }
        return obj;
    }

    private void Stretch(RectTransform rect, float left, float bottom, float right, float top)
    {
        rect.anchorMin = Vector2.zero;
        rect.anchorMax = Vector2.one;
        rect.offsetMin = new Vector2(left, bottom);
        rect.offsetMax = new Vector2(right, top);
        rect.pivot = new Vector2(0.5f, 0.5f);
    }

    private void OnDestroy()
    {
        DangGoChat = false;
        TatMic();
        if (roundedSprite != null) Destroy(roundedSprite);
        if (roundedTexture != null) Destroy(roundedTexture);
    }
}