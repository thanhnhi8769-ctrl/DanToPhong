using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;
using Unity.Cinemachine;
using TMPro;
using UnityEngine.UI;

public sealed class TcpGameplaySync : MonoBehaviour
{
    private readonly Dictionary<int, PlayerReplica> replicas = new Dictionary<int, PlayerReplica>();
    private readonly Dictionary<int, int> userBySlot = new Dictionary<int, int>();
    private NetClient stateChannel;
    private readonly UdpMovementChannel udpChannel = new UdpMovementChannel();
    private readonly CancellationTokenSource lifetime = new CancellationTokenSource();
    private GameObject localCar;
    private int tickRate = 20;
    private bool configured;
    private bool raceNetworkingStarted;
    private float nextWarningTime;
    private ushort clientSequence;
    private bool finishEventRaised;
    private bool streamReady;
    private bool streamStarting;
    private float nextStreamAttempt;
    private bool udpReady;
    private bool udpStarting;
    private bool tcpFallback;
    private uint udpSessionId;
    private int udpPort;
    private TextMeshProUGUI transportStatus;
    private GameManager gameManager;
    private bool eliminationStateSent;
    private bool dungFusion;
    private Fusion.NetworkRunner fusionRunner;
    private bool DungXeTcp
    {
        get { return true; }
    }
    private int dbgSent, dbgUdpRx, dbgSnapRx, dbgEvt;
    private string dbgLastEvt = "-";
    private string dbgErr = "-";

    public static event Action<string> GameFinished;
    public static event Action<Resp> GameResultReceived;
    public static event Action<int> CheckpointCollected;
    public static event Action<string> PlayerEliminated;
    public static event Action<string, string> PlayerDisconnected;
    public static event Action<int, int> RoomReadyCountChanged;
    public static int SoNguoiTrongPhong { get; private set; }
    public static int SoNguoiSanSang { get; private set; }

    public static void UpdateReadyCounts(Resp response)
    {
        if (response == null || response.roomPlayers == null) return;
        int dem = 0, demSanSang = 0;
        foreach (RoomPlayerDto p in response.roomPlayers)
        {
            if (p == null) continue;
            dem++;
            if (p.isRaceReady) demSanSang++;
        }
        if (dem != SoNguoiTrongPhong || demSanSang != SoNguoiSanSang)
        {
            SoNguoiTrongPhong = dem;
            SoNguoiSanSang = demSanSang;
            RoomReadyCountChanged?.Invoke(SoNguoiSanSang, SoNguoiTrongPhong);
        }
    }

    private NetClient StateChannel
    {
        get
        {
            if (stateChannel == null)
                stateChannel = NetClient.GetOrCreate();
            return stateChannel;
        }
    }

    public void ConfigureLocalCar(GameObject car, int vehicleIndex, int updatesPerSecond)
    {
        if (configured || car == null)
            return;

        configured = true;
        localCar = car;
        dungFusion = false;

        foreach (var p in replicas.Values)
            if (p.Object != null) BoVaCham(p.Object, localCar);

        tickRate = Mathf.Clamp(updatesPerSecond, 15, 20);

        scooter controls = localCar.GetComponent<scooter>();
        Rigidbody body = localCar.GetComponent<Rigidbody>();
        if (body != null)
        {
            bool lockPhysics = controls != null && controls.IsRemoteControlled;
            body.isKinematic = lockPhysics;
            if (lockPhysics)
                body.useGravity = false;
        }
    }

    public void ConfigureRoomState(Resp response)
    {
        if (response == null)
            return;

        udpSessionId = response.udpSessionId;
        udpPort = response.udpPort > 0 ? response.udpPort : LauncherArgs.UdpPort;
        userBySlot.Clear();
        if (response.roomPlayers != null)
        {
            foreach (RoomPlayerDto player in response.roomPlayers)
            {
                if (player != null && player.userId != 0 && player.spawnIndex is >= 0 and <= 3)
                    userBySlot[player.spawnIndex] = player.userId;
            }
        }

        int dem = 0;
        int demSanSang = 0;
        if (response.roomPlayers != null)
        {
            foreach (RoomPlayerDto p in response.roomPlayers)
            {
                if (p == null)
                    continue;
                dem++;
                if (p.isRaceReady)
                    demSanSang++;
            }
        }
        SoNguoiTrongPhong = dem;
        SoNguoiSanSang = demSanSang;
        RoomReadyCountChanged?.Invoke(SoNguoiSanSang, SoNguoiTrongPhong);
        

        if (udpSessionId != 0 && !udpReady && !udpStarting && !tcpFallback)
        {
            udpStarting = true;
            _ = InitializeUdpChannelAsync(lifetime.Token);
        }
        if (!DungXeTcp) return;
        if (response.roomPlayers != null)
        {
            foreach (RoomPlayerDto player in response.roomPlayers)
            {
                if (player == null || player.userId == 0 || IsLocalUser(player.username))
                    continue;

                PlayerReplica replica = GetReplica(player.userId, null, false);
                if (replica.Object == null)
                {
                    var fallbackState = new GamePlayerDto
                    {
                        userId = player.userId,
                        username = player.username,
                        spawnIndex = player.spawnIndex,
                        vehicleIndex = player.vehicleIndex
                    };
                    replica.Object = CreateRemoteCar(fallbackState);
                }
            }
        }

        if (response.gamePlayers == null)
            return;

        foreach (GamePlayerDto state in response.gamePlayers)
        {
            if (state == null || state.userId == 0 || IsLocalUser(state.username))
                continue;

            PlayerReplica replica = GetReplica(state.userId, null, false);
            if (replica.Object == null)
                replica.Object = CreateRemoteCar(state);
            if (replica.Object == null)
                continue;

           
        }
    }

    public void BeginRaceNetworking()
    {
        if (!configured || raceNetworkingStarted || localCar == null)
            return;

        raceNetworkingStarted = true;
        if (udpSessionId == 0)
            tcpFallback = true;
        _ = SendInputLoopAsync(lifetime.Token);
        try { EnsureStatusLabel(); }
        catch (Exception ex) { Debug.LogWarning("[TCP gameplay] Status label failed: " + ex.Message); }
    }

    public void ConfigureSpectator()
    {
        if (configured)
            return;
        configured = true;
        _ = SpectatorStreamLoopAsync(lifetime.Token);
    }

    public Task<Resp> SendGameEventAsync(Req gameEvent)
    {
        return StateChannel.SendEventAsync(gameEvent);
    }

    private async Task SendInputLoopAsync(CancellationToken token)
    {
        float interval = 1f / tickRate;
        try
        {
            while (this != null && configured && localCar != null && !token.IsCancellationRequested)
            {
                if (ServerClient.Ready)
                {
                    if (!streamReady && !streamStarting && Time.unscaledTime >= nextStreamAttempt)
                    {
                        streamStarting = true;
                        try
                        {
                            await StateChannel.StartReceivingAsync();
                            if (this == null || token.IsCancellationRequested) return;
                            streamReady = true;
                        }
                        catch (OperationCanceledException) when (token.IsCancellationRequested)
                        {
                            return;
                        }
                        catch (Exception ex)
                        {
                            nextStreamAttempt = Time.unscaledTime + 5f;
                            Debug.LogWarning("[TCP gameplay] Snapshot subscription failed: " + ex.GetType().Name);
                        }
                        finally
                        {
                            streamStarting = false;
                        }
                    }

                    if (this == null || token.IsCancellationRequested || localCar == null)
                        return;

                    if (udpReady || tcpFallback)
                    {
                        try
                        {
                            ushort sequence = unchecked(++clientSequence);
                            ReadLocalState(out Vector3 position, out float yaw, out float speed, out bool eliminated);
                            if (!eliminated || !eliminationStateSent)
                            {
                                if (udpReady)
                                    await udpChannel.SendStateAsync(sequence, position.x, position.y, position.z,
                                        yaw, speed, eliminated, token);
                                else
                                    await SendTcpStateAsync(sequence, position, yaw, speed, eliminated);
                                eliminationStateSent |= eliminated;
                                dbgSent++;
                            }
                        }
                        catch (OperationCanceledException) when (token.IsCancellationRequested)
                        {
                            return;
                        }
                        catch (Exception ex)
                        {
                            dbgErr = ex.Message.Length > 60 ? ex.Message.Substring(0, 60) : ex.Message;
                            udpChannel.Dispose();
                            udpReady = false;
                            tcpFallback = true;
                            if (this != null && Time.unscaledTime >= nextWarningTime)
                            {
                                nextWarningTime = Time.unscaledTime + 5f;
                                Debug.LogWarning("[UDP gameplay] State send failed; using TCP fallback: " + ex.GetType().Name);
                            }
                        }
                    }
                }

                await Task.Delay(TimeSpan.FromSeconds(interval * 0.7f), token);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            Debug.LogException(ex);
            if (this != null)
                Debug.LogWarning("[TCP gameplay] Input loop stopped because of a network error.");
        }
    }

    private async Task InitializeUdpChannelAsync(CancellationToken token)
    {
        try
        {
            bool bound = await udpChannel.BindAsync(udpSessionId, udpPort, token);
            if (this == null || token.IsCancellationRequested) return;
            udpReady = bound;
            tcpFallback = !udpReady;
            if (tcpFallback)
            {
                udpChannel.Dispose();
                Debug.LogWarning("[UDP gameplay] HELLO timed out; using TCP fallback.");
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            tcpFallback = true;
            Debug.LogWarning("[UDP gameplay] HELLO handshake failed; using TCP fallback: " + ex.GetType().Name);
        }
        finally
        {
            udpStarting = false;
        }
    }

    private async Task SpectatorStreamLoopAsync(CancellationToken token)
    {
        try
        {
            while (this != null && configured && !token.IsCancellationRequested)
            {
                if (ServerClient.Ready && !streamReady && !streamStarting && Time.unscaledTime >= nextStreamAttempt)
                {
                    streamStarting = true;
                    try
                    {
                        await StateChannel.StartReceivingAsync();
                        if (this == null || token.IsCancellationRequested) return;
                        streamReady = true;
                    }
                    catch (OperationCanceledException) when (token.IsCancellationRequested)
                    {
                        return;
                    }
                    catch (Exception ex)
                    {
                        nextStreamAttempt = Time.unscaledTime + 5f;
                        Debug.LogWarning("[TCP gameplay] Spectator stream subscription failed: " + ex.GetType().Name);
                    }
                    finally
                    {
                        streamStarting = false;
                    }
                }

                await Task.Delay(TimeSpan.FromSeconds(0.25), token);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            Debug.LogException(ex);
            if (this != null)
                Debug.LogWarning("[TCP gameplay] Spectator stream loop stopped because of a network error.");
        }
    }

    private void ApplySnapshot(Resp response)
    {
        if (response == null)
            return;

        if (response.roomPlayers != null)
        {
            int dem = 0;
            int demSanSang = 0;
            foreach (RoomPlayerDto p in response.roomPlayers)
            {
                if (p == null)
                    continue;
                dem++;
                if (p.isRaceReady)
                    demSanSang++;
            }
            if (dem != SoNguoiTrongPhong || demSanSang != SoNguoiSanSang)
            {
                SoNguoiTrongPhong = dem;
                SoNguoiSanSang = demSanSang;
                RoomReadyCountChanged?.Invoke(SoNguoiSanSang, SoNguoiTrongPhong);
            }
        }
        if (!DungXeTcp) return;

        if (response.gamePlayers == null)
            return;

        foreach (GamePlayerDto state in response.gamePlayers)
        {
            if (state == null || state.userId == 0 || string.IsNullOrWhiteSpace(state.username) ||
                IsLocalUser(state.username))
                continue;

            if (state.isDisconnected)
            {
                RemoveRemotePlayer(state.userId);
                continue;
            }

            PlayerReplica replica = GetReplica(state.userId, null, false);
            if (replica.Object == null)
            {
                replica.Object = CreateRemoteCar(state);
                if (replica.Object == null)
                    return;
                if (LauncherArgs.IsSpectating)
                {
                    CinemachineCamera camera = FindFirstObjectByType<CinemachineCamera>();
                    if (camera != null)
                    {
                        Transform followTarget = replica.Object.transform.Find("pointFollowTarget");
                        camera.Target.TrackingTarget = followTarget != null ? followTarget : replica.Object.transform;
                    }
                }
            }

            if (replica.Object != null)
            {
                AddRemoteState(replica, state);
                RemoteCarController controller = replica.Object.GetComponent<RemoteCarController>();
                if (controller != null)
                    controller.SetEliminated(state.isEliminated);
            }
        }
    }
    private Vector3 DatXuongMatDuong(Vector3 goc)
    {
        RaycastHit[] hits = Physics.RaycastAll(goc + Vector3.up * 3f, Vector3.down, 40f, ~0,
            QueryTriggerInteraction.Ignore);

        bool co = false, laRoad = false;
        float tot = float.MaxValue;
        Vector3 diem = goc;

        foreach (RaycastHit h in hits)
        {
            if (localCar != null && h.collider.transform.IsChildOf(localCar.transform))
                continue;   // bỏ qua xe của mình
            bool road = h.collider.name.IndexOf("road", StringComparison.OrdinalIgnoreCase) >= 0;
            if (!co || (road && !laRoad) || (road == laRoad && h.distance < tot))
            {
                diem = h.point;
                tot = h.distance;
                laRoad = road;
                co = true;
            }
        }
        return co ? diem + Vector3.up * 0.05f : goc;
    }
    // Đảm bảo xe remote có collider thân xe (không phải trigger) và layer không bị bỏ qua va chạm
    private void DamBaoVaChamXeRemote(GameObject remote)
    {
        bool layerBoQua = localCar != null &&
            Physics.GetIgnoreLayerCollision(localCar.layer, remote.layer);
        if (layerBoQua)
            Physics.IgnoreLayerCollision(localCar.layer, remote.layer, false);

        int dem = 0;
        foreach (Collider c in remote.GetComponentsInChildren<Collider>(true))
        {
            if (!c.enabled || c.isTrigger || c is WheelCollider) continue;
            Vector3 s = c.bounds.size;
            if (s.x > 0.4f && s.z > 0.8f) dem++;
        }

        
        if (dem > 0) return;

        // Prefab không có collider thân xe dùng được: tự thêm 1 hộp bao quanh xe
        Renderer[] rs = remote.GetComponentsInChildren<Renderer>();
        if (rs.Length == 0) return;

        Quaternion goc = remote.transform.rotation;
        remote.transform.rotation = Quaternion.identity;
        Bounds b = rs[0].bounds;
        for (int i = 1; i < rs.Length; i++) b.Encapsulate(rs[i].bounds);

        BoxCollider box = remote.AddComponent<BoxCollider>();
        Vector3 ls = remote.transform.lossyScale;
        box.center = remote.transform.InverseTransformPoint(b.center);
        box.size = new Vector3(
            b.size.x / Mathf.Max(0.0001f, ls.x),
            b.size.y / Mathf.Max(0.0001f, ls.y),
            b.size.z / Mathf.Max(0.0001f, ls.z));
        remote.transform.rotation = goc;
    }

    private static Material arrowMat;

    private static Mesh arrowMesh;

    private void GanIconMinimap(GameObject remote)
    {
        int layer = LayerMask.NameToLayer("Minimap");
        if (layer < 0) return;

        if (arrowMesh == null)
        {
            arrowMesh = new Mesh();
            arrowMesh.vertices = new Vector3[]
            {
            new Vector3( 1.2f, 0f,  0.0f),
            new Vector3(-0.9f, 0f,  0.85f),
            new Vector3(-0.4f, 0f,  0.0f),
            new Vector3(-0.9f, 0f, -0.85f)
            };
            arrowMesh.triangles = new int[] { 0, 2, 1, 0, 3, 2 };
            arrowMesh.RecalculateNormals();
        }

        if (arrowMat == null)
        {
            Shader unlit = Shader.Find("Universal Render Pipeline/Unlit");
            if (unlit == null) unlit = Shader.Find("Unlit/Color");
            arrowMat = new Material(unlit);
            arrowMat.SetColor("_BaseColor", Color.red);
            arrowMat.color = Color.red;
        }

        GameObject arrow = new GameObject("MinimapArrow");
        arrow.layer = layer;
        arrow.transform.SetParent(remote.transform, false);
        arrow.transform.localPosition = new Vector3(0f, 3.5f, 0f);
        arrow.transform.localRotation = Quaternion.identity;
        arrow.transform.localScale = new Vector3(4.5f, 1f, 4.5f);
        arrow.AddComponent<MeshFilter>().sharedMesh = arrowMesh;
        arrow.AddComponent<MeshRenderer>().sharedMaterial = arrowMat;
    }
    private static void BoVaCham(GameObject x, GameObject y)
    {
        foreach (var a in x.GetComponentsInChildren<Collider>(true))
            foreach (var b in y.GetComponentsInChildren<Collider>(true))
                if (a != b) Physics.IgnoreCollision(a, b, true);
    }

    private GameObject CreateRemoteCar(GamePlayerDto state)
    {
        GameObject prefab = Resources.Load<GameObject>("Scooter");
        if (prefab == null) { Debug.LogError("[TCP gameplay] Resources/Scooter prefab is missing."); return null; }

        Vector3 position = new Vector3(state.positionX, state.positionY, state.positionZ);
        Quaternion rotation = Quaternion.Euler(state.rotationX, state.rotationY, state.rotationZ);

        if (position.sqrMagnitude < 0.0001f)
        {
            var gnm = FindFirstObjectByType<GameNetworkManager>();
            if (gnm != null && gnm.spawnPoints != null &&
                state.spawnIndex >= 0 && state.spawnIndex < gnm.spawnPoints.Length &&
                gnm.spawnPoints[state.spawnIndex] != null)
            {
                Transform sp = gnm.spawnPoints[state.spawnIndex];
                position = sp.position + Vector3.up * 0.1f;
                rotation = sp.rotation;
            }
            else if (localCar != null)
                position = localCar.transform.position + localCar.transform.right * (1.8f * Math.Max(1, state.spawnIndex + 1));
        }

        position = DatXuongMatDuong(position);
        GameObject remote = Instantiate(prefab, position, rotation);
        remote.name = "RemoteCar_" + state.userId + "_" + state.username;

        // Xoá icon minimap có sẵn trong prefab (chỉ giữ mũi tên đỏ tự tạo)
        foreach (Transform t in remote.GetComponentsInChildren<Transform>(true))
        {
            if (t != remote.transform && t.name.ToLowerInvariant().Contains("minimap"))
                Destroy(t.gameObject);
        }

        scooter controller = remote.GetComponent<scooter>();
        if (controller != null)
        {
            controller.SetRemoteControlled(true);
            controller.enabled = false;
            controller.ApDungMauXe(Mathf.Clamp(state.vehicleIndex, 0, 24));
        }

        foreach (var rb in remote.GetComponentsInChildren<Rigidbody>(true))
        {
            rb.isKinematic = true;
            rb.useGravity = false;
            rb.interpolation = RigidbodyInterpolation.Interpolate;
            rb.collisionDetectionMode = CollisionDetectionMode.ContinuousSpeculative;
        }
        foreach (var c in remote.GetComponentsInChildren<Collider>(true))
            c.enabled = !c.isTrigger;
        if (localCar != null) BoVaCham(remote, localCar);

        GanIconMinimap(remote);
        remote.AddComponent<RemoteCarController>();
        return remote;
    }
    private PlayerReplica GetReplica(int userId, GameObject target, bool isLocal)
    {
        if (!replicas.TryGetValue(userId, out PlayerReplica replica))
        {
            replica = new PlayerReplica { Object = target, IsLocal = isLocal };
            replicas.Add(userId, replica);
        }
        else if (target != null)
        {
            replica.Object = target;
        }
        return replica;
    }

    private static void AddRemoteState(PlayerReplica replica, GamePlayerDto state)
    {
        Vector3 pos = new Vector3(state.positionX, state.positionY, state.positionZ);
        if (pos.sqrMagnitude < 0.0001f) return;
        RemoteCarController controller = replica.Object.GetComponent<RemoteCarController>();
        if (controller == null)
            controller = replica.Object.AddComponent<RemoteCarController>();
        float speed = Mathf.Sqrt(state.velocityX * state.velocityX + state.velocityZ * state.velocityZ);
        controller.AddState(
            unchecked((ushort)state.sequence),
            state.serverTimestampMs,
            new Vector3(state.positionX, state.positionY, state.positionZ),
            state.rotationY,
            speed);
    }

    private void Update()
    {
        if (streamReady && stateChannel != null && !stateChannel.IsGameplayStreamConnected)
        {
            streamReady = false;
            nextStreamAttempt = Time.unscaledTime + 1f;
        }

        if (stateChannel != null)
        {
            while (stateChannel.TryDequeueEvent(out Resp gameEvent))
                ApplyGameEvent(gameEvent);
            while (stateChannel.TryDequeueSnapshot(out Resp snapshot))
            {
                dbgSnapRx++;
                ApplySnapshot(snapshot);
            }
        }

        ProcessUdpPeerStates();
        UpdateTransportStatus();
        List<int> remove = null;
        foreach (KeyValuePair<int, PlayerReplica> pair in replicas)
        {
            if (pair.Value.Object == null)
            {
                if (remove == null) remove = new List<int>();
                remove.Add(pair.Key);
            }
        }

        if (remove != null)
        {
            foreach (int id in remove)
                replicas.Remove(id);
        }
    }

    private void ProcessUdpPeerStates()
    {
        while (udpChannel.TryDequeuePacket(out byte[] datagram))
        {
            if (!DungXeTcp) continue;
            if (!DanToPhong.Protocol.UdpStatePacket.TryParse(datagram, out DanToPhong.Protocol.UdpStatePacket packet) ||
                packet.Type != DanToPhong.Protocol.UdpPacketType.PeerState ||
                packet.SessionId != udpSessionId)
                continue;

            dbgUdpRx++;
            if (!userBySlot.TryGetValue(packet.Slot, out int userId))
                continue;

            if (!replicas.TryGetValue(userId, out PlayerReplica replica) || replica.Object == null)
                continue;

            long serverNow = ClockSync.ServerNow();
            uint lowServerNow = unchecked((uint)serverNow);
            int timeDelta = unchecked((int)(packet.ServerTimeMs - lowServerNow));
            long packetServerTime = Math.Clamp(serverNow + timeDelta, serverNow - 1000L, serverNow + 250L);
            RemoteCarController controller = replica.Object.GetComponent<RemoteCarController>();
            if (controller != null)
            {
                controller.AddState(packet.Sequence, packetServerTime,
                    new Vector3(packet.X, packet.Y, packet.Z), packet.Yaw, packet.Speed);
            }
        }
    }

    private async Task SendTcpStateAsync(
        ushort sequence,
        Vector3 position,
        float yaw,
        float speed,
        bool eliminated)
    {
        Resp response = await ServerClient.CallAsync(new Req
        {
            command = "GAME_STATE",
            udpSessionId = udpSessionId,
            udpSequence = sequence,
            positionX = position.x,
            positionY = position.y,
            positionZ = position.z,
            rotationY = yaw,
            speed = speed,
            isEliminated = eliminated
        });
        if (response == null || !response.success)
            throw new IOException("Server rejected TCP fallback state: " + (response != null ? response.message : "empty response"));
    }

    private void ReadLocalState(out Vector3 position, out float yaw, out float speed, out bool eliminated)
    {
        position = localCar.transform.position;
        yaw = localCar.transform.eulerAngles.y;
        Rigidbody body = localCar.GetComponent<Rigidbody>();
        scooter controls = localCar.GetComponent<scooter>();
        speed = controls != null ? controls.NetworkSpeed :
            body != null ? body.linearVelocity.magnitude : 0f;
        if (gameManager == null)
            gameManager = FindFirstObjectByType<GameManager>();
        eliminated = gameManager != null && gameManager.daBiLoai;
    }

    private void EnsureStatusLabel()
    {
        return;
        if (transportStatus != null)
            return;

        GameObject canvasObject = new GameObject("NetworkStatusCanvas");
        Canvas canvas = canvasObject.AddComponent<Canvas>();
        canvas.renderMode = RenderMode.ScreenSpaceOverlay;
        canvas.sortingOrder = 100;
        canvasObject.AddComponent<CanvasScaler>();

        GameObject labelObject = new GameObject("NetworkStatus", typeof(RectTransform));
        labelObject.transform.SetParent(canvas.transform, false);
        RectTransform rect = labelObject.GetComponent<RectTransform>();
        rect.anchorMin = Vector2.one;
        rect.anchorMax = Vector2.one;
        rect.pivot = Vector2.one;
        rect.anchoredPosition = new Vector2(-20f, -20f);
        rect.sizeDelta = new Vector2(280f, 42f);
        transportStatus = labelObject.AddComponent<TextMeshProUGUI>();
        transportStatus.alignment = TextAlignmentOptions.TopRight;
        transportStatus.fontSize = 22f;
        transportStatus.color = Color.white;
        transportStatus.raycastTarget = false;
        transportStatus.text = "UDP: CONNECTING";
    }

    private float nextStatusUpdate;

    private void UpdateTransportStatus()
    {
        if (transportStatus == null) return;
        if (Time.unscaledTime < nextStatusUpdate) return;
        nextStatusUpdate = Time.unscaledTime + 0.5f;
        // ... giữ nguyên phần còn lại của hàm
        string mode = tcpFallback ? "TCP FALLBACK" : udpReady ? "UDP: OK" : "UDP: CONNECTING";
        transportStatus.text = $"{mode}\nSent:{dbgSent} UdpRx:{dbgUdpRx} Snap:{dbgSnapRx}\nEvt:{dbgEvt} ({dbgLastEvt}) Rep:{replicas.Count}\nErr:{dbgErr}";
    }

    private void ApplyGameEvent(Resp response)
    {
        if (response == null || response.gameEvent == null)
            return;

        string eventType = string.IsNullOrEmpty(response.@event) ? response.gameEvent.type : response.@event;
        dbgEvt++; dbgLastEvt = eventType;
        Debug.Log($"[GameEvent] type={eventType} user={response.gameEvent.username} cp={response.gameEvent.checkpointIndex} id={response.gameEvent.eventId}");

        if (string.Equals(eventType, "GAME_RESULT", StringComparison.OrdinalIgnoreCase))
            RaiseGameFinished(response);
        else if (string.Equals(eventType, "CHECKPOINT", StringComparison.OrdinalIgnoreCase))
            CheckpointCollected?.Invoke(response.gameEvent.checkpointIndex);
        else if (string.Equals(eventType, "PLAYER_ELIMINATED", StringComparison.OrdinalIgnoreCase))
        {
            HideRemotePlayer(response.gameEvent.userId);
            if (IsLocalUser(response.gameEvent.username))
                PlayerEliminated?.Invoke(response.gameEvent.username);
        }
        else if (string.Equals(eventType, "PLAYER_DISCONNECTED", StringComparison.OrdinalIgnoreCase) ||
                 string.Equals(eventType, "PLAYER_LEFT", StringComparison.OrdinalIgnoreCase))
        {
            if (string.Equals(eventType, "PLAYER_LEFT", StringComparison.OrdinalIgnoreCase))
                RemoveRemotePlayer(response.gameEvent.userId);
            else
                HideRemotePlayer(response.gameEvent.userId);

            Debug.Log($"[Room] {response.gameEvent.username} ({eventType})");
            PlayerDisconnected?.Invoke(eventType, response.gameEvent.username);
        }
    }

    private static bool IsLocalUser(string username)
    {
        return !string.IsNullOrWhiteSpace(LauncherArgs.User) &&
               !string.IsNullOrWhiteSpace(username) &&
               string.Equals(username.Trim(), LauncherArgs.User.Trim(), StringComparison.OrdinalIgnoreCase);
    }

    private void HideRemotePlayer(int userId)
    {
        if (userId == 0 || !replicas.TryGetValue(userId, out PlayerReplica replica) || replica.Object == null)
            return;
        RemoteCarController controller = replica.Object.GetComponent<RemoteCarController>();
        if (controller != null)
            controller.SetEliminated(true);
    }

    private void RemoveRemotePlayer(int userId)
    {
        if (userId == 0)
            return;
        if (replicas.TryGetValue(userId, out PlayerReplica replica))
        {
            if (replica.Object != null)
                Destroy(replica.Object);
            replicas.Remove(userId);
        }
    }

    private void RaiseGameFinished(Resp response)
    {
        if (finishEventRaised || !raceNetworkingStarted)
            return;
        finishEventRaised = true;
        string username = response.gameEvent != null
            ? response.gameEvent.username
            : response.winnerUsername;
        GameFinished?.Invoke(username ?? string.Empty);
        GameResultReceived?.Invoke(response);
    }

    private void OnDestroy()
    {
        try { lifetime.Cancel(); } catch { }
        if (stateChannel != null)
            stateChannel.CloseGameplayStream();
        udpChannel.Dispose();
        SoNguoiTrongPhong = 0;
        SoNguoiSanSang = 0;
    }

    private sealed class PlayerReplica
    {
        public GameObject Object;
        public bool IsLocal;
    }
}