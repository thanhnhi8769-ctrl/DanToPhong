using UnityEngine;

public class MiniMapFollow : MonoBehaviour
{
    public Transform player; // Kéo xe vào đây (hoặc để trống để tự tìm "XE_CUA_TOI")
    public float height = 50f; // Độ cao của camera so với xe
    public bool rotateWithPlayer = false;

    private MinimapController minimapController;

    private void Awake()
    {
        minimapController = GetComponent<MinimapController>();
    }

    private void LateUpdate()
    {
        // MinimapController owns follow behavior when both legacy scripts are on this camera.
        if (minimapController != null) return;

        if (player == null)
        {
            GameObject localCar = GameObject.Find("XE_CUA_TOI");
            if (localCar != null)
                player = localCar.transform;
        }

        if (player != null)
        {
            Vector3 newPosition = player.position;
            newPosition.y = height; // Giữ nguyên độ cao
            transform.position = newPosition;

            if (rotateWithPlayer)
                transform.rotation = Quaternion.Euler(90f, player.eulerAngles.y, 0f);
        }
    }
}