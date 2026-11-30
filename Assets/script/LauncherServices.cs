using System.Collections.Generic;
using System.Threading.Tasks;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.SceneManagement;
using UnityEngine.UI;

#if ENABLE_INPUT_SYSTEM
using UnityEngine.InputSystem;
#endif

// Boot tạo 1 object chứa 2 component này (DontDestroyOnLoad), chỉ khi chạy từ launcher.

public class ServerHeartbeat : MonoBehaviour
{
    private const float IntervalSeconds = 2.5f;
    private const int MaxMissedPongs = 4;
    private const float MinDisconnectSeconds = 10f;

    private float nextPing;
    private bool pending;
    private int missedPongs;
    private bool connectionLost;
    private float showLostNoticeUntil;
    private float lastPongAt;

    private void Awake()
    {
        lastPongAt = Time.unscaledTime;
    }

    private void Update()
    {
        if (connectionLost || !ServerClient.Ready) return;
        if (missedPongs >= MaxMissedPongs && Time.unscaledTime - lastPongAt >= MinDisconnectSeconds)
        {
            HandleConnectionLost();
            return;
        }
        if (Time.unscaledTime < nextPing) return;
        nextPing = Time.unscaledTime + IntervalSeconds;
        if (pending)
        {
            missedPongs++;
            return;
        }

        pending = true;
        _ = PingAsync();
    }

    private async Task PingAsync()
    {
        long sentAtMs = System.DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        try
        {
            Resp response = await ServerClient.CallAsync(new Req
            {
                command = "PING",
                clientTimestampMs = sentAtMs
            });
            long receivedAtMs = System.DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            if (response == null || !response.success || response.message != "PONG")
            {
                missedPongs++;
                Debug.LogWarning("[ServerHeartbeat] Server did not acknowledge PING.");
                return;
            }

            if (response.serverTimestampMs > 0)
                ClockSync.AddSample(sentAtMs, receivedAtMs, response.serverTimestampMs);
            lastPongAt = Time.unscaledTime;
            missedPongs = 0;
        }
        catch (System.Exception ex)
        {
            Debug.LogWarning("[ServerHeartbeat] " + ex.Message);
            missedPongs++;
        }
        finally
        {
            pending = false;
        }
    }

    private void HandleConnectionLost()
    {
        if (connectionLost)
            return;

        connectionLost = true;
        showLostNoticeUntil = Time.unscaledTime + 5f;
        Debug.LogError("[ServerHeartbeat] Lost connection after missed PONG responses. Returning to menu.");
        ServerClient.Close();
        NetClient.GetOrCreate().CloseGameplayStream();
        LauncherArgs.Room = string.Empty;
        LauncherArgs.RoomMap = string.Empty;
        LauncherArgs.SpawnIndex = 0;
        LauncherArgs.IsRoomHost = false;
        LauncherArgs.IsSpectating = false;
        LauncherArgs.Mode = "menu";
        if (Application.CanStreamedLevelBeLoaded(SceneNames.Menu))
            SceneManager.LoadScene(SceneNames.Menu);
    }

    private void OnGUI()
    {
        if (Time.unscaledTime >= showLostNoticeUntil)
            return;

        float width = Mathf.Min(Screen.width - 40f, 600f);
        Rect notice = new Rect((Screen.width - width) * 0.5f, 20f, width, 54f);
        GUI.Box(notice, "Connection lost. Returning to menu.");
    }
}

// Chủ phòng báo trạng thái phòng lên server (mỗi khi đổi, và định kỳ để giữ phòng còn sống).
public class RoomReporter : MonoBehaviour
{
    private const float ReportIntervalSeconds = 6f;
    private float nextReportAt;
    private bool reportPending;
    private string lastReportedScene = string.Empty;
    private bool lastReportedReady;

    private async void Update()
    {
        if (reportPending || !ServerClient.Ready || string.IsNullOrWhiteSpace(LauncherArgs.Room))
            return;

        string currentScene = SceneManager.GetActiveScene().name;
        bool currentReady = SelectManager.RoomSelectionConfirmed;
        bool stateChanged = !string.Equals(lastReportedScene, currentScene, System.StringComparison.Ordinal)
            || lastReportedReady != currentReady;

        if (!stateChanged && Time.unscaledTime < nextReportAt)
            return;

        nextReportAt = Time.unscaledTime + ReportIntervalSeconds;
        reportPending = true;
        try
        {
            Resp response = await ServerClient.CallAsync(new Req
            {
                command = "ROOM_SCENE",
                sceneName = currentScene,
                isReady = currentReady
            });
            if (response != null && response.success)
            {
                lastReportedScene = currentScene;
                lastReportedReady = currentReady;
            }
            else
            {
                Debug.LogWarning("[RoomReporter] Scene readiness was not accepted by the server.");
            }
        }
        catch (System.Exception ex)
        {
            Debug.LogWarning("[RoomReporter] " + ex.GetType().Name);
        }
        finally
        {
            reportPending = false;
        }
    }
}

// Nhận lời mời + làm mới kho/xu bằng 1 lệnh LAYTRANGTHAI. Tần suất hỏi tùy theo người chơi đang làm gì.
public class InviteListener : MonoBehaviour
{
    public string sceneLobby = SceneNames.Lobby;

    private const float POLL_NGOAI_PHONG = 4f;    // đang ở menu: cần thấy lời mời nhanh
    private const float POLL_TRONG_PHONG = 10f;   // đang chờ trong phòng
    private const float POLL_DANG_DUA = 30f;      // đang trong scene đua

    private float nextPoll;
    private bool polling;
    private readonly Queue<InviteDto> queue = new Queue<InviteDto>();
    private InviteDto current;
    private float shownAt;

    private void Awake()
    {
        SceneManager.sceneLoaded += OnSceneLoaded;
    }

    private void OnDestroy()
    {
        SceneManager.sceneLoaded -= OnSceneLoaded;
    }

    // Vào scene Lobby thì tự dựng ô "mời bạn bằng ID"
    private void OnSceneLoaded(Scene s, LoadSceneMode m)
    {
        if (s.name == SceneNames.Lobby && FindFirstObjectByType<LobbyInviteUI>() == null)
            new GameObject("LobbyInviteUI").AddComponent<LobbyInviteUI>();

        nextPoll = 0f;   // đổi scene: hỏi lại ngay để xu/kho cập nhật
    }

    private static float KhoangPoll()
    {
        if (SceneNames.IsRaceMap(SceneManager.GetActiveScene().name))
            return POLL_DANG_DUA;
        if (string.IsNullOrWhiteSpace(LauncherArgs.Room))
            return POLL_NGOAI_PHONG;
        return POLL_TRONG_PHONG;
    }

    private async void PollAsync()
    {
        polling = true;
        try
        {
            // 1 request: kho/xu (tự cập nhật ServerClient.Cache) + lời mời mới (chỉ khi chưa ở trong phòng)
            Resp r = await ServerClient.LayTrangThai(!string.IsNullOrWhiteSpace(LauncherArgs.Room));
            if (r != null && r.success && r.invites != null)
                foreach (InviteDto i in r.invites)
                    if (i != null) queue.Enqueue(i);
        }
        catch (System.Exception ex)
        {
            Debug.LogWarning("[InviteListener] " + ex.GetType().Name);
        }
        finally { polling = false; }
    }

    private void Update()
    {
        if (!ServerClient.Ready) return;

        if (!polling && Time.unscaledTime >= nextPoll)
        {
            nextPoll = Time.unscaledTime + KhoangPoll();
            PollAsync();
        }

        if (current == null && queue.Count > 0 && string.IsNullOrWhiteSpace(LauncherArgs.Room))
        {
            current = queue.Dequeue();
            shownAt = Time.unscaledTime;
        }

        if (current != null && (!string.IsNullOrWhiteSpace(LauncherArgs.Room) || Time.unscaledTime - shownAt > 25f))
            current = null;
    }

    private void Join(string code)
    {
        current = null;
        LobbyManager lm = FindFirstObjectByType<LobbyManager>();
        if (lm != null)
        {
            lm.VaoPhongTheoMa(code);
        }
        else
        {
            LauncherArgs.Mode = "multiplayer";
            LauncherArgs.Room = code;
            if (Application.CanStreamedLevelBeLoaded(sceneLobby))
                SceneManager.LoadScene(sceneLobby);
        }
    }

    private void OnGUI()
    {
        if (current == null) return;

        float s = Screen.height / 1080f;
        GUI.matrix = Matrix4x4.Scale(new Vector3(s, s, 1f));
        float w = Screen.width / s;

        Rect box = new Rect(w / 2f - 280f, 40f, 560f, 150f);
        GUI.Box(box, GUIContent.none);

        GUIStyle label = new GUIStyle(GUI.skin.label) { fontSize = 26, alignment = TextAnchor.MiddleCenter, wordWrap = true };
        label.normal.textColor = Color.white;
        GUI.Label(new Rect(box.x + 10f, box.y + 8f, box.width - 20f, 70f),
            Txt.InvitedYou(current.fromName, current.roomCode), label);

        GUIStyle btn = new GUIStyle(GUI.skin.button) { fontSize = 24 };
        if (GUI.Button(new Rect(box.x + 40f, box.y + 88f, 220f, 46f), Txt.BtnJoin, btn)) Join(current.roomCode);
        if (GUI.Button(new Rect(box.x + 300f, box.y + 88f, 220f, 46f), Txt.BtnDismiss, btn)) current = null;
    }
}

// Không còn ô nhập riêng: ô trắng của LobbyManager được dùng chung.
//  - Chưa vào phòng : ô trắng nhập mã phòng (CREATE / JOIN).
//  - Đã vào phòng   : ô trắng thu hẹp lại, nút INVITE (màu đen) nằm bên phải, tiêu đề + chip ở phía trên.
public class LobbyInviteUI : MonoBehaviour
{
    private static readonly Color MAU_NUT = new Color(0.08f, 0.08f, 0.08f, 0.95f);
    private static readonly Vector2 DO_LECH = Vector2.zero;   // dời cả khối tiêu đề/chip/nút nếu cần
    private const float KHOANG = 12f;
    private const float CAO_CHIP = 40f;
    private const int SO_CHIP = 5;

    private GameObject root;
    private RectTransform rootRt;
    private LobbyManager lm;
    private TMP_InputField input;        // chính là ô trắng của LobbyManager
    private RectTransform inputRt;
    private TMP_Text placeholderText;
    private TMP_Text title;
    private TMP_Text status;
    private Button btnInvite;
    private readonly Button[] chips = new Button[SO_CHIP];
    private readonly TMP_Text[] chipLabels = new TMP_Text[SO_CHIP];
    private readonly List<string> recent = new List<string>();
    private bool sending;
    private bool inviteMode;

    // trạng thái gốc của ô trắng để trả lại khi rời phòng
    private float rongTong;              // chiều rộng gốc của ô trắng (= ô nhập + nút INVITE), đơn vị canvas
    private float goc_Rong;              // chiều rộng gốc (đơn vị local của ô trắng)
    private Vector3 goc_Goc;             // góc dưới-trái gốc (world)
    private string goc_Placeholder;
    private int goc_GioiHan;

    // Rect của hình nền trắng (nếu khác object gốc) để đo cho đúng phần nhìn thấy
    private RectTransform Vis => input != null && input.targetGraphic != null ? input.targetGraphic.rectTransform : inputRt;

    // lưu cấu hình chữ gốc để trả lại khi rời phòng
    private struct CauHinhChu { public bool auto; public float min, max; }
    private CauHinhChu gocChu, gocPh;

    private static CauHinhChu BatTuCoChu(TMP_Text t)
    {
        CauHinhChu cu = new CauHinhChu();
        if (t == null) return cu;
        cu.auto = t.enableAutoSizing; cu.min = t.fontSizeMin; cu.max = t.fontSizeMax;
        float size = t.fontSize;
        t.enableAutoSizing = true;
        t.fontSizeMax = size;
        t.fontSizeMin = Mathf.Max(10f, size * 0.35f);
        return cu;
    }

    private static void TraCoChu(TMP_Text t, CauHinhChu cu)
    {
        if (t == null) return;
        t.enableAutoSizing = cu.auto; t.fontSizeMin = cu.min; t.fontSizeMax = cu.max;
    }

    private string KeyRecent => $"{LauncherArgs.User}_RecentInvites";

    private void Update()
    {
        bool inRoom = !string.IsNullOrWhiteSpace(LauncherArgs.Room);
        bool inLobby = SceneManager.GetActiveScene().name.IndexOf("lobby", System.StringComparison.OrdinalIgnoreCase) >= 0;
        bool shouldShow = inRoom && inLobby;
        if (shouldShow == inviteMode) return;

        if (shouldShow && root == null && !Build()) return;

        inviteMode = shouldShow;
        if (root != null) root.SetActive(shouldShow);
        ApplyMode(shouldShow);
    }

    // Giữ lại cho code cũ gọi (LobbyManager)
    public void HideForStart()
    {
        if (root != null) root.SetActive(false);
    }

    // Tạo các thành phần (vị trí/kích thước đặt sau ở DatLayout, theo đúng ô trắng)
    private bool Build()
    {
        Canvas canvas = FindFirstObjectByType<Canvas>();
        lm = FindFirstObjectByType<LobbyManager>();
        input = lm != null ? lm.RoomInput : null;
        if (canvas == null || input == null) return false;
        inputRt = input.GetComponent<RectTransform>();
        placeholderText = input.placeholder as TMP_Text;

        root = new GameObject("InvitePanel", typeof(RectTransform));
        root.transform.SetParent(canvas.rootCanvas.transform, false);
        rootRt = root.GetComponent<RectTransform>();
        rootRt.anchorMin = rootRt.anchorMax = new Vector2(0.5f, 0.5f);
        rootRt.pivot = Vector2.zero;

        for (int i = 0; i < SO_CHIP; i++)
        {
            Button b = MakeButton(root.transform, "Recent" + i, "", 22, new Color(0.25f, 0.25f, 0.28f, 0.95f), out chipLabels[i]);
            Place(b.GetComponent<RectTransform>(), 0f, 0f, 10f, CAO_CHIP);
            int idx = i;
            b.onClick.AddListener(() => { if (idx < recent.Count) SendInvite(recent[idx]); });
            chips[i] = b;
        }

        title = MakeText(root.transform, "Title", Txt.InviteTitle, 24, FontStyles.Bold, Color.white, TextAlignmentOptions.MidlineLeft);
        status = MakeText(root.transform, "Status", "", 20, FontStyles.Normal, new Color(1f, 0.85f, 0.25f), TextAlignmentOptions.MidlineRight);

        // Nút INVITE (đen), copy sprite + font từ nút CREATE ROOM cho đồng bộ
        TMP_Text btnLabel;
        btnInvite = MakeButton(root.transform, "InviteButton", Txt.BtnInvite, 32, MAU_NUT, out btnLabel);
        btnInvite.onClick.AddListener(() => SendInvite(input.text));

        GameObject createObj = lm.CreateButtonObject;
        if (createObj != null)
        {
            Image refBtn = createObj.GetComponent<Image>();
            Image img = btnInvite.targetGraphic as Image;
            if (refBtn != null && img != null)
            {
                img.sprite = refBtn.sprite;
                img.type = refBtn.type;
            }
            TMP_Text refLabel = createObj.GetComponentInChildren<TMP_Text>(true);
            if (refLabel != null)
            {
                btnLabel.font = refLabel.font;
                btnLabel.color = refLabel.color;
            }
        }

        if (input.GetComponent<InviteInputClipboard>() == null)
            input.gameObject.AddComponent<InviteInputClipboard>().input = input;

        LoadRecent();
        RefreshChips();
        return true;
    }

    // Đặt mọi thứ theo góc/kích thước THỰC của ô trắng (đo bằng world corners) nên không bị lệch
    private void DatLayout()
    {
        Vector3[] c = new Vector3[4];
        Vis.GetWorldCorners(c);
        Vector3 sc = root.transform.lossyScale;
        if (sc.x <= 0f || sc.y <= 0f) return;

        float w = (c[2].x - c[0].x) / sc.x;
        float h = (c[2].y - c[0].y) / sc.y;
        float rongNut = Mathf.Max(60f, rongTong - w - KHOANG);
        float yTieuDe = h + 8f;
        float yChip = yTieuDe + 34f + 6f;

        rootRt.sizeDelta = new Vector2(rongTong, yChip + CAO_CHIP);
        rootRt.position = c[0];
        rootRt.anchoredPosition += DO_LECH;

        Place(btnInvite.GetComponent<RectTransform>(), w + KHOANG, 0f, rongNut, h);
        Place(title.rectTransform, 0f, yTieuDe, 320f, 34f);
        Place(status.rectTransform, 330f, yTieuDe, Mathf.Max(10f, rongTong - 330f), 34f);

        float rongChip = (rongTong - (SO_CHIP - 1) * 8f) / SO_CHIP;
        for (int i = 0; i < SO_CHIP; i++)
            Place(chips[i].GetComponent<RectTransform>(), i * (rongChip + 8f), yChip, rongChip, CAO_CHIP);
    }

    // Kéo góc dưới-trái của ô trắng về đúng điểm world cho trước (không phụ thuộc anchor/pivot)
    private void DuaVeGoc(Vector3 goc)
    {
        Vector3[] c = new Vector3[4];
        Vis.GetWorldCorners(c);
        inputRt.position += goc - c[0];
    }

    // Chuyển ô trắng giữa 2 chế độ: nhập mã phòng <-> nhập ID mời
    private void ApplyMode(bool invite)
    {
        if (input == null || inputRt == null) return;

        if (invite)
        {
            Vector3[] c = new Vector3[4];
            Vis.GetWorldCorners(c);
            goc_Goc = c[0];
            goc_Rong = inputRt.rect.width;
            Vector3 sc = root.transform.lossyScale;
            rongTong = sc.x > 0f ? (c[2].x - c[0].x) / sc.x : 640f;

            goc_GioiHan = input.characterLimit;
            goc_Placeholder = placeholderText != null ? placeholderText.text : string.Empty;

            // thu hẹp ô trắng, giữ nguyên góc dưới-trái, chừa chỗ cho nút INVITE
            float rongNut = rongTong * 0.3f;
            float rongO = (rongTong - rongNut - KHOANG) * sc.x / inputRt.lossyScale.x;
            inputRt.SetSizeWithCurrentAnchors(RectTransform.Axis.Horizontal, rongO);
            DuaVeGoc(goc_Goc);

            input.text = string.Empty;
            input.characterLimit = 20;
            if (placeholderText != null) placeholderText.text = Txt.InvitePlaceholder;
            gocChu = BatTuCoChu(input.textComponent);   // ô thu hẹp: chữ tự nhỏ lại thay vì bị cắt
            gocPh = BatTuCoChu(placeholderText);
            input.onSubmit.AddListener(OnSubmitInvite);

            DatLayout();
        }
        else
        {
            input.onSubmit.RemoveListener(OnSubmitInvite);
            inputRt.SetSizeWithCurrentAnchors(RectTransform.Axis.Horizontal, goc_Rong);
            DuaVeGoc(goc_Goc);

            input.text = string.Empty;
            input.characterLimit = goc_GioiHan;
            if (placeholderText != null) placeholderText.text = goc_Placeholder;
            TraCoChu(input.textComponent, gocChu);
            TraCoChu(placeholderText, gocPh);
        }
    }

    private void OnSubmitInvite(string value)
    {
        SendInvite(value);
    }

    private async void SendInvite(string key)
    {
        if (string.IsNullOrWhiteSpace(LauncherArgs.Room) || sending || input == null) return;
        key = (key ?? "").Trim();
        if (key.Length == 0) return;

        sending = true;
        if (status != null) status.text = Txt.Sending;
        Resp r = await ServerClient.CallAsync(new Req { command = "MOIBAN", targetId = key, roomId = LauncherArgs.Room });
        sending = false;
        if (this == null) return;

        if (status != null) status.text = r == null ? Txt.NoServer : r.message;
        if (r != null && r.success)
        {
            input.text = "";
            AddRecent(key);
            RefreshChips();
        }
    }

    // ---------------- người mời gần nhất ----------------
    private void LoadRecent()
    {
        recent.Clear();
        string raw = PlayerPrefs.GetString(KeyRecent, "");
        foreach (string s in raw.Split('|'))
            if (s.Length > 0 && recent.Count < SO_CHIP) recent.Add(s);
    }

    private void AddRecent(string key)
    {
        key = key.Replace("|", "");
        recent.RemoveAll(x => string.Equals(x, key, System.StringComparison.OrdinalIgnoreCase));
        recent.Insert(0, key);
        if (recent.Count > SO_CHIP) recent.RemoveRange(SO_CHIP, recent.Count - SO_CHIP);

        PlayerPrefs.SetString(KeyRecent, string.Join("|", recent));
        PlayerPrefs.Save();
    }

    private void RefreshChips()
    {
        for (int i = 0; i < SO_CHIP; i++)
        {
            if (chips[i] == null) continue;
            bool co = i < recent.Count;
            chips[i].gameObject.SetActive(co);
            if (co && chipLabels[i] != null) chipLabels[i].text = recent[i];
        }
    }

    // ---------------- helper dựng UI ----------------
    private static TMP_Text MakeText(Transform parent, string name, string text, float size, FontStyles style, Color color, TextAlignmentOptions align)
    {
        GameObject go = new GameObject(name, typeof(RectTransform));
        go.transform.SetParent(parent, false);
        TextMeshProUGUI t = go.AddComponent<TextMeshProUGUI>();
        t.text = text;
        t.fontSize = size;
        t.fontStyle = style;
        t.color = color;
        t.alignment = align;
        t.raycastTarget = false;
        t.textWrappingMode = TextWrappingModes.NoWrap;
        t.overflowMode = TextOverflowModes.Ellipsis;
        return t;
    }

    private static Button MakeButton(Transform parent, string name, string label, float size, Color bg, out TMP_Text labelText)
    {
        GameObject go = new GameObject(name, typeof(RectTransform), typeof(Image), typeof(Button));
        go.transform.SetParent(parent, false);
        Image img = go.GetComponent<Image>();
        img.color = bg;
        Button b = go.GetComponent<Button>();
        b.targetGraphic = img;

        labelText = MakeText(go.transform, "Label", label, size, FontStyles.Bold, Color.white, TextAlignmentOptions.Center);
        Stretch(labelText.rectTransform, 8f);
        return b;
    }

    private static void Place(RectTransform r, float x, float y, float w, float h)
    {
        r.anchorMin = r.anchorMax = r.pivot = new Vector2(0f, 0f);
        r.anchoredPosition = new Vector2(x, y);
        r.sizeDelta = new Vector2(w, h);
    }

    private static void Stretch(RectTransform r, float pad)
    {
        r.anchorMin = Vector2.zero; r.anchorMax = Vector2.one;
        r.offsetMin = new Vector2(pad, 0f); r.offsetMax = new Vector2(-pad, 0f);
    }
}


// Ctrl+V hoặc chuột phải = dán ID từ clipboard vào ô (thay toàn bộ nội dung)
public class InviteInputClipboard : MonoBehaviour, IPointerClickHandler
{
    public TMP_InputField input;
    private bool canDan;

    private static bool GiuCtrlVaDan()
    {
#if ENABLE_INPUT_SYSTEM && !ENABLE_LEGACY_INPUT_MANAGER
        var kb = Keyboard.current;
        if (kb == null) return false;
        bool ctrl = kb.leftCtrlKey.isPressed || kb.rightCtrlKey.isPressed || kb.leftCommandKey.isPressed || kb.rightCommandKey.isPressed;
        return ctrl && kb.vKey.wasPressedThisFrame;
#elif ENABLE_INPUT_SYSTEM
        var kb = Keyboard.current;
        bool newInput = kb != null && (kb.leftCtrlKey.isPressed || kb.rightCtrlKey.isPressed || kb.leftCommandKey.isPressed || kb.rightCommandKey.isPressed) && kb.vKey.wasPressedThisFrame;
        bool oldInput = (Input.GetKey(KeyCode.LeftControl) || Input.GetKey(KeyCode.RightControl) || Input.GetKey(KeyCode.LeftCommand) || Input.GetKey(KeyCode.RightCommand)) && Input.GetKeyDown(KeyCode.V);
        return newInput || oldInput;
#else
        return (Input.GetKey(KeyCode.LeftControl) || Input.GetKey(KeyCode.RightControl) || Input.GetKey(KeyCode.LeftCommand) || Input.GetKey(KeyCode.RightCommand)) && Input.GetKeyDown(KeyCode.V);
#endif
    }
    public class InputFieldPasteInstaller : MonoBehaviour
    {
        private float nextScan;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void Init()
        {
            GameObject go = new GameObject("InputFieldPasteInstaller");
            DontDestroyOnLoad(go);
            go.AddComponent<InputFieldPasteInstaller>();
        }

        private void Update()
        {
            if (Time.unscaledTime < nextScan) return;
            nextScan = Time.unscaledTime + 2f;

            // chỉ cần ở scene Lobby và Menu, scene đua không có ô nhập
            string ten = UnityEngine.SceneManagement.SceneManager.GetActiveScene().name.ToLower();
            if (ten.Contains("race") || ten.Contains("map")) return;

            foreach (TMP_InputField f in FindObjectsByType<TMP_InputField>(FindObjectsInactive.Include, FindObjectsSortMode.None))
            {
                if (f.GetComponent<InviteInputClipboard>() == null)
                    f.gameObject.AddComponent<InviteInputClipboard>().input = f;
            }
        }
    }
    private void Awake()
    {
        if (input == null) input = GetComponent<TMP_InputField>();
    }
    private void Update()
    {
        if (input == null || !input.isFocused) return;
        if (GiuCtrlVaDan()) canDan = true;
    }

    // LateUpdate để đè lên kết quả dán mặc định của TMP_InputField
    private void LateUpdate()
    {
        if (!canDan) return;
        canDan = false;
        Dan();
    }

    public void OnPointerClick(PointerEventData e)
    {
        if (e.button == PointerEventData.InputButton.Right) Dan();
    }

    private void Dan()
    {
        if (input == null || !input.interactable) return;
        string s = (GUIUtility.systemCopyBuffer ?? "").Replace("\r", "").Replace("\n", "").Trim();
        if (s.Length == 0) return;
        if (input.characterLimit > 0 && s.Length > input.characterLimit)
            s = s.Substring(0, input.characterLimit);

        input.text = s;
        input.ActivateInputField();
        input.caretPosition = s.Length;
    }
}