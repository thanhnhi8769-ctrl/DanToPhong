using UnityEngine;

public static class DisplaySettingsBoot
{
    // Tắt VSync (vSyncCount = 0) để Application.targetFrameRate có hiệu lực và khóa FPS ở mức 60.
    // Nếu muốn chống xé hình (screen tearing) theo tần số màn hình, đổi vSyncCount = 1.
    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
    private static void Apply()
    {
        QualitySettings.vSyncCount = 0;
        Application.targetFrameRate = 60;
    }
}