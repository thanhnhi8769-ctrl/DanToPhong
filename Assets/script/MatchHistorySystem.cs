using System;
using System.Collections.Generic;
using System.Text;
using System.Threading.Tasks;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.SceneManagement;
using UnityEngine.UI;

#if ENABLE_INPUT_SYSTEM
using UnityEngine.InputSystem.UI;
#endif

public class MatchHistorySystem : MonoBehaviour
{
    [Serializable]
    public class MatchRecord
    {
        public string thoiGian;
        public string tenMap;
        public string tenXe;
        public string cheDo;
        public string ketQua;
        public int xuNhanDuoc;
       
    }

    [Serializable]
    private class MatchHistoryData
    {
        public int tongTran;
        public int soTranThang;
        public List<MatchRecord> danhSach = new List<MatchRecord>();
    }

    private const int MAX_RECORDS = 20;

    private static bool daDangKy = false;
    private static bool daLuuTranHienTai = false;
    private static string soloMatchId = string.Empty;
    private static string soloMatchScene = string.Empty;
    private static Task pendingStart = Task.CompletedTask;
    private GameObject panelLichSu;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    private static void KhoiTao()
    {
        if (!daDangKy)
        {
            daDangKy = true;
            SceneManager.sceneLoaded += OnSceneLoaded;
        }

        OnSceneLoaded(SceneManager.GetActiveScene(), LoadSceneMode.Single);
    }
    private static bool LaSolo()
    {
        GameManager gm = GameManager.Instance;
        if (gm != null) return !gm.CheDoNhieuNguoi;
        return string.IsNullOrWhiteSpace(LauncherArgs.Room) ||
               string.Equals(LauncherArgs.Mode, "single", StringComparison.OrdinalIgnoreCase);
    }

    private static void OnSceneLoaded(Scene scene, LoadSceneMode mode)
    {
        daLuuTranHienTai = false;
        soloMatchId = string.Empty;
        soloMatchScene = string.Empty;

        bool laTranSolo = LaSolo();

        if (LauncherArgs.HasLauncher && laTranSolo && IsRaceScene(scene.name))
        {
            soloMatchScene = scene.name;
            pendingStart = StartSoloMatchAsync(scene.name);   // và pendingStart = StartSoloMatchAsync(soloMatchScene);
        }

        if (scene.name.ToLowerInvariant().Contains("menu"))
        {
            MatchHistorySystem existing = FindFirstObjectByType<MatchHistorySystem>();
            if (existing != null) return;
            GameObject go = new GameObject("MatchHistorySystem");
            SceneManager.MoveGameObjectToScene(go, scene);
            go.AddComponent<MatchHistorySystem>().TaoNutVaBangMenu();
        }
    }

    public static void BatDauTranMoi()
    {
        daLuuTranHienTai = false;

        string sceneName = SceneManager.GetActiveScene().name;
        bool cungScene = string.Equals(soloMatchScene, sceneName, StringComparison.Ordinal);
        soloMatchScene = sceneName;

        GameManager gm = GameManager.Instance;
        bool laTranSolo = gm != null && !gm.CheDoNhieuNguoi;
        bool raceScene = IsRaceScene(sceneName);

        if (!(LauncherArgs.HasLauncher && laTranSolo && raceScene))
            return;

        // Đã có ticket hoặc request đang chạy cho scene này thì không start lại
        if (cungScene && (!string.IsNullOrWhiteSpace(soloMatchId) || !pendingStart.IsCompleted))
            return;

        soloMatchId = string.Empty;
        pendingStart = StartSoloMatchAsync(sceneName);
    }

    public static void LuuKetQuaTran(bool thang, int xuThuong)
    {
        if (!thang)
        {
            GhiTranVaoLichSu(false, 0);
            if (!string.IsNullOrWhiteSpace(soloMatchId))
            {
                string sceneName = !string.IsNullOrWhiteSpace(soloMatchScene)
                    ? soloMatchScene
                    : SceneManager.GetActiveScene().name;
                _ = FinishSoloMatchAsync(sceneName, won: false);
            }
            return;
        }
        _ = LuuKetQuaTranAsync(xuThuong);
    }
    public static void LuuKetQuaTranMultiDaXacNhan(int xuThuong)
    {
        GhiTranVaoLichSu(true, xuThuong, false);
    }
    public static async Task<int> LuuKetQuaTranAsync(int xuThuong)
    {
        if (daLuuTranHienTai)
            return 0;

        bool laTranSolo = LaSolo();
        Debug.LogWarning($"[MatchHistory] LuuKetQuaTranAsync solo={laTranSolo} ticket='{soloMatchId}' scene='{soloMatchScene}' ready={ServerClient.Ready} room='{LauncherArgs.Room}'");

        int xuDaXacNhan = xuThuong;
        if (LauncherArgs.HasLauncher)
        {
            xuDaXacNhan = 0;
            if (ServerClient.Ready)
            {
                if (laTranSolo && string.IsNullOrWhiteSpace(soloMatchId))
                    await pendingStart;
                if (laTranSolo)
                {
                    string sceneName = !string.IsNullOrWhiteSpace(soloMatchScene)
                        ? soloMatchScene
                        : SceneManager.GetActiveScene().name;

                    int thuongSolo = xuThuong > 0 ? xuThuong : 10;
                    if (!string.IsNullOrWhiteSpace(soloMatchId))
                    {
                        bool confirmed = await FinishSoloMatchAsync(sceneName, won: true);
                        xuDaXacNhan = confirmed ? thuongSolo : 0;
                    }
                    else
                    {
                        Debug.LogWarning("[MatchHistory] No server-issued solo match ticket; reward was not confirmed.");
                    }
                }
                else
                {
                    int coinsBefore = PlayerInventory.GetCoins();
                    for (int attempt = 0; attempt < 20; attempt++)
                    {
                        try
                        {
                            Resp response = await ServerClient.CallAsync(new Req { command = "LAYKHO" });

                            if (response != null && response.success && response.inventory != null &&
                                response.inventory.coins >= coinsBefore + xuThuong)
                            {
                                xuDaXacNhan = xuThuong;
                                break;
                            }
                        }
                        catch (Exception ex)
                        {
                            Debug.LogWarning("[MatchHistory] Could not refresh multiplayer reward: " + ex.GetType().Name);
                            break;
                        }

                        await Task.Delay(150);
                    }

                    if (xuDaXacNhan == 0)
                        Debug.LogWarning("[MatchHistory] The server did not confirm the multiplayer win reward.");
                }
            }
            else
            {
                Debug.LogWarning("[MatchHistory] The server session is unavailable; win reward was not confirmed.");
            }
        }

        GhiTranVaoLichSu(true, xuDaXacNhan, laTranSolo);
        return xuDaXacNhan;
    }

    private static bool GhiTranVaoLichSu(bool thang, int xuThuong, bool? forceSolo = null)
    {
        if (daLuuTranHienTai) return false;
        daLuuTranHienTai = true;

        MatchHistoryData data = DocDuLieu();
        data.tongTran++;
        if (thang) data.soTranThang++;

        bool laSolo = forceSolo ?? LaSolo();
        bool laMulti = !laSolo;

        int xeIdx = VehicleCatalog.GetSelectedIndex();
        string mapName = !string.IsNullOrWhiteSpace(soloMatchScene) && laSolo
            ? soloMatchScene
            : SceneManager.GetActiveScene().name;

        MatchRecord rec = new MatchRecord
        {
            thoiGian = DateTime.Now.ToString("dd/MM HH:mm"),
            tenMap = mapName,
            tenXe = VehicleCatalog.GetName(xeIdx),
            cheDo = laMulti ? "MULTI" : "SOLO",
            ketQua = thang ? "WIN" : "LOSE",
            xuNhanDuoc = xuThuong
        };

        data.danhSach.Insert(0, rec);
        if (data.danhSach.Count > MAX_RECORDS)
            data.danhSach.RemoveRange(MAX_RECORDS, data.danhSach.Count - MAX_RECORDS);

        PlayerPrefs.SetString(GetSaveKey(), JsonUtility.ToJson(data));
        PlayerPrefs.Save();
        return true;
    }

    private static MatchHistoryData DocDuLieu()
    {
        string json = PlayerPrefs.GetString(GetSaveKey(), "");
        if (string.IsNullOrEmpty(json))
            return new MatchHistoryData();

        try
        {
            MatchHistoryData d = JsonUtility.FromJson<MatchHistoryData>(json);
            return d ?? new MatchHistoryData();
        }
        catch
        {
            return new MatchHistoryData();
        }
    }

    private static string GetSaveKey()
    {
        string account = string.IsNullOrWhiteSpace(LauncherArgs.User)
            ? "guest"
            : LauncherArgs.User.Trim().ToLowerInvariant();
        return $"DanToPhong_MatchHistory_v1_{account}";
    }

    private static bool IsRaceScene(string sceneName) => SceneNames.IsRaceMap(sceneName);

    private static async Task StartSoloMatchAsync(string sceneName)
    {
        Debug.LogWarning($"[MatchHistory] StartSoloMatchAsync enter scene={sceneName} daLuu={daLuuTranHienTai} soloScene={soloMatchScene}");
        for (int attempt = 0; attempt < 3; attempt++)
        {
            if (daLuuTranHienTai || !string.Equals(soloMatchScene, sceneName, StringComparison.Ordinal))
            {
                Debug.LogWarning($"[MatchHistory] StartSoloMatchAsync aborted daLuu={daLuuTranHienTai} soloScene={soloMatchScene}");
                return;
            }
            try
            {
                Resp response = await ServerClient.CallAsync(new Req { command = "SOLO_START", mapName = sceneName });
                Debug.LogWarning($"[MatchHistory] SOLO_START scene={sceneName} ok={response?.success} id={response?.matchId} msg={response?.message}");
                if (response != null && response.success && !string.IsNullOrWhiteSpace(response.matchId))
                {
                    soloMatchId = response.matchId;
                    return;
                }
            }
            catch (Exception ex)
            {
                Debug.LogWarning("[MatchHistory] SOLO_START failed: " + ex.GetType().Name);
            }
            await Task.Delay(1000);
        }
    }

    private static async Task<bool> FinishSoloMatchAsync(string sceneName, bool won)
    {
        string matchId = soloMatchId;
        if (string.IsNullOrWhiteSpace(matchId))
            return false;

        try
        {
            Resp response = await ServerClient.CallAsync(new Req
            {
                command = "SOLO_FINISH",
                matchId = matchId,
                mapName = sceneName,
                gameEventType = won ? "WIN" : "LOSE"
            });
            Debug.LogWarning($"[MatchHistory] SOLO_FINISH id={matchId} ok={response?.success} msg={response?.message}");
            if (response == null || !response.success)
            {
                Debug.LogWarning("[MatchHistory] The server did not confirm the solo match result.");
                return false;
            }


            if (won)
            {
                try
                {
                    Resp khoResp = await ServerClient.CallAsync(new Req { command = "LAYKHO" });
                    if (khoResp != null && khoResp.success && khoResp.inventory != null)
                        PlayerInventory.ApplyServerCoins(khoResp.inventory.coins);
                }
                catch { }
            }

            if (string.Equals(soloMatchId, matchId, StringComparison.Ordinal))
                soloMatchId = string.Empty;
            return true;
        }
        catch (Exception ex)
        {
            Debug.LogWarning("[MatchHistory] Could not submit the solo match result: " + ex.GetType().Name);
            return false;
        }
    }

    private static void DamBaoEventSystem()
    {
        if (FindFirstObjectByType<EventSystem>() != null)
            return;

#if ENABLE_INPUT_SYSTEM
        GameObject es = new GameObject(
            "EventSystem",
            typeof(EventSystem),
            typeof(InputSystemUIInputModule)
        );
        DontDestroyOnLoad(es);
#else
        GameObject es = new GameObject(
            "EventSystem",
            typeof(EventSystem),
            typeof(StandaloneInputModule)
        );
        DontDestroyOnLoad(es);
#endif
    }

    private void TaoNutVaBangMenu()
    {
        DamBaoEventSystem();

        GameObject canvasObj = new GameObject("HistoryCanvas", typeof(RectTransform), typeof(Canvas), typeof(CanvasScaler), typeof(GraphicRaycaster));
        canvasObj.transform.SetParent(transform, false);

        Canvas canvas = canvasObj.GetComponent<Canvas>();
        canvas.renderMode = RenderMode.ScreenSpaceOverlay;
        canvas.sortingOrder = 490;

        CanvasScaler scaler = canvasObj.GetComponent<CanvasScaler>();
        scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
        scaler.referenceResolution = new Vector2(1920f, 1080f);
        scaler.matchWidthOrHeight = 0.5f;

        GameObject btnObj = new GameObject("NutHistory", typeof(RectTransform), typeof(Image), typeof(Button));
        btnObj.transform.SetParent(canvasObj.transform, false);

        RectTransform br = btnObj.GetComponent<RectTransform>();
        br.anchorMin = br.anchorMax = new Vector2(1f, 0f);
        br.pivot = new Vector2(1f, 0f);
        br.anchoredPosition = new Vector2(-28f, 28f);
        br.sizeDelta = new Vector2(180f, 54f);

        Image btnImg = btnObj.GetComponent<Image>();
        btnImg.color = new Color(0.28f, 0.31f, 0.36f, 0.96f);

        Button btn = btnObj.GetComponent<Button>();
        btn.onClick.AddListener(MoBangLichSu);

        TMP_Text btnTxt = TaoChu("Label", btnObj.transform, 24f, new Color(0.92f, 0.93f, 0.95f), TextAlignmentOptions.Center);
        btnTxt.text = "HISTORY";
        GiangDay(btnTxt.rectTransform);

        panelLichSu = new GameObject("BangLichSu", typeof(RectTransform), typeof(Image));
        panelLichSu.transform.SetParent(canvasObj.transform, false);
        GiangDay((RectTransform)panelLichSu.transform);
        panelLichSu.GetComponent<Image>().color = new Color(0f, 0f, 0f, 0.75f);

        GameObject khung = new GameObject("Khung", typeof(RectTransform), typeof(Image));
        khung.transform.SetParent(panelLichSu.transform, false);
        RectTransform kr = khung.GetComponent<RectTransform>();
        kr.anchorMin = kr.anchorMax = new Vector2(0.5f, 0.5f);
        kr.sizeDelta = new Vector2(1060f, 680f);
        khung.GetComponent<Image>().color = new Color(0.11f, 0.12f, 0.14f, 0.98f);

        Outline vien = khung.AddComponent<Outline>();
        vien.effectColor = new Color(0.75f, 0.79f, 0.84f, 1f);
        vien.effectDistance = new Vector2(3f, -3f);

        TMP_Text tieuDe = TaoChu("TieuDe", khung.transform, 42f, new Color(0.75f, 0.79f, 0.84f), TextAlignmentOptions.Center);
        tieuDe.text = "MATCH HISTORY";
        RectTransform tr = tieuDe.rectTransform;
        tr.anchorMin = new Vector2(0f, 1f);
        tr.anchorMax = new Vector2(1f, 1f);
        tr.pivot = new Vector2(0.5f, 1f);
        tr.anchoredPosition = new Vector2(0f, -24f);
        tr.sizeDelta = new Vector2(-60f, 60f);

        TMP_Text noiDung = TaoChu("NoiDung", khung.transform, 24f, new Color(0.92f, 0.93f, 0.95f), TextAlignmentOptions.TopLeft);
        noiDung.fontStyle = FontStyles.Normal;
        noiDung.textWrappingMode = TextWrappingModes.Normal;
        noiDung.enableAutoSizing = true;
        noiDung.fontSizeMin = 17f;
        noiDung.fontSizeMax = 24f;
        noiDung.lineSpacing = 8f;
        RectTransform nr = noiDung.rectTransform;
        nr.anchorMin = Vector2.zero;
        nr.anchorMax = Vector2.one;
        nr.offsetMin = new Vector2(50f, 115f);
        nr.offsetMax = new Vector2(-50f, -100f);

        GameObject closeObj = new GameObject("NutClose", typeof(RectTransform), typeof(Image), typeof(Button));
        closeObj.transform.SetParent(khung.transform, false);
        RectTransform cr = closeObj.GetComponent<RectTransform>();
        cr.anchorMin = cr.anchorMax = new Vector2(0.5f, 0f);
        cr.pivot = new Vector2(0.5f, 0f);
        cr.anchoredPosition = new Vector2(0f, 26f);
        cr.sizeDelta = new Vector2(240f, 64f);
        closeObj.GetComponent<Image>().color = new Color(0.28f, 0.31f, 0.36f, 0.96f);
        closeObj.GetComponent<Button>().onClick.AddListener(() => panelLichSu.SetActive(false));

        TMP_Text closeTxt = TaoChu("Label", closeObj.transform, 30f, Color.white, TextAlignmentOptions.Center);
        closeTxt.text = "CLOSE";
        GiangDay(closeTxt.rectTransform);

        panelLichSu.SetActive(false);
    }

    private void MoBangLichSu()
    {
        if (panelLichSu == null) return;

        MatchHistoryData data = DocDuLieu();
        TMP_Text noiDung = panelLichSu.transform.Find("Khung/NoiDung")?.GetComponent<TMP_Text>();

        if (noiDung != null)
        {
            float tyLeThang = data.tongTran > 0 ? (data.soTranThang * 100f / data.tongTran) : 0f;
            StringBuilder sb = new StringBuilder();
            sb.AppendLine($"<b>TOTAL MATCHES:</b> {data.tongTran}   |   <b>WINS:</b> {data.soTranThang}   |   <b>WIN RATE:</b> {tyLeThang:0.#}%\n");

            if (data.danhSach.Count == 0)
            {
                sb.AppendLine("No matches played yet. Finish a race to record your history!");
            }
            else
            {
                int hienThi = Mathf.Min(data.danhSach.Count, 10);
                for (int i = 0; i < hienThi; i++)
                {
                    MatchRecord r = data.danhSach[i];
                    string mauKQ = r.ketQua == "WIN" ? "#7EE787" : "#F85149";
                    sb.AppendLine($"<b>{i + 1}.</b> [{r.thoiGian}]  <b>{r.tenMap}</b>  ·  {r.tenXe}  ({r.cheDo})  —  <b><color={mauKQ}>{r.ketQua}</color></b>  (+{r.xuNhanDuoc} COINS)");
                }
            }

            noiDung.text = sb.ToString();
        }

        panelLichSu.SetActive(true);
    }

    private static TMP_Text TaoChu(string ten, Transform cha, float size, Color mau, TextAlignmentOptions align)
    {
        GameObject o = new GameObject(ten, typeof(RectTransform));
        o.transform.SetParent(cha, false);
        TextMeshProUGUI t = o.AddComponent<TextMeshProUGUI>();
        t.fontSize = size;
        t.fontStyle = FontStyles.Bold;
        t.color = mau;
        t.alignment = align;
        return t;
    }

    private static void GiangDay(RectTransform r)
    {
        r.anchorMin = Vector2.zero;
        r.anchorMax = Vector2.one;
        r.offsetMin = Vector2.zero;
        r.offsetMax = Vector2.zero;
    }
}