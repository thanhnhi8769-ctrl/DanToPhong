using UnityEngine;
using Fusion;

[RequireComponent(typeof(scooter), typeof(NetworkObject))]
public class ScooterFusionSync : NetworkBehaviour
{
    [Networked] public Vector3 NetPos { get; set; }
    [Networked] public Quaternion NetRot { get; set; }
    [Networked] public int NetMauXe { get; set; }
    [Networked] public NetworkBool NetBiLoai { get; set; }
    [Networked] public NetworkString<_32> NetUser { get; set; }

    private scooter xe;
    private int mauCu = -1;
    private bool anCu;
    private bool daDatTen;

    public override void Spawned()
    {
        xe = GetComponent<scooter>();
        if (HasStateAuthority)
        {
            xe.SetRemoteControlled(false);
            NetUser = LauncherArgs.User ?? string.Empty;
            return;
        }

        xe.SetRemoteControlled(true);
        foreach (XuLyVaChamChoXe x in GetComponentsInChildren<XuLyVaChamChoXe>(true))
            x.enabled = false;
    }

    public override void FixedUpdateNetwork()
    {
        if (!HasStateAuthority || xe == null) return;

        Rigidbody rb = GetComponent<Rigidbody>();
        NetPos = rb != null ? rb.position : transform.position;
        NetRot = rb != null ? rb.rotation : transform.rotation;

        int mau = xe.MauDangDung >= 0 ? xe.MauDangDung : VehicleCatalog.GetSelectedIndex();
        if (NetMauXe != mau) NetMauXe = mau;

        GameManager gm = GameManager.Instance;
        bool biLoai = gm != null && gm.daBiLoai;
        if (NetBiLoai != biLoai) NetBiLoai = biLoai;
    }

    public override void Render()
    {
        if (HasStateAuthority || xe == null) return;
        transform.SetPositionAndRotation(NetPos, NetRot);

        if (!daDatTen)
        {
            string u = NetUser.ToString();
            if (u.Length > 0)
            {
                daDatTen = true;
                gameObject.name = "RemoteCar_" + u;
            }
        }

        if (mauCu != NetMauXe)
        {
            mauCu = NetMauXe;
            xe.ApDungMauXe(NetMauXe, true);
        }

        bool an = NetBiLoai;
        if (an != anCu)
        {
            anCu = an;
            foreach (Renderer r in GetComponentsInChildren<Renderer>(true)) r.enabled = !an;
            foreach (Collider c in GetComponentsInChildren<Collider>(true))
                if (!c.isTrigger) c.enabled = !an;
        }
    }
}