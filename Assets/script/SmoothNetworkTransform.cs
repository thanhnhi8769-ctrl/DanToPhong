using UnityEngine;

[DefaultExecutionOrder(-100)]
public sealed class SmoothNetworkTransform : MonoBehaviour
{
    private scooter vehicle;
    private Rigidbody body;
    private bool lastAppliedRemote;

    private void Awake()
    {
        vehicle = GetComponent<scooter>();
        body = GetComponent<Rigidbody>();
    }

    private void OnEnable()
    {
        ApplyRemotePhysicsState(force: true);
    }

    private void Start()
    {
        ApplyRemotePhysicsState(force: true);
    }

    private void FixedUpdate()
    {
        ApplyRemotePhysicsState(force: false);
    }

    private void ApplyRemotePhysicsState(bool force)
    {
        if (vehicle == null)
            vehicle = GetComponent<scooter>();
        if (body == null)
            body = GetComponent<Rigidbody>();
        if (vehicle == null || body == null)
            return;

        bool isRemote = vehicle.IsRemoteControlled;
        if (!force && isRemote == lastAppliedRemote)
            return;

        lastAppliedRemote = isRemote;
        if (isRemote)
        {
            body.isKinematic = true;
            body.useGravity = false;
        }
    }
}