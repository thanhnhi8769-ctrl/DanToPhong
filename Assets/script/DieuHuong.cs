using UnityEngine;
using UnityEngine.SceneManagement;

public static class DieuHuong
{
    // Các scene (Shop, Select, Lobby...) "thoát" = quay về scene menu, KHÔNG thoát game.
    public static void VeMenu(string sceneMenu = SceneNames.Menu)
    {
        Time.timeScale = 1f;
        Cursor.lockState = CursorLockMode.None;
        Cursor.visible = true;

        string target = string.IsNullOrWhiteSpace(sceneMenu) ? SceneNames.Menu : sceneMenu;
        if (Application.CanStreamedLevelBeLoaded(target))
        {
            SceneManager.LoadScene(target);
        }
        else
        {
            Debug.LogError($"[DieuHuong] Scene '{target}' is not available in Build Settings.");
        }
    }

    // Chỉ nút QUIT ở menu mới gọi hàm này: thoát game, launcher hiện lại.
    public static void Thoat()
    {
        Time.timeScale = 1f;
#if UNITY_EDITOR
        UnityEditor.EditorApplication.isPlaying = false;
#else
        Application.Quit();
#endif
    }
}