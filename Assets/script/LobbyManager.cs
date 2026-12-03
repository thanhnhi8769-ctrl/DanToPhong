using System;
using System.Collections.Generic;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using TMPro;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.UI;

public class LobbyManager : MonoBehaviour
{
    [Header("Lobby UI")]
    public TMP_Text statusText;
    public TMP_InputField roomInput;
    public GameObject createButton;
    public GameObject joinButton;
    public GameObject startButton;

    [Header("Vehicle / Map Selection")]
    public GameObject selectButton;
    public string tenSceneSelect = SceneNames.Select;

    [Header("Copy Code Button (auto-created if empty)")]
    public GameObject copyButton;
    public Vector2 viTriNutCopy = new Vector2(-20f, 20f);
    public Vector2 kichThuocNutCopy = new Vector2(190f, 46f);

    [Header("Room Code Input")]
    [Tooltip("Tự đổi mã nhập thành chữ HOA (tắt nếu mã phòng của server phân biệt hoa thường)")]
    public bool maPhongVietHoa = true;
    [Tooltip("Dời ô nhập mã (0 = giữ nguyên vị trí trong Scene)")]
    public Vector2 doLechOnhapMa = Vector2.zero;
    // LobbyInviteUI lấy kích thước/vị trí/màu từ ô nhập + nút CREATE để dựng khu INVITE đè đúng chỗ ô trắng
    public TMP_InputField RoomInput => roomInput;
    public GameObject CreateButtonObject => createButton;

    [Header("Button Effects")]
    public bool hieuUngNut = true;
    public Color mauVienNut = new Color(0.15f, 0.95f, 0.5f);

    private const string TEN_NUT_CHON_XE = "SELECT VEHICLE & MAP";
    private const string TEN_NUT_START = "START GAME";

    private bool loadingGame;
    private bool roomActionInProgress;
    private bool roomStreamStarting;
    private bool canStart;
    private float nextRoomStreamAttempt;
    private long lastRoomEventId;
    private CancellationTokenSource roomMonitorCts;

    private TMP_Text nhanCopyText;
    private Resp lastState;
    private string thongBao = string.Empty;
    private float hetHanThongBao;

    public static void DanhDauCoSanPhongTuVanTruoc()
    {
    }

    private async void Start()
    {
        Time.timeScale = 1f;

        CauHinhNutSelect();
        TaoNutCopyNeuChuaCo();
        CauHinhOnhapMa();
        if (hieuUngNut)
            GanHieuUngChoMoiNut();

        if (startButton != null) startButton.SetActive(false);
        if (selectButton != null) selectButton.SetActive(false);
        if (copyButton != null) copyButton.SetActive(false);
        SetRoomEntryVisible(true);

        if (!ServerClient.Ready && !await ServerClient.ConnectAsync())
        {
            SetStatus(ConnectionFailureMessage());
            return;
        }

        // Quay về từ màn chọn xe (hoặc từ game): phòng vẫn còn trên server -> hiện lại giao diện trong phòng
        if (!string.IsNullOrWhiteSpace(LauncherArgs.Room))
        {
            string requestedRoom = LauncherArgs.Room;
            Resp state = await ServerClient.CallAsync(new Req { command = "ROOM_STATE" });
            if (state != null && state.success)
            {
                ApplyRoomState(state);
                if ((state.isLoading || state.isRacing) && !state.isReturnedToLobby)
                    LoadGame(state);
                else
                    StartRoomMonitor();
                return;
            }
            LauncherArgs.Room = string.Empty;
            await JoinRoomAsync(requestedRoom);
            return;
        }

        SetStatus("Connected! Press CREATE ROOM to get a code, or enter a code to JOIN.");
    }

    private void Update()
    {
        ProcessRoomPushes();

        if (!string.IsNullOrEmpty(thongBao) && Time.unscaledTime > hetHanThongBao)
        {
            thongBao = string.Empty;
            if (lastState != null && !loadingGame)
                RenderStatus(lastState);
        }

        if (!loadingGame && !string.IsNullOrWhiteSpace(LauncherArgs.Room) &&
            !NetClient.GetOrCreate().IsRoomStreamConnected &&
            !roomStreamStarting && Time.unscaledTime >= nextRoomStreamAttempt)
        {
            _ = StartRoomStreamAsync();
        }
        if (InputEscapeUtility.TryConsume())
        {
            if (HelpSystem.DongNeuDangMo() || MenuLeaderboard.DongNeuDangMo())
                return;
            BamNutExit();
        }
    }

    // =========================================================================
    // UI SETUP
    // =========================================================================
    private void CauHinhNutSelect()
    {
        if (selectButton == null) return;

        Button sbtn = selectButton.GetComponent<Button>();
        if (sbtn == null) sbtn = selectButton.GetComponentInChildren<Button>(true);
        if (sbtn != null)
        {
            sbtn.onClick = new Button.ButtonClickedEvent();
            sbtn.onClick.AddListener(MoSceneChonXe);
        }
    }

    private void CauHinhOnhapMa()
    {
        if (roomInput == null) return;

        RectTransform rt = roomInput.GetComponent<RectTransform>();
        if (rt != null) rt.anchoredPosition += doLechOnhapMa;

        // Chưa vào phòng: ô này nhập MÃ PHÒNG (HOA + Enter = JOIN).
        // Đã vào phòng: ô này là ô nhập ID mời bạn (do LobbyInviteUI quản lý) -> không ép HOA, không JOIN.
        roomInput.onValueChanged.RemoveAllListeners();
        roomInput.onValueChanged.AddListener(giaTri =>
        {
            if (!maPhongVietHoa || !string.IsNullOrWhiteSpace(LauncherArgs.Room)) return;
            string hoa = giaTri.ToUpperInvariant();
            if (hoa != giaTri) roomInput.text = hoa;
        });

        // Chuột phải / Ctrl+V = dán từ clipboard (cả khi nhập mã phòng lẫn nhập ID mời)
        if (roomInput.GetComponent<InviteInputClipboard>() == null)
            roomInput.gameObject.AddComponent<InviteInputClipboard>().input = roomInput;

        roomInput.onSubmit.RemoveAllListeners();
        roomInput.onSubmit.AddListener(_ =>
        {
            if (string.IsNullOrWhiteSpace(LauncherArgs.Room)) JoinRoom();
        });
    }

    private void GanHieuUngChoMoiNut()
    {
        ButtonFx.MauChung = mauVienNut;

        foreach (Button b in FindObjectsByType<Button>(FindObjectsInactive.Include, FindObjectsSortMode.None))
        {
            if (b.GetComponent<ButtonFx>() == null) b.gameObject.AddComponent<ButtonFx>();
        }
    }

    private void TaoNutCopyNeuChuaCo()
    {
        if (copyButton != null)
        {
            nhanCopyText = copyButton.GetComponentInChildren<TMP_Text>(true);
            Button btn = copyButton.GetComponent<Button>();
            if (btn != null)
            {
                btn.onClick.RemoveListener(CopyMaPhong);
                btn.onClick.AddListener(CopyMaPhong);
            }
            return;
        }

        Canvas canvas = statusText != null ? statusText.GetComponentInParent<Canvas>() : null;
        if (canvas == null) return;

        GameObject obj = new GameObject("CopyRoomButton", typeof(RectTransform), typeof(Image), typeof(Button));
        obj.transform.SetParent(canvas.transform, false);

        RectTransform rect = obj.GetComponent<RectTransform>();
        rect.anchorMin = new Vector2(1f, 0f);
        rect.anchorMax = new Vector2(1f, 0f);
        rect.pivot = new Vector2(1f, 0f);
        rect.anchoredPosition = viTriNutCopy;
        rect.sizeDelta = kichThuocNutCopy;

        Image img = obj.GetComponent<Image>();
        img.color = new Color(0.1f, 0.6f, 0.8f, 0.95f);

        Button btnMoi = obj.GetComponent<Button>();
        btnMoi.targetGraphic = img;
        btnMoi.onClick.AddListener(CopyMaPhong);

        GameObject txtObj = new GameObject("Label", typeof(RectTransform));
        txtObj.transform.SetParent(obj.transform, false);
        RectTransform tr = txtObj.GetComponent<RectTransform>();
        tr.anchorMin = Vector2.zero;
        tr.anchorMax = Vector2.one;
        tr.offsetMin = Vector2.zero;
        tr.offsetMax = Vector2.zero;

        TextMeshProUGUI tmp = txtObj.AddComponent<TextMeshProUGUI>();
        tmp.text = "COPY CODE";
        tmp.fontSize = 20;
        tmp.fontStyle = FontStyles.Bold;
        tmp.alignment = TextAlignmentOptions.Center;
        tmp.color = Color.white;
        tmp.raycastTarget = false;

        nhanCopyText = tmp;
        copyButton = obj;
    }

    public void CopyMaPhong()
    {
        if (string.IsNullOrWhiteSpace(LauncherArgs.Room)) return;

        GUIUtility.systemCopyBuffer = LauncherArgs.Room;

        if (nhanCopyText != null)
        {
            nhanCopyText.text = "COPIED!";
            CancelInvoke(nameof(DatLaiNhanCopy));
            Invoke(nameof(DatLaiNhanCopy), 1.5f);
        }
    }

    private void DatLaiNhanCopy()
    {
        if (nhanCopyText != null) nhanCopyText.text = "COPY CODE";
    }

    private void SetRoomEntryVisible(bool visible)
    {
        // Ô nhập luôn hiện: chưa vào phòng = nhập mã, trong phòng = nhập ID mời (LobbyInviteUI đổi chế độ)
        if (createButton != null)
            createButton.SetActive(visible);
        if (joinButton != null)
            joinButton.SetActive(visible);
    }

    private void HienGiaoDienChuaVaoPhong()
    {
        if (roomInput != null)
            roomInput.text = string.Empty;
        SetRoomEntryVisible(true);
        if (startButton != null) startButton.SetActive(false);
        if (copyButton != null) copyButton.SetActive(false);
        if (selectButton != null) selectButton.SetActive(false);

        canStart = false;
        lastState = null;
        thongBao = string.Empty;
    }

    // =========================================================================
    // CREATE / JOIN / START / LEAVE
    // =========================================================================
    public async void CreateRoom()
    {
        if (!TryBeginRoomAction())
            return;
        try
        {
            if (!await EnsureConnected())
                return;

            SetStatus("Creating room...");
            Resp response = await ServerClient.CallAsync(new Req
            {
                command = "ROOM_CREATE",
                mapName = PlayerInventory.GetSelectedMap(),
                maxPlayers = 4
            });
            if (response == null || !response.success)
            {
                SetStatus(response != null ? response.message : "Room creation failed.");
                return;
            }

            ApplyRoomState(response);
            GUIUtility.systemCopyBuffer = LauncherArgs.Room;
            StartRoomMonitor();
        }
        catch (Exception ex)
        {
            Debug.LogException(ex);
            SetStatus("Room creation failed because of a connection error.");
        }
        finally
        {
            EndRoomAction();
        }
    }

    public async void JoinRoom()
    {
        string code = roomInput != null ? roomInput.text.Trim() : string.Empty;
        if (maPhongVietHoa) code = code.ToUpperInvariant();
        await JoinRoomAsync(code);
    }

    public void VaoPhongTheoMa(string code)
    {
        if (roomInput != null)
            roomInput.text = code;
        _ = JoinRoomAsync(code);
    }

    private async Task JoinRoomAsync(string code)
    {
        if (string.IsNullOrWhiteSpace(code))
        {
            SetStatus("Please enter a ROOM CODE before pressing JOIN!");
            return;
        }
        if (!TryBeginRoomAction())
            return;
        try
        {
            if (!await EnsureConnected())
                return;

            SetStatus($"Looking for room {code}...");
            Resp response = await ServerClient.CallAsync(new Req
            {
                command = "ROOM_JOIN",
                roomId = code
            });
            if (response == null || !response.success)
            {
                SetStatus(response != null ? response.message : "Joining the room failed.");
                return;
            }

            ApplyRoomState(response);
            StartRoomMonitor();
        }
        catch (Exception ex)
        {
            Debug.LogException(ex);
            SetStatus("Joining the room failed because of a connection error.");
        }
        finally
        {
            EndRoomAction();
        }
    }

    public async void StartGame()
    {
        // Logic cũ: chỉ chủ phòng bấm được, và phải chờ mọi người chọn xe xong
        if (!canStart)
        {
            if (lastState != null)
            {
                DemDangChonXe(lastState.roomPlayers, out string dangChon);
                if (!string.IsNullOrEmpty(dangChon))
                    HienThongBaoTamThoi($"<color=#FFFF00>Cannot start: {dangChon} is still choosing a vehicle...</color>");
            }
            return;
        }
        if (!TryBeginRoomAction())
            return;
        try
        {
            if (!await EnsureConnected())
                return;

            SetStatus("Loading the race track...");
            Resp response = await ServerClient.CallAsync(new Req
            {
                command = "ROOM_START_GAME"
            });
            if (response == null || !response.success)
            {
                SetStatus(response != null ? response.message : "Could not start the game.");
                return;
            }
            ApplyRoomState(response);
            LoadGame(response);
        }
        catch (Exception ex)
        {
            Debug.LogException(ex);
            SetStatus("Could not start the game because of a connection error.");
        }
        finally
        {
            EndRoomAction();
        }
    }

    public void MoSceneChonXe()
    {
        if (string.IsNullOrWhiteSpace(LauncherArgs.Room))
        {
            SetStatus("Create or join a room before choosing a vehicle!");
            return;
        }
        if (!Application.CanStreamedLevelBeLoaded(tenSceneSelect))
        {
            SetStatus($"Scene '{tenSceneSelect}' is missing. Add it to File > Build Settings!");
            return;
        }
        SceneManager.LoadScene(tenSceneSelect);
    }

    // Logic cũ: đang ở trong phòng thì ESC chỉ rời phòng (ở lại lobby); không ở trong phòng thì về menu
    public async void BamNutExit()
    {
        if (!TryBeginRoomAction())
            return;
        try
        {
            if (!string.IsNullOrWhiteSpace(LauncherArgs.Room))
            {
                if (ServerClient.Ready)
                {
                    SetStatus("Leaving room...");
                    Resp response = await ServerClient.CallAsync(new Req { command = "ROOM_LEAVE" });
                    if (response == null || !response.success)
                    {
                        SetStatus(response != null ? response.message : "Could not leave the room.");
                        return;
                    }
                }

                StopRoomMonitor();
                NetClient.GetOrCreate().CloseRoomStream();
                LauncherArgs.Room = string.Empty;
                LauncherArgs.RoomMap = string.Empty;
                LauncherArgs.SpawnIndex = 0;
                LauncherArgs.IsRoomHost = false;
                LauncherArgs.IsSpectating = false;

                HienGiaoDienChuaVaoPhong();
                SetStatus("Left the room. Press CREATE ROOM or enter a code to JOIN.");
                return;
            }

            if (Application.CanStreamedLevelBeLoaded(SceneNames.Menu))
                SceneManager.LoadScene(SceneNames.Menu);
            else
                Application.Quit();
        }
        catch (Exception ex)
        {
            Debug.LogException(ex);
            SetStatus("Leaving the room failed because of a connection error.");
        }
        finally
        {
            EndRoomAction();
        }
    }

    // =========================================================================
    // ROOM MONITOR / PUSH
    // =========================================================================
    private void StartRoomMonitor()
    {
        StopRoomMonitor();
        _ = StartRoomStreamAsync();
        roomMonitorCts = new CancellationTokenSource();
        _ = MonitorRoomAsync(roomMonitorCts);
    }

    private async Task StartRoomStreamAsync()
    {
        if (roomStreamStarting || string.IsNullOrWhiteSpace(LauncherArgs.Room))
            return;

        roomStreamStarting = true;
        nextRoomStreamAttempt = Time.unscaledTime + 5f;
        try
        {
            await NetClient.GetOrCreate().StartRoomStreamAsync();
        }
        catch (Exception ex)
        {
            Debug.LogWarning("[TCP lobby] Room push subscription failed: " + ex.GetType().Name);
            if (!loadingGame && !string.IsNullOrWhiteSpace(LauncherArgs.Room))
                SetStatus("Room updates are delayed; checking through the control connection.");
        }
        finally
        {
            roomStreamStarting = false;
        }
    }

    private void ProcessRoomPushes()
    {
        NetClient netClient = NetClient.GetOrCreate();
        while (netClient.TryDequeueRoomEvent(out Resp push))
        {
            if (push == null)
                continue;

            if (push.@event == "LOAD_SCENE")
            {
                ApplyRoomState(push);
                LoadGame(push);
            }
            else if (push.isLoading)
            {
                ApplyRoomState(push);
                LoadGame(push);
            }
            else if (!string.IsNullOrEmpty(push.@event))
            {
                ApplyRoomState(push);
            }
        }
    }

    private async Task MonitorRoomAsync(CancellationTokenSource monitorCts)
    {
        CancellationToken token = monitorCts.Token;
        try
        {
            while (!loadingGame && !string.IsNullOrWhiteSpace(LauncherArgs.Room) && !token.IsCancellationRequested)
            {
                Resp response = await ServerClient.CallAsync(new Req { command = "ROOM_STATE" });
                if (response != null && response.success)
                {
                    ApplyRoomState(response);
                    if ((response.isLoading || response.isRacing) && !response.isReturnedToLobby)
                    {
                        LoadGame(response);
                        return;
                    }
                }
                else if (response != null)
                {
                    SetStatus(response.message);
                }
                else
                {
                    SetStatus("Room status could not be refreshed; check the server connection.");
                }

                double giay = NetClient.GetOrCreate().IsRoomStreamConnected ? 4.0 : 1.0;
                await Task.Delay(TimeSpan.FromSeconds(giay), token);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            Debug.LogException(ex);
            if (!loadingGame && !token.IsCancellationRequested)
                SetStatus("Room status monitoring stopped because of a connection error.");
        }
        finally
        {
            if (ReferenceEquals(roomMonitorCts, monitorCts))
                roomMonitorCts = null;
            monitorCts.Dispose();
        }
    }

    private void StopRoomMonitor()
    {
        CancellationTokenSource monitorCts = roomMonitorCts;
        roomMonitorCts = null;
        monitorCts?.Cancel();
    }

    private bool TryBeginRoomAction()
    {
        if (roomActionInProgress)
            return false;
        roomActionInProgress = true;
        SetRoomButtonsInteractable(false);
        return true;
    }

    private void EndRoomAction()
    {
        roomActionInProgress = false;
        SetRoomButtonsInteractable(true);
    }

    private void SetRoomButtonsInteractable(bool interactable)
    {
        foreach (GameObject buttonObject in new[] { createButton, joinButton, selectButton })
        {
            if (buttonObject == null)
                continue;
            Button button = buttonObject.GetComponentInChildren<Button>();
            if (button != null)
                button.interactable = interactable;
        }
        if (startButton != null)
        {
            Button button = startButton.GetComponentInChildren<Button>();
            if (button != null)
                button.interactable = interactable && canStart;
        }
    }

    private void OnDestroy()
    {
        StopRoomMonitor();
    }

    private async Task<bool> EnsureConnected()
    {
        if (ServerClient.Ready)
            return true;
        bool connected = await ServerClient.ConnectAsync();
        if (!connected)
            SetStatus(ConnectionFailureMessage());
        return connected;
    }

    private static string ConnectionFailureMessage()
    {
        string detail = ServerClient.LastConnectionError;
        return string.IsNullOrWhiteSpace(detail)
            ? "Cannot connect to the TCP game server. Check the configured host, port, TLS certificate pin, and login session."
            : "Cannot connect to the TCP game server: " + detail;
    }

    // =========================================================================
    // ROOM STATE -> UI
    // =========================================================================
    private void ApplyRoomState(Resp response)
    {
        string previousRoom = LauncherArgs.Room;
        LauncherArgs.Room = response.roomId ?? LauncherArgs.Room;
        LauncherArgs.RoomMap = response.mapName ?? PlayerInventory.GetSelectedMap();
        LauncherArgs.SpawnIndex = response.spawnIndex;
        LauncherArgs.IsRoomHost = response.isHost;
        LauncherArgs.IsSpectating = response.isSpectator;

        bool cungPhong = string.Equals(previousRoom, LauncherArgs.Room, StringComparison.OrdinalIgnoreCase);
        if (!cungPhong)
            lastRoomEventId = 0;

        // Chủ phòng cũ thoát -> mình lên làm chủ phòng
        bool vuaLenChuPhong = cungPhong && lastState != null && !lastState.isHost && response.isHost;

        bool inRoom = !string.IsNullOrWhiteSpace(LauncherArgs.Room);
        DemDangChonXe(response.roomPlayers, out string dangChon);
        canStart = inRoom && response.isHost && !response.isLoading && !response.isRacing &&
                   !response.isSpectator && string.IsNullOrEmpty(dangChon);
        lastState = response;

        if (startButton != null)
            startButton.SetActive(response.isHost && !response.isLoading && !response.isRacing && !response.isSpectator);
        if (selectButton != null)
            selectButton.SetActive(!response.isRacing && !response.isSpectator);
        if (copyButton != null)
            copyButton.SetActive(inRoom);
        SetRoomEntryVisible(!inRoom);

        string notice = ConsumeRoomEvent(response.gameEvent);
        if (string.IsNullOrEmpty(notice) && vuaLenChuPhong)
            notice = "<color=#00FFFF>You are the new Host!</color>";
        if (!string.IsNullOrEmpty(notice))
        {
            thongBao = notice;
            hetHanThongBao = Time.unscaledTime + 3.5f;
        }

        RenderStatus(response);
        SetRoomButtonsInteractable(!roomActionInProgress);
    }

    private void HienThongBaoTamThoi(string message)
    {
        thongBao = message;
        hetHanThongBao = Time.unscaledTime + 3.5f;
        if (lastState != null)
            RenderStatus(lastState);
    }

    private void RenderStatus(Resp r)
    {
        if (r == null) return;

        StringBuilder sb = new StringBuilder(256);
        if (!string.IsNullOrEmpty(thongBao))
            sb.Append(thongBao).Append('\n');

        sb.Append($"ROOM CODE: <color=#00FFFF><b>{LauncherArgs.Room}</b></color> ({r.playerCount}/{r.maxPlayers})\n");
        sb.Append("Players: ").Append(DanhSachNguoiChoi(r.roomPlayers)).Append('\n');

        if (r.isSpectator)
        {
            sb.Append("Spectating this room.");
        }
        else if (r.isLoading)
        {
            sb.Append("Loading the race track...");
        }
        else if (r.isRacing && r.isReturnedToLobby)
        {
            sb.Append("You are back in the room lobby. Waiting for all players to return.");
        }
        else if (r.isRacing)
        {
            sb.Append(r.isHost
                ? "Race started. Loading the selected track..."
                : "The host started the race. Joining the track...");
        }
        else
        {
            int dangChon = DemDangChonXe(r.roomPlayers, out string tenDangChon);

            sb.Append($"In lobby (ready): <b>{r.readyPlayerCount}/{r.playerCount}</b> | In Select (choosing): <b>{dangChon}</b>\n");

            sb.Append(r.isHost
                ? $"Press {TEN_NUT_CHON_XE} to choose your vehicle + map, send the code to your friends, then press {TEN_NUT_START}!"
                : $"Press {TEN_NUT_CHON_XE} to choose your vehicle. Waiting for the host to press {TEN_NUT_START}...");

            if (dangChon > 0)
                sb.Append($"\n<color=#FFD54F>Waiting for {tenDangChon} to finish choosing...</color>");
        }

        if (statusText != null)
            statusText.text = sb.ToString();
        Debug.Log("[TCP lobby] " + sb.ToString().Replace('\n', ' '));
    }

    private static string DanhSachNguoiChoi(List<RoomPlayerDto> players)
    {
        if (players == null || players.Count == 0) return "-";

        StringBuilder sb = new StringBuilder();
        foreach (RoomPlayerDto p in players)
        {
            if (p == null) continue;
            if (sb.Length > 0) sb.Append(", ");
            sb.Append(string.IsNullOrEmpty(p.username) ? "Player" : p.username);
            if (p.isHost) sb.Append(" (Host)");
            if (string.Equals(p.username, LauncherArgs.User, StringComparison.OrdinalIgnoreCase))
                sb.Append(" (You)");
        }
        return sb.ToString();
    }

    // Ai đang ở màn chọn xe (chưa quay lại lobby)
    private static int DemDangChonXe(List<RoomPlayerDto> players, out string ten)
    {
        StringBuilder sb = new StringBuilder();
        int dem = 0;
        if (players != null)
        {
            foreach (RoomPlayerDto p in players)
            {
                if (p == null) continue;
                if (!string.Equals(p.sceneName, SceneNames.Select, StringComparison.OrdinalIgnoreCase)) continue;
                dem++;
                if (sb.Length > 0) sb.Append(", ");
                sb.Append(p.username);
            }
        }
        ten = sb.ToString();
        return dem;
    }

    private string ConsumeRoomEvent(GameEventDto roomEvent)
    {
        if (roomEvent == null || roomEvent.eventId <= lastRoomEventId)
            return string.Empty;

        lastRoomEventId = roomEvent.eventId;
        switch (roomEvent.type)
        {
            case "PLAYER_JOINED":
                return $"<color=#00FF00>{roomEvent.username} joined the room!</color>";
            case "PLAYER_RECONNECTED":
                return $"<color=#00FF00>{roomEvent.username} reconnected to the room.</color>";
            case "PLAYER_LEFT":
                return $"<color=#FFFF00>{roomEvent.username} left the room!</color>";
            case "PLAYER_DISCONNECTED":
                return $"<color=#FFFF00>{roomEvent.username} disconnected from the room.</color>";
            case "PLAYER_RETURNED_TO_LOBBY":
                return $"<color=#00FFFF>{roomEvent.username} returned to the lobby.</color>";
            case "ROOM_RESET":
                return "<color=#00FFFF>All players are back. The room is ready for another match.</color>";
            default:
                return string.Empty;
        }
    }

    // =========================================================================
    // LOAD GAME
    // =========================================================================
    private void LoadGame(Resp response)
    {
        if (loadingGame)
            return;
        loadingGame = true;
        StopRoomMonitor();

        LauncherArgs.Mode = "multiplayer";
        LauncherArgs.RoomMap = response.mapName ?? LauncherArgs.RoomMap;
        string scene = GameNetworkManager.LayTenSceneVaoGame();
        if (!Application.CanStreamedLevelBeLoaded(scene))
        {
            loadingGame = false;
            SetStatus($"Selected track scene '{scene}' is not in Build Settings.");
            return;
        }
        SceneManager.LoadScene(scene);
    }

    private void SetStatus(string message)
    {
        if (statusText != null)
            statusText.text = message ?? string.Empty;
        Debug.Log("[TCP lobby] " + (message ?? string.Empty));
    }
}