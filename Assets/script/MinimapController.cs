using UnityEngine;
using UnityEngine.UI;

#if ENABLE_INPUT_SYSTEM
using UnityEngine.InputSystem;
#endif

[RequireComponent(typeof(Camera))]
public class MinimapController : MonoBehaviour
{
    [Header("Camera Minimap")]
    [SerializeField] private Camera minimapCam;

    [Header("Cài đặt bám theo xe")]
    public Transform targetXeCuaMinh;
    public float doCaoCamera = 40f;
    public bool xoayTheoHuongXe = false;

    [Header("Cài đặt Zoom")]
    public float mucZoomHienTai = 35f;
    public float zoomNhoNhat = 15f;
    public float zoomLonNhat = 90f;
    public float tocDoZoomPhim = 25f;
    public float buocZoomNut = 10f;

    [Header("Hiệu ứng Zoom")]
    public bool zoomMuot = true;
    public float tocDoZoomMuot = 40f;

    [Header("Tự tìm xe")]
    public bool tuTimXe = true;
    public float thoiGianTimXe = 1f;

    private float zoomMucTieu;
    private float thoiDiemTimXe;
    private float zoomMacDinh;

    private float MinZoom => Mathf.Min(zoomNhoNhat, zoomLonNhat);
    private float MaxZoom => Mathf.Max(zoomNhoNhat, zoomLonNhat);

    private void Awake()
    {
        if (minimapCam == null)
            minimapCam = GetComponent<Camera>();

        zoomMacDinh = mucZoomHienTai;
        mucZoomHienTai = Mathf.Clamp(mucZoomHienTai, MinZoom, MaxZoom);
        zoomMucTieu = mucZoomHienTai;
        ApDungZoomNgay();
    }

    private void Start()
    {
        TuDongGanNutZoom();
        TimXeCuaMinh();
        CauHinhLayerIconMinimap();
    }

    // Tự động tìm BtnZoomIn và BtnZoomOut trong Scene và gắn sự kiện bấm bằng code
    private void TuDongGanNutZoom()
    {
        foreach (Button btn in FindObjectsByType<Button>(FindObjectsInactive.Include, FindObjectsSortMode.None))
        {
            if (btn == null) continue;
            string ten = btn.gameObject.name.Trim();

            if (ten == "BtnZoomIn")
            {
                btn.onClick.RemoveListener(ZoomIn);
                btn.onClick.AddListener(ZoomIn);
            }
            else if (ten == "BtnZoomOut")
            {
                btn.onClick.RemoveListener(ZoomOut);
                btn.onClick.AddListener(ZoomOut);
            }
        }
    }

    private void LateUpdate()
    {
        if (targetXeCuaMinh == null && tuTimXe)
        {
            if (Time.unscaledTime >= thoiDiemTimXe)
            {
                thoiDiemTimXe = Time.unscaledTime + thoiGianTimXe;
                TimXeCuaMinh();
            }
        }

        CapNhatViTriCamera();
        XuLyZoomPhim();
        CapNhatZoom();
    }

    private void CapNhatViTriCamera()
    {
        if (targetXeCuaMinh == null)
            return;

        Vector3 viTriMoi = targetXeCuaMinh.position;
        viTriMoi.y += doCaoCamera;

        transform.position = viTriMoi;

        if (xoayTheoHuongXe)
        {
            transform.rotation = Quaternion.Euler(
                90f,
                targetXeCuaMinh.eulerAngles.y - 90f,
                0f
            );
        }
        else
        {
            transform.rotation = Quaternion.Euler(90f, 0f, 0f);
        }
    }

    public void ZoomIn()
    {
        zoomMucTieu -= buocZoomNut;
        GioiHanZoom();
        CapNhatNgayNeuCan();
    }

    public void ZoomOut()
    {
        zoomMucTieu += buocZoomNut;
        GioiHanZoom();
        CapNhatNgayNeuCan();
    }

    private static float LayCuonChuotY()
    {
#if ENABLE_INPUT_SYSTEM && !ENABLE_LEGACY_INPUT_MANAGER
        return Mouse.current != null ? Mouse.current.scroll.ReadValue().y / 120f : 0f;
#elif ENABLE_INPUT_SYSTEM
        float newScroll = Mouse.current != null ? Mouse.current.scroll.ReadValue().y / 120f : 0f;
        return Mathf.Abs(newScroll) > 0.0001f ? newScroll : Input.mouseScrollDelta.y;
#else
        return Input.mouseScrollDelta.y;
#endif
    }

    private static bool GiuPhimZoomIn()
    {
#if ENABLE_INPUT_SYSTEM && !ENABLE_LEGACY_INPUT_MANAGER
        var kb = Keyboard.current;
        return kb != null && (kb.equalsKey.isPressed || kb.numpadPlusKey.isPressed || kb.zKey.isPressed);
#elif ENABLE_INPUT_SYSTEM
        var kb = Keyboard.current;
        bool newPressed = kb != null && (kb.equalsKey.isPressed || kb.numpadPlusKey.isPressed || kb.zKey.isPressed);
        return newPressed || Input.GetKey(KeyCode.Equals) || Input.GetKey(KeyCode.KeypadPlus) || Input.GetKey(KeyCode.Z);
#else
        return Input.GetKey(KeyCode.Equals) || Input.GetKey(KeyCode.KeypadPlus) || Input.GetKey(KeyCode.Z);
#endif
    }

    private static bool GiuPhimZoomOut()
    {
#if ENABLE_INPUT_SYSTEM && !ENABLE_LEGACY_INPUT_MANAGER
        var kb = Keyboard.current;
        return kb != null && (kb.minusKey.isPressed || kb.numpadMinusKey.isPressed || kb.xKey.isPressed);
#elif ENABLE_INPUT_SYSTEM
        var kb = Keyboard.current;
        bool newPressed = kb != null && (kb.minusKey.isPressed || kb.numpadMinusKey.isPressed || kb.xKey.isPressed);
        return newPressed || Input.GetKey(KeyCode.Minus) || Input.GetKey(KeyCode.KeypadMinus) || Input.GetKey(KeyCode.X);
#else
        return Input.GetKey(KeyCode.Minus) || Input.GetKey(KeyCode.KeypadMinus) || Input.GetKey(KeyCode.X);
#endif
    }

    private void XuLyZoomPhim()
    {
        float cuonChuot = LayCuonChuotY();
        if (Mathf.Abs(cuonChuot) > 0.0001f)
        {
            zoomMucTieu -= cuonChuot * 5f;
            GioiHanZoom();
        }

        if (GiuPhimZoomIn())
        {
            zoomMucTieu -= tocDoZoomPhim * Time.unscaledDeltaTime;
            GioiHanZoom();
        }

        if (GiuPhimZoomOut())
        {
            zoomMucTieu += tocDoZoomPhim * Time.unscaledDeltaTime;
            GioiHanZoom();
        }
    }

    private void CapNhatZoom()
    {
        if (minimapCam == null)
            return;

        if (zoomMuot)
        {
            mucZoomHienTai = Mathf.MoveTowards(
                mucZoomHienTai,
                zoomMucTieu,
                tocDoZoomMuot * Time.unscaledDeltaTime
            );
        }
        else
        {
            mucZoomHienTai = zoomMucTieu;
        }

        ApDungZoomNgay();
    }

    private void ApDungZoomNgay()
    {
        if (minimapCam == null)
            return;

        mucZoomHienTai = Mathf.Clamp(mucZoomHienTai, MinZoom, MaxZoom);

        if (minimapCam.orthographic)
            minimapCam.orthographicSize = mucZoomHienTai;
        else
            minimapCam.fieldOfView = mucZoomHienTai;
    }
    private void CauHinhLayerIconMinimap()
    {
        int layer = LayerMask.NameToLayer("Minimap");
        if (layer < 0)
        {
            Debug.LogWarning("[Minimap] Chưa tạo layer 'Minimap' trong Tags and Layers.");
            return;
        }

        int bit = 1 << layer;
        if (minimapCam != null) minimapCam.cullingMask |= bit;      // minimap thấy icon

        Camera main = Camera.main;
        if (main != null && main != minimapCam)
            main.cullingMask &= ~bit;                               // camera chính không thấy icon
    }

    private void CapNhatNgayNeuCan()
    {
        if (!zoomMuot)
        {
            mucZoomHienTai = zoomMucTieu;
            ApDungZoomNgay();
        }
    }

    private void GioiHanZoom()
    {
        zoomMucTieu = Mathf.Clamp(zoomMucTieu, MinZoom, MaxZoom);
    }

    public void TimXeCuaMinh()
    {
        if (targetXeCuaMinh != null)
            return;

        GameObject xeCuaToi = GameObject.Find("XE_CUA_TOI");
        if (xeCuaToi != null)
        {
            targetXeCuaMinh = xeCuaToi.transform;
            Debug.Log("[Minimap] Đã tìm thấy xe của người chơi.");
            return;
        }

        scooter[] tatCaXe = FindObjectsByType<scooter>(FindObjectsSortMode.None);
        foreach (scooter xe in tatCaXe)
        {
            if (xe == null)
                continue;

            scooter controller = xe.GetComponentInParent<scooter>();
            if (controller != null && !controller.IsRemoteControlled)
            {
                targetXeCuaMinh = xe.transform;
                Debug.Log("[Minimap] Đã tìm thấy xe của người chơi.");
                return;
            }
        }
    }

    public void ResetZoom()
    {
        zoomMucTieu = Mathf.Clamp(zoomMacDinh, MinZoom, MaxZoom);

        if (!zoomMuot)
        {
            mucZoomHienTai = zoomMucTieu;
            ApDungZoomNgay();
        }
    }
}