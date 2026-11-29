using System;
using System.Collections.Generic;
using UnityEngine;

// API giữ nguyên (đồng bộ) nên ShopManager / SelectManager / VehicleCatalog KHÔNG cần sửa.
// Chạy từ launcher: đọc/ghi cache của ServerClient và đồng bộ xu lên server khi có thưởng.
// Chạy không launcher: dùng PlayerPrefs như cũ.
public static class PlayerInventory
{
    private const string COINS_KEY = "PlayerCoins";
    private const string MAP_KEY = "SelectedMap";
    private const string INIT_KEY = "InventoryInitialized_v3";

    public static event Action OnChanged;

    private static bool HasServerCache =>
        LauncherArgs.HasLauncher && ServerClient.Ready && ServerClient.Cache != null;

    private static string K(string key)
    {
        string user = string.IsNullOrWhiteSpace(LauncherArgs.User)
            ? "player1"
            : LauncherArgs.User.Trim();
        return $"{user}_{key}";
    }

    private static void NotifyChanged()
    {
        try { OnChanged?.Invoke(); }
        catch (Exception e) { Debug.LogWarning("[PlayerInventory] " + e.Message); }
    }

    private static void EnsureInitialized()
    {
        if (PlayerPrefs.GetInt(K(INIT_KEY), 0) == 1) return;

        PlayerPrefs.SetInt(K(COINS_KEY), 100);
        PlayerPrefs.SetInt(K("Unlocked_Scooter_0"), 1);
        PlayerPrefs.SetInt(K("Equipped_Scooter"), 0);
        PlayerPrefs.SetString(K(MAP_KEY), SceneNames.DefaultMap);

        PlayerPrefs.SetInt(K(INIT_KEY), 1);
        PlayerPrefs.Save();
    }

    private static List<ItemDto> EnsureServerItems()
    {
        if (ServerClient.Cache == null) return null;
        if (ServerClient.Cache.items == null)
            ServerClient.Cache.items = new List<ItemDto>();
        return ServerClient.Cache.items;
    }

    private static ItemDto Find(string category, int index)
    {
        List<ItemDto> items = EnsureServerItems();
        if (items == null) return null;
        foreach (ItemDto it in items)
        {
            if (it != null && it.category == category && it.itemIndex == index)
                return it;
        }
        return null;
    }

    // ---------- COINS ----------
    public static int GetCoins()
    {
        EnsureInitialized();
        int localCoins = Mathf.Max(0, PlayerPrefs.GetInt(K(COINS_KEY), 100));

        if (LauncherArgs.HasLauncher)
        {
            if (ServerClient.Ready && ServerClient.Cache != null)
            {
                int serverCoins = Mathf.Max(0, ServerClient.Cache.coins);
                if (serverCoins == 0 && localCoins > 0)
                {
                    ServerClient.Cache.coins = localCoins;
                    return localCoins;
                }
                return serverCoins;
            }

            if (ServerClient.Cache != null && ServerClient.Cache.coins > 0)
                return Mathf.Max(localCoins, ServerClient.Cache.coins);

            return localCoins;
        }

        return localCoins;
    }

    public static void SetCoins(int amount)
    {
        amount = Mathf.Max(0, amount);
        EnsureInitialized();

        PlayerPrefs.SetInt(K(COINS_KEY), amount);
        PlayerPrefs.Save();

        if (LauncherArgs.HasLauncher && ServerClient.Cache != null)
            ServerClient.Cache.coins = amount;

        NotifyChanged();
    }

    public static void ApplyServerCoins(int amount)
    {
        amount = Mathf.Max(0, amount);
        EnsureInitialized();

        if (LauncherArgs.HasLauncher)
        {
            if (ServerClient.Cache != null)
                ServerClient.Cache.coins = amount;
        }

        PlayerPrefs.SetInt(K(COINS_KEY), amount);
        PlayerPrefs.Save();
        NotifyChanged();
    }

    public static void AddCoins(int amount)
    {
        if (amount == 0) return;
        EnsureInitialized();

        int current = GetCoins();
        int nextCoins = Mathf.Max(0, current + amount);

        PlayerPrefs.SetInt(K(COINS_KEY), nextCoins);
        PlayerPrefs.Save();

        if (LauncherArgs.HasLauncher)
        {
            if (ServerClient.Cache != null)
                ServerClient.Cache.coins = nextCoins;

            if (amount > 0)
            {
                if (ServerClient.Ready)
                {
                    ServerClient.Fire(new Req
                    {
                        command = "ADD_COINS",
                        price = amount,
                        requestId = Guid.NewGuid().ToString("N")
                    });
                }
                else
                {
                    Debug.LogWarning("[PlayerInventory] ServerClient not ready when adding coins; saved locally to cache/PlayerPrefs.");
                }
            }
        }

        NotifyChanged();
    }

    // ---------- ITEMS ----------
    public static bool IsUnlocked(string category, int index)
    {
        if (LauncherArgs.HasLauncher)
        {
            if (!HasServerCache) return false;
            return Find(category, index) != null;
        }

        EnsureInitialized();
        return PlayerPrefs.GetInt(K($"Unlocked_{category}_{index}"), 0) == 1;
    }

    public static bool TryBuyItem(string category, int index, int price)
    {
        price = Mathf.Max(0, price);

        if (LauncherArgs.HasLauncher)
        {
            if (!HasServerCache)
            {
                Debug.LogWarning("[PlayerInventory] Cannot purchase item while server inventory is not ready.");
                return false;
            }
            if (IsUnlocked(category, index)) return false;
            if (GetCoins() < price) return false;

            List<ItemDto> items = EnsureServerItems();
            if (items == null) return false;

            int updatedCoins = Mathf.Max(0, GetCoins() - price);
            ServerClient.Cache.coins = updatedCoins;
            PlayerPrefs.SetInt(K(COINS_KEY), updatedCoins);
            PlayerPrefs.Save();

            items.Add(new ItemDto { category = category, itemIndex = index, isEquipped = false });
            NotifyChanged();
            ServerClient.Fire(new Req
            {
                command = "MUAHANG",
                category = category,
                itemIndex = index,
                price = price,
                requestId = Guid.NewGuid().ToString("N")
            });
            return true;
        }

        EnsureInitialized();
        if (IsUnlocked(category, index)) return false;

        int currentCoins = GetCoins();
        if (currentCoins < price) return false;

        PlayerPrefs.SetInt(K(COINS_KEY), currentCoins - price);
        PlayerPrefs.SetInt(K($"Unlocked_{category}_{index}"), 1);
        PlayerPrefs.Save();
        NotifyChanged();
        return true;
    }

    public static int GetEquippedIndex(string category)
    {
        if (LauncherArgs.HasLauncher)
        {
            List<ItemDto> items = EnsureServerItems();
            if (items == null) return 0;
            foreach (ItemDto it in items)
            {
                if (it != null && it.category == category && it.isEquipped)
                    return it.itemIndex;
            }
            return 0;
        }

        EnsureInitialized();
        return PlayerPrefs.GetInt(K($"Equipped_{category}"), 0);
    }

    public static void SetEquippedIndex(string category, int index)
    {
        if (LauncherArgs.HasLauncher)
        {
            if (!HasServerCache)
            {
                Debug.LogWarning("[PlayerInventory] Cannot equip item while server inventory is not ready.");
                return;
            }
            if (Find(category, index) == null) return;

            List<ItemDto> items = EnsureServerItems();
            if (items == null) return;

            foreach (ItemDto it in items)
            {
                if (it != null && it.category == category)
                    it.isEquipped = it.itemIndex == index;
            }
            NotifyChanged();
            ServerClient.Fire(new Req
            {
                command = "TRANGBI",
                category = category,
                itemIndex = index,
                requestId = Guid.NewGuid().ToString("N")
            });
            return;
        }

        EnsureInitialized();
        PlayerPrefs.SetInt(K($"Equipped_{category}"), index);
        PlayerPrefs.Save();
        NotifyChanged();
    }

    // ---------- MAP ----------
    public static string GetSelectedMap()
    {
        if (LauncherArgs.HasLauncher)
        {
            if (!HasServerCache)
                return SceneNames.NormalizeMap(SceneNames.DefaultMap);

            string serverMap = ServerClient.Cache.selectedMap;
            string normalized = SceneNames.NormalizeMap(serverMap);
            if (!string.Equals(serverMap, normalized, StringComparison.Ordinal))
            {
                SetSelectedMap(normalized);
                return normalized;
            }
            return normalized;
        }

        EnsureInitialized();
        string localMap = PlayerPrefs.GetString(K(MAP_KEY), SceneNames.DefaultMap);
        string normalizedLocalMap = SceneNames.NormalizeMap(localMap);
        if (!string.Equals(localMap, normalizedLocalMap, StringComparison.Ordinal))
        {
            PlayerPrefs.SetString(K(MAP_KEY), normalizedLocalMap);
            PlayerPrefs.Save();
            return normalizedLocalMap;
        }
        return normalizedLocalMap;
    }

    public static void SetSelectedMap(string sceneName)
    {
        if (!SceneNames.IsRaceMap(sceneName))
        {
            Debug.LogWarning("[PlayerInventory] Ignored an unsupported race map.");
            return;
        }
        sceneName = SceneNames.NormalizeMap(sceneName);

        if (LauncherArgs.HasLauncher)
        {
            if (!HasServerCache)
            {
                Debug.LogWarning("[PlayerInventory] Cannot change selected map while server inventory is not ready.");
                return;
            }
            ServerClient.Cache.selectedMap = sceneName;
            NotifyChanged();
            ServerClient.Fire(new Req
            {
                command = "CHONMAP",
                mapName = sceneName,
                requestId = Guid.NewGuid().ToString("N")
            });
            return;
        }

        EnsureInitialized();
        PlayerPrefs.SetString(K(MAP_KEY), sceneName);
        PlayerPrefs.Save();
        NotifyChanged();
    }
}