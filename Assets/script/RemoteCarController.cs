using System;
using System.Collections.Generic;
using UnityEngine;

public sealed class RemoteCarController : MonoBehaviour
{
    private const float InterpolationDelaySeconds = 0.1f;
    private const float MaximumExtrapolationSeconds = 0.3f;
    private const float HideAfterSeconds = 3f;
    private readonly List<PoseSample> samples = new List<PoseSample>(8);
    private Renderer[] renderers;
    private bool hasSequence;
    private ushort lastSequence;
    private float lastReceivedAt;
    private bool hidden;
    private bool eliminated;
    private Rigidbody body;
    private Collider[] colliders;

    private void Awake()
    {
        renderers = GetComponentsInChildren<Renderer>(true);
        lastReceivedAt = Time.unscaledTime;
        body = GetComponent<Rigidbody>();
        colliders = GetComponentsInChildren<Collider>(true);
    }

    public void AddState(
        ushort sequence,
        long serverTimestampMs,
        Vector3 position,
        float yaw,
        float speed)
    {
        bool stale = hasSequence && Time.unscaledTime - lastReceivedAt > 1f;
        if (stale) { samples.Clear(); hasSequence = false; }
        if (hasSequence && !DanToPhong.Protocol.UdpStatePacket.IsSequenceNewer(sequence, lastSequence))
            return;

        hasSequence = true;
        lastSequence = sequence;
        lastReceivedAt = Time.unscaledTime;
        if (!eliminated)
            SetVisible(true);

        long timestamp = serverTimestampMs > 0 ? serverTimestampMs : ClockSync.ServerNow();
        var rotation = Quaternion.Euler(0f, yaw, 0f);
        float radians = yaw * Mathf.Deg2Rad;
        var velocity = new Vector3(Mathf.Sin(radians) * speed, 0f, Mathf.Cos(radians) * speed);
        var sample = new PoseSample(timestamp, position, rotation, velocity);

        if (samples.Count > 0 && timestamp <= samples[samples.Count - 1].TimestampMs)
        {
            if (timestamp == samples[samples.Count - 1].TimestampMs)
                samples[samples.Count - 1] = sample;
            return;
        }

        samples.Add(sample);
        while (samples.Count > 8)
            samples.RemoveAt(0);
    }

    private void Update()
    {
        if (eliminated)
        {
            SetVisible(false);
            return;
        }
        if (hasSequence && Time.unscaledTime - lastReceivedAt > HideAfterSeconds)
        {
            SetVisible(false);
            return;
        }
        if (samples.Count == 0)
            return;

        long renderTime = ClockSync.ServerNow() - (long)(InterpolationDelaySeconds * 1000f);
        PoseSample first = samples[0];
        PoseSample last = samples[samples.Count - 1];
        if (renderTime <= first.TimestampMs)
        {
            ApplyPose(first.Position, first.Rotation);
            return;
        }

        for (int i = 1; i < samples.Count; i++)
        {
            PoseSample next = samples[i];
            if (renderTime > next.TimestampMs)
                continue;

            PoseSample previous = samples[i - 1];
            float duration = Math.Max(1f, next.TimestampMs - previous.TimestampMs);
            float amount = Mathf.Clamp01((renderTime - previous.TimestampMs) / duration);
            ApplyPose(
    Vector3.Lerp(previous.Position, next.Position, amount),
    Quaternion.Slerp(previous.Rotation, next.Rotation, amount));
            return;
        }

        float extrapolation = Mathf.Clamp(
            (renderTime - last.TimestampMs) / 1000f, 0f, MaximumExtrapolationSeconds);
        ApplyPose(
    last.Position + last.Velocity * extrapolation,
    last.Rotation);
    }
    private void ApplyPose(Vector3 position, Quaternion rotation)
    {
        transform.SetPositionAndRotation(position, rotation);
    }

    public void SetEliminated(bool value)
    {
        eliminated = value;
        if (eliminated)
        {
            SetVisible(false);
        }
        else if (hasSequence && Time.unscaledTime - lastReceivedAt <= HideAfterSeconds)
        {
            SetVisible(true);
        }
    }

    private void SetVisible(bool visible)
    {
        if (hidden == !visible)
            return;
        hidden = !visible;
        if (renderers == null)
            renderers = GetComponentsInChildren<Renderer>(true);
        foreach (Renderer r in renderers)
        {
            if (r != null) r.enabled = visible;
        }
        if (colliders != null)
        {
            foreach (Collider c in colliders)
            {
                if (c != null && !c.isTrigger)
                    c.enabled = visible;
            }
        }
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