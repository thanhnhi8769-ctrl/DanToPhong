using UnityEngine;
using UnityEngine.SceneManagement;

// Gắn vào 1 GameObject trong scene "menu", rồi kéo nút:
//   PLAY -> OnClick -> MenuUI.Play
//   SHOP -> OnClick -> MenuUI.Shop
//   QUIT -> OnClick -> MenuUI.Quit
// Menu là trung tâm: Shop/Select/Lobby thoát đều quay về đây. Chỉ QUIT ở đây mới thoát game.
public class MenuUI : MonoBehaviour
{
    public string scenePlay = SceneNames.Lobby;
    public string sceneShop = SceneNames.Shop;

    private void Start()
    {
        Time.timeScale = 1f;
        Cursor.lockState = CursorLockMode.None;
        Cursor.visible = true;
    }

    public void Play() { ChuyenScene(scenePlay); }
    public void Shop() { ChuyenScene(sceneShop); }

    public void Quit() { DieuHuong.Thoat(); }

    private void ChuyenScene(string tenScene)
    {
        Time.timeScale = 1f;
        if (string.IsNullOrWhiteSpace(tenScene) || !Application.CanStreamedLevelBeLoaded(tenScene))
        {
            Debug.LogWarning($"[MenuUI] Scene '{tenScene}' is missing or not in Build Settings.");
            return;
        }

        SceneManager.LoadScene(tenScene);
    }
}