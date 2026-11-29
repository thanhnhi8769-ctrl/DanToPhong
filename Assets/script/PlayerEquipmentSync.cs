using UnityEngine;

public class PlayerEquipmentSync : MonoBehaviour
{
    [Header("(Không còn dùng - có thể để trống)")]
    public GameObject[] scooterModels;

    private scooter xe;

    private void Awake()
    {
        xe = GetComponentInParent<scooter>();
    }

    private void OnEnable()
    {
        ServerClient.DaCapNhat += ApDungXeDaChon;
        if (xe != null)
            ApDungXeDaChon();
    }

    private void OnDisable()
    {
        ServerClient.DaCapNhat -= ApDungXeDaChon;
    }

    private void Start()
    {
        ApDungXeDaChon();
    }

    public void ApDungXeDaChon()
    {
        if (xe == null)
            xe = GetComponentInParent<scooter>();
        if (xe == null)
            return;

        xe.ApDungMauXe(VehicleCatalog.GetSelectedIndex());
    }
}