using System;
using System.Collections.Generic;
using UnityEngine;

public sealed class RemoteCarController : MonoBehaviour
{
    private const float InterpolationDelaySeconds = 0.12f;
    private const float MaximumExtrapolationSeconds = 0.25f;
    private const float HideAfterSeconds = 3f;
    private const string MinimapLayerName = "Minimap";

    [Header("Icon minimap (để trống sẽ tự tìm con tên có icon/minimap/marker)")]
    [SerializeField] private Transform minimapIcon;
    [Tooltip("Nếu icon vẫn lệch hướng thì thử 90, -90 hoặc 180")]
    [SerializeField] private float iconYawOffset = 0f;

    private readonly List<PoseSample> samples = new List<PoseSample>(12);
    private Renderer[] renderers;
    private Collider[] colliders;
    private bool hasSequence;
    private ushort lastSequence;
    private float lastReceivedAt;
    private bool hidden;
    private bool eliminated;
    private bool hasPose;
    private Vector3 smoothVel;
    private bool iconSynced;
    private float nextIconSyncAt;
    private Vector3 iconWorldScale = new Vector3(4.5f, 1f, 4.5f);
    private Quaternion iconRotOffset = Quaternion.identity;
    private void Awake()
    {
        renderers = GetComponentsInChildren<Renderer>(true);
        colliders = GetComponentsInChildren<Collider>(true);
        lastReceivedAt = Time.unscaledTime;

        Rigidbody body = GetComponent<Rigidbody>();
        if (body != null) body.isKinematic = true;

        foreach (Rigidbody rb in GetComponentsInChildren<Rigidbody>(true))
            rb.interpolation = RigidbodyInterpolation.None;

        foreach (XuLyVaChamChoXe x in GetComponentsInChildren<XuLyVaChamChoXe>(true))
            x.enabled = false;
    }
    private void SetupMinimapIcon()
    {
        if (minimapIcon == null)
        {
            foreach (Transform t in GetComponentsInChildren<Transform>(true))
            {
                if (t == transform) continue;
                string n = t.name.ToLowerInvariant();
                if (n.Contains("icon") || n.Contains("minimap") || n.Contains("marker"))
                {
                    minimapIcon = t;
                    break;
                }
            }
        }
        if (minimapIcon == null) return;

        int layer = LayerMask.NameToLayer(MinimapLayerName);
        if (layer < 0)
        {
            Debug.LogWarning("[RemoteCar] Chưa tạo layer 'Minimap' trong Tags and Layers.");
            return;
        }
        foreach (Transform t in minimapIcon.GetComponentsInChildren<Transform>(true))
            t.gameObject.layer = layer;
    }

    public void AddState(ushort sequence, long serverTimestampMs, Vector3 position, float yaw, float speed)
    {
        bool stale = hasSequence && Time.unscaledTime - lastReceivedAt > 1f;
        if (stale)
        {
            samples.Clear();
            hasSequence = false;
            hasPose = false;
        }

        if (hasSequence && !DanToPhong.Protocol.UdpStatePacket.IsSequenceNewer(sequence, lastSequence))
            return;

        hasSequence = true;
        lastSequence = sequence;
        lastReceivedAt = Time.unscaledTime;
        if (!eliminated) SetVisible(true);

        long timestamp = (long)(Time.unscaledTime * 1000f);
        if (samples.Count > 0 && timestamp <= samples[samples.Count - 1].TimestampMs)
            timestamp = samples[samples.Count - 1].TimestampMs + 1;

        Quaternion rotation = Quaternion.Euler(0f, yaw, 0f);
        Vector3 velocity = rotation * Vector3.right * speed;

        samples.Add(new PoseSample(timestamp, position, rotation, velocity));
        while (samples.Count > 12) samples.RemoveAt(0);

        if (!hasPose)
        {
            hasPose = true;
            smoothVel = Vector3.zero;
            transform.SetPositionAndRotation(position, rotation);
        }
    }

    private float nextCheckpointScan;
    private const float CheckpointEatRadius = 2.5f;

    private void AnCheckpointGanXe()
    {
        if (Time.unscaledTime < nextCheckpointScan) return;
        nextCheckpointScan = Time.unscaledTime + 0.1f;

        GameObject[] cps = GameObject.FindGameObjectsWithTag("CheckPoint");   // chỉ trả về đồng xu đang bật
        Vector3 p = transform.position;
        float r2 = CheckpointEatRadius * CheckpointEatRadius;
        for (int i = 0; i < cps.Length; i++)
        {
            if (cps[i] != null && (cps[i].transform.position - p).sqrMagnitude <= r2)
                cps[i].SetActive(false);
        }
    }

    private void Update()
    {
        if (eliminated) { SetVisible(false); return; }
        if (hasSequence && Time.unscaledTime - lastReceivedAt > HideAfterSeconds)
        {
            SetVisible(false);
            return;
        }
        if (!hasPose || samples.Count == 0) return;

        AnCheckpointGanXe();

        double renderTime = Time.unscaledTime * 1000.0 - InterpolationDelaySeconds * 1000.0;
        EvaluatePose(renderTime, out Vector3 pos, out Quaternion rot);

        float dt = Time.unscaledDeltaTime;

        if ((transform.position - pos).sqrMagnitude > 25f)
        {
            transform.SetPositionAndRotation(pos, rot);
            smoothVel = Vector3.zero;
            return;
        }

        Vector3 p = Vector3.SmoothDamp(transform.position, pos, ref smoothVel, 0.04f, Mathf.Infinity, dt);
        Quaternion r = Quaternion.Slerp(transform.rotation, rot, 1f - Mathf.Exp(-20f * dt));
        transform.SetPositionAndRotation(p, r);
    }

    private void SyncIconWithLocal()
    {
        foreach (scooter s in FindObjectsByType<scooter>(FindObjectsSortMode.None))
        {
            if (s == null || s.IsRemoteControlled) continue;

            Transform src = null;
            foreach (Transform t in s.GetComponentsInChildren<Transform>(true))
            {
                if (t == s.transform) continue;
                string n = t.name.ToLowerInvariant();
                if (n.Contains("icon") || n.Contains("minimap") || n.Contains("marker")) { src = t; break; }
            }
            if (src == null) return;

            iconWorldScale = src.lossyScale;
            iconRotOffset = Quaternion.Inverse(Quaternion.Euler(0f, s.transform.eulerAngles.y, 0f)) * src.rotation;

            MeshFilter sm = src.GetComponent<MeshFilter>(), dm = minimapIcon.GetComponent<MeshFilter>();
            if (sm != null && dm != null) dm.sharedMesh = sm.sharedMesh;

            SpriteRenderer ss = src.GetComponent<SpriteRenderer>(), ds = minimapIcon.GetComponent<SpriteRenderer>();
            if (ss != null && ds != null) ds.sprite = ss.sprite;

            iconSynced = true;
            return;
        }
    }

    private void EvaluatePose(double renderTime, out Vector3 pos, out Quaternion rot)
    {
        int n = samples.Count;
        PoseSample last = samples[n - 1];

        if (renderTime >= last.TimestampMs)
        {
            float ex = Mathf.Min((float)(renderTime - last.TimestampMs) / 1000f, MaximumExtrapolationSeconds);
            pos = last.Position + last.Velocity * ex;
            rot = last.Rotation;
            return;
        }

        PoseSample first = samples[0];
        if (renderTime <= first.TimestampMs)
        {
            pos = first.Position;
            rot = first.Rotation;
            return;
        }

        for (int i = n - 1; i > 0; i--)
        {
            PoseSample a = samples[i - 1];
            PoseSample b = samples[i];
            if (renderTime >= a.TimestampMs)
            {
                float t = (float)((renderTime - a.TimestampMs) / (double)(b.TimestampMs - a.TimestampMs));
                pos = Vector3.Lerp(a.Position, b.Position, t);
                rot = Quaternion.Slerp(a.Rotation, b.Rotation, t);
                return;
            }
        }

        pos = last.Position;
        rot = last.Rotation;
    }

    public void SetEliminated(bool value)
    {
        eliminated = value;
        if (eliminated) SetVisible(false);
        else if (hasSequence && Time.unscaledTime - lastReceivedAt <= HideAfterSeconds)
            SetVisible(true);
    }

    private void SetVisible(bool visible)
    {
        if (hidden == !visible) return;
        hidden = !visible;
        if (renderers == null) renderers = GetComponentsInChildren<Renderer>(true);
        foreach (Renderer r in renderers)
            if (r != null) r.enabled = visible;
        if (colliders != null)
            foreach (Collider c in colliders)
                if (c != null && !c.isTrigger) c.enabled = visible;
    }

    private readonly struct PoseSample
    {
        public PoseSample(long timestampMs, Vector3 position, Quaternion rotation, Vector3 velocity)
        {
            TimestampMs = timestampMs;
            Position = position;
            Rotation = rotation;
            Velocity = velocity;
        }
        public long TimestampMs { get; }
        public Vector3 Position { get; }
        public Quaternion Rotation { get; }
        public Vector3 Velocity { get; }
    }
}