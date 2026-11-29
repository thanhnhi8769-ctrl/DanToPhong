using System.Collections;
using UnityEngine;
using UnityEngine.UI;
using TMPro;

// Bộ đếm chờ giữa 2 lần vào game. Biến static nên không mất khi đổi scene.
public static class VaoGameCooldown
{
    // Chỉnh trong Inspector của LobbyCountdownUI (script đó gán vào đây khi chạy)
    public static float ThoiGianChoSauKhiThoat = 3f;

    // true trong lúc đếm ngược TRƯỚC KHI vào scene game
    public static bool DangDemNguoc = false;

    private static float hetHan = 0f;

    public static void BatDau()
    {
        BatDau(ThoiGianChoSauKhiThoat);
    }

    public static void BatDau(float giay)
    {
        float safeGiay = Mathf.Max(0f, giay);
        hetHan = Mathf.Max(hetHan, Time.unscaledTime + safeGiay);
    }

    public static float ConLai
    {
        get
        {
            float c = hetHan - Time.unscaledTime;
            return c > 0f ? c : 0f;
        }
    }

    public static bool DangCho
    {
        get { return DangDemNguoc || ConLai > 0f; }
    }
}

// Gắn vào 1 object trong scene lobby: kéo các nút vào game (Start / Join / Create...) và 1 TMP_Text hiển thị số giây.
public class LobbyCountdownUI : MonoBehaviour
{
    public Button[] cacNutVaoGame;
    public TMP_Text chuDemNguoc;
    public string mauChu = "Please wait {0}s for the game to reload...";
    public string chuDangKetNoi = "Reconnecting...";

    [Header("Thời gian (giây)")]
    [Tooltip("Đếm ngược TRƯỚC KHI vào scene game (gọi DemNguocRoiVao từ nút Start / Join)")]
    public float thoiGianDemNguocTruocKhiVao = 3f;
    [Tooltip("Chờ ở lobby SAU KHI thoát khỏi game, để game kịp dọn và tải lại")]
    public float thoiGianChoSauKhiThoat = 3f;
    public string mauChuVao = "Entering game in {0}s...";

    private bool dangKhoa = false;
    private bool dangDem = false;
    private int giayCuoi = -1;
    private Coroutine demNguocRoutine;

    private void Awake()
    {
        VaoGameCooldown.ThoiGianChoSauKhiThoat = Mathf.Max(0f, thoiGianChoSauKhiThoat);
    }

    private void OnEnable()
    {
        VaoGameCooldown.DangDemNguoc = false;
        dangDem = false;
        giayCuoi = -1;
        CapNhat(true);
    }

    private void OnDisable()
    {
        if (demNguocRoutine != null)
        {
            StopCoroutine(demNguocRoutine);
            demNguocRoutine = null;
        }
        dangDem = false;
        VaoGameCooldown.DangDemNguoc = false;
    }

    private void OnDestroy()
    {
        VaoGameCooldown.DangDemNguoc = false;
    }

    // Gọi từ nút vào game: countdown local trước khi tải scene đã chọn.
    public void DemNguocRoiVao(System.Action vaoGame)
    {
        if (dangDem || VaoGameCooldown.DangCho) return;
        if (demNguocRoutine != null)
            StopCoroutine(demNguocRoutine);
        demNguocRoutine = StartCoroutine(ChayDemNguoc(vaoGame));
    }

    private static string DinhDangAnToan(string template, int giay, string fallbackPrefix)
    {
        if (string.IsNullOrEmpty(template))
            return $"{fallbackPrefix} {giay}s...";
        try
        {
            return string.Format(template, giay);
        }
        catch (System.FormatException)
        {
            return $"{template} ({giay}s)";
        }
    }

    private IEnumerator ChayDemNguoc(System.Action vaoGame)
    {
        dangDem = true;
        VaoGameCooldown.DangDemNguoc = true;
        giayCuoi = -1;
        CapNhat(true);

        if (chuDemNguoc != null) chuDemNguoc.gameObject.SetActive(true);

        float tongThoiGian = Mathf.Max(0f, thoiGianDemNguocTruocKhiVao);
        int giayHienThi = -1;
        for (float t = tongThoiGian; t > 0f; t -= Time.unscaledDeltaTime)
        {
            int g = Mathf.CeilToInt(t);
            if (g != giayHienThi && chuDemNguoc != null)
            {
                giayHienThi = g;
                chuDemNguoc.text = DinhDangAnToan(mauChuVao, g, "Entering game in");
            }
            yield return null;
        }

        // Giữ nút khóa tới khi scene đổi (DangDemNguoc chỉ được reset khi lobby mở lại)
        try
        {
            vaoGame?.Invoke();
        }
        catch (System.Exception ex)
        {
            Debug.LogError("[LobbyCountdownUI] Could not enter the selected scene: " + ex.Message);
            dangDem = false;
            VaoGameCooldown.DangDemNguoc = false;
            demNguocRoutine = null;
            if (chuDemNguoc != null) chuDemNguoc.text = "Could not load the scene. Please try again.";
            CapNhat(true);
            yield break;
        }

        // Phòng khi nạp scene thất bại: sau 8 giây mở khóa lại để không kẹt nút
        yield return new WaitForSecondsRealtime(8f);
        dangDem = false;
        VaoGameCooldown.DangDemNguoc = false;
        demNguocRoutine = null;
        CapNhat(true);
    }

    private void Update()
    {
        CapNhat(false);
    }

    private void CapNhat(bool ep)
    {
        bool cho = VaoGameCooldown.DangCho;

        if (cho != dangKhoa || ep)
        {
            dangKhoa = cho;
            if (cacNutVaoGame != null)
            {
                for (int i = 0; i < cacNutVaoGame.Length; i++)
                    if (cacNutVaoGame[i] != null) cacNutVaoGame[i].interactable = !cho;
            }

            if (chuDemNguoc != null && chuDemNguoc.gameObject.activeSelf != cho)
                chuDemNguoc.gameObject.SetActive(cho);

            giayCuoi = -1;
        }

        if (dangDem) return;
        if (!cho || chuDemNguoc == null) return;

        float conLai = VaoGameCooldown.ConLai;
        int giay = Mathf.CeilToInt(conLai);
        if (giay == giayCuoi) return;
        giayCuoi = giay;

        chuDemNguoc.text = giay > 0
            ? DinhDangAnToan(mauChu, giay, "Please wait")
            : chuDangKetNoi;
    }
}