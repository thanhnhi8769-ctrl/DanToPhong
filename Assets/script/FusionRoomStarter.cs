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

    private void Awake() { Instance = this; }

    private async void Start()
    {
        if (string.IsNullOrWhiteSpace(LauncherArgs.Room) || LauncherArgs.IsSpectating)
            return;
        await KhoiChayPhongAsync();
    }

    private void OnDestroy()
    {
        if (Instance == this) Instance = null;
        if (runner != null && runner.IsRunning) _ = runner.Shutdown(false);
    }

    public async Task KhoiChayPhongAsync()
    {
        if (daBatDau) return;
        daBatDau = true;

        runner = GetComponent<NetworkRunner>();
        if (runner == null) runner = gameObject.AddComponent<NetworkRunner>();
        runner.ProvideInput = false;
        runner.AddCallbacks(this);

        NetworkSceneManagerDefault sceneManager = GetComponent<NetworkSceneManagerDefault>();
        if (sceneManager == null) sceneManager = gameObject.AddComponent<NetworkSceneManagerDefault>();

        string tenPhong = "DTP_" + LauncherArgs.Room.Trim();
        StartGameResult result = await runner.StartGame(new StartGameArgs
        {
            GameMode = GameMode.Shared,
            SessionName = tenPhong,
            PlayerCount = 4,
            SceneManager = sceneManager
        });

        if (!result.Ok)
        {
            Debug.LogError($"[Fusion voice] Không vào được phòng '{tenPhong}': {result.ShutdownReason}");
            daBatDau = false;
            return;
        }

        NetworkObject prefab = Resources.Load<NetworkObject>(tenPrefabVoice);
        if (prefab == null)
        {
            Debug.LogError("[Fusion voice] Thiếu Resources/" + tenPrefabVoice);
            return;
        }
        runner.Spawn(prefab, Vector3.zero, Quaternion.identity, runner.LocalPlayer);
        Debug.Log("[Fusion voice] Đã vào phòng " + tenPhong);
    }

    public void OnPlayerJoined(NetworkRunner runner, PlayerRef player) { }
    public void OnPlayerLeft(NetworkRunner runner, PlayerRef player) { }
    public void OnInput(NetworkRunner runner, NetworkInput input) { }
    public void OnInputMissing(NetworkRunner runner, PlayerRef player, NetworkInput input) { }
    public void OnShutdown(NetworkRunner runner, ShutdownReason shutdownReason) { daBatDau = false; }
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