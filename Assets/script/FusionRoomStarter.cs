using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Fusion;
using Fusion.Sockets;
using UnityEngine;

[DisallowMultipleComponent]
public sealed class FusionRoomStarter : MonoBehaviour, INetworkRunnerCallbacks
{
    public static FusionRoomStarter Instance { get; private set; }

    [SerializeField] private string tenPrefabVoice = "VoiceAvatar";

    private NetworkRunner runner;
    private bool daBatDau;
    private bool dangDoi;
    private bool runnerDaDung;
    private string phongDangChay = string.Empty;
    private float thuLai;

    private void Awake() { Instance = this; }

    private void Update()
    {
        if (dangDoi || LauncherArgs.IsSpectating) return;

        string phong = (LauncherArgs.Room ?? string.Empty).Trim();
        if (string.IsNullOrEmpty(phong)) return;

        if (!daBatDau)
        {
            if (Time.unscaledTime >= thuLai) _ = KhoiChayPhongAsync();
            return;
        }

        if (phongDangChay.Length > 0 && phong != phongDangChay)
            _ = DoiPhongAsync();
    }

    private void OnDestroy()
    {
        if (Instance == this) Instance = null;
        if (runner != null && runner.IsRunning) _ = runner.Shutdown(false);
    }

    private async Task DoiPhongAsync()
    {
        dangDoi = true;
        try
        {
            Debug.Log("[Fusion voice] Đổi phòng: " + phongDangChay + " -> " + LauncherArgs.Room);
            phongDangChay = string.Empty;
            daBatDau = false;
        }
        finally
        {
            dangDoi = false;
        }
        await Task.CompletedTask;
    }

    public static string TrangThaiSpawn = "chưa spawn";

    public async Task KhoiChayPhongAsync()
    {
        if (daBatDau) return;
        daBatDau = true;

        string phong = (LauncherArgs.Room ?? string.Empty).Trim();
        if (string.IsNullOrEmpty(phong)) { daBatDau = false; return; }

        if (runnerDaDung) await TaoLaiRunnerAsync();

        runner = GetComponent<NetworkRunner>();
        if (runner == null) runner = gameObject.AddComponent<NetworkRunner>();
        runner.ProvideInput = false;
        runner.AddCallbacks(this);

        NetworkSceneManagerDefault sceneManager = GetComponent<NetworkSceneManagerDefault>();
        if (sceneManager == null) sceneManager = gameObject.AddComponent<NetworkSceneManagerDefault>();

        string tenPhong = "DTP_" + phong;
        runnerDaDung = true;
        StartGameResult result = await runner.StartGame(new StartGameArgs
        {
            GameMode = GameMode.Shared,
            SessionName = tenPhong,
            PlayerCount = 4,
            SceneManager = sceneManager
        });

        if (!result.Ok)
        {
            TrangThaiSpawn = "StartGame lỗi: " + result.ShutdownReason;
            Debug.LogError($"[Fusion voice] Không vào được phòng '{tenPhong}': {result.ShutdownReason}");
            daBatDau = false;
            thuLai = Time.unscaledTime + 3f;
            return;
        }

        phongDangChay = phong;

        NetworkObject prefab = Resources.Load<NetworkObject>(tenPrefabVoice);
        if (prefab == null)
        {
            TrangThaiSpawn = "thiếu Resources/" + tenPrefabVoice;
            Debug.LogError("[Fusion voice] Thiếu Resources/" + tenPrefabVoice);
            return;
        }
        var voice = GetComponent<Photon.Voice.Fusion.FusionVoiceClient>();
        float het = Time.unscaledTime + 5f;
        while (voice != null && voice.Client != null && !voice.Client.InRoom && Time.unscaledTime < het)
            await Task.Yield();

        try
        {
            NetworkObject avatar = runner.Spawn(prefab, Vector3.zero, Quaternion.identity, runner.LocalPlayer);
            TrangThaiSpawn = avatar != null ? "spawn OK" : "spawn trả về null";
        }
        catch (System.Exception ex)
        {
            TrangThaiSpawn = "spawn lỗi: " + ex.Message;
            Debug.LogError("[Fusion voice] Spawn lỗi: " + ex);
            return;
        }

        Debug.Log("[Fusion voice] Đã vào phòng " + tenPhong);
    }
    // Runner không dùng lại được sau Shutdown, nên huỷ rồi tạo mới cùng với voice client.
    private async Task TaoLaiRunnerAsync()
    {
        var voiceCu = GetComponent<Photon.Voice.Fusion.FusionVoiceClient>();
        Photon.Voice.Unity.Recorder rec = voiceCu != null
            ? voiceCu.PrimaryRecorder
            : GetComponent<Photon.Voice.Unity.Recorder>();
        
        if (runner != null && runner.IsRunning) await runner.Shutdown(false);

        if (voiceCu != null) Destroy(voiceCu);
        await Task.Yield();
        await Task.Yield();

        if (runner != null) Destroy(runner);
        await Task.Yield();
        await Task.Yield();

        runner = gameObject.AddComponent<NetworkRunner>();
        var voiceMoi = gameObject.AddComponent<Photon.Voice.Fusion.FusionVoiceClient>();
        voiceMoi.PrimaryRecorder = rec;
        

    }

    public void OnPlayerJoined(NetworkRunner runner, PlayerRef player) { }
    public void OnPlayerLeft(NetworkRunner runner, PlayerRef player) { }
    public void OnInput(NetworkRunner runner, NetworkInput input) { }
    public void OnInputMissing(NetworkRunner runner, PlayerRef player, NetworkInput input) { }
    public void OnShutdown(NetworkRunner runner, ShutdownReason shutdownReason) { }
    public void OnConnectedToServer(NetworkRunner runner) { }
    public void OnDisconnectedFromServer(NetworkRunner runner, NetDisconnectReason reason) { }
    public void OnConnectRequest(NetworkRunner runner, NetworkRunnerCallbackArgs.ConnectRequest request, byte[] token) { }
    public void OnConnectFailed(NetworkRunner runner, NetAddress remoteAddress, NetConnectFailedReason reason) { }
    public void OnSessionListUpdated(NetworkRunner runner, List<SessionInfo> sessionList) { }
    public void OnCustomAuthenticationResponse(NetworkRunner runner, Dictionary<string, object> data) { }
    public void OnHostMigration(NetworkRunner runner, HostMigrationToken hostMigrationToken) { }
    public void OnReliableDataProgress(NetworkRunner runner, PlayerRef player, ReliableKey key, float progress) { }
    public void OnSceneLoadDone(NetworkRunner runner) { }
    public void OnSceneLoadStart(NetworkRunner runner) { }
    public void OnObjectExitAOI(NetworkRunner runner, NetworkObject obj, PlayerRef player) { }
    public void OnObjectEnterAOI(NetworkRunner runner, NetworkObject obj, PlayerRef player) { }
    void INetworkRunnerCallbacks.OnReliableDataReceived(NetworkRunner runner, PlayerRef player, ReliableKey key, ReadOnlySpan<byte> data) { }
}