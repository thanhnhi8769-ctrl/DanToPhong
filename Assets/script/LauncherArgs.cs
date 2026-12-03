using System;
using System.IO;
using UnityEngine;

public static class LauncherArgs
{
    public static string User = "player1";
    public static string Token = ReadAndClearSessionToken();
    public static string Host = Environment.GetEnvironmentVariable("DANTOPHONG_SERVER_HOST") ?? "";
    public static int Port = ParsePort(Environment.GetEnvironmentVariable("DANTOPHONG_SERVER_PORT"));
    public static int UdpPort = ParsePort(Environment.GetEnvironmentVariable("DANTOPHONG_UDP_PORT"), 9001);
    public static bool UseTls = ParseBool(Environment.GetEnvironmentVariable("DANTOPHONG_USE_TLS"), true);
    public static string CertificateThumbprintSha256 = Environment.GetEnvironmentVariable("DANTOPHONG_SERVER_CERT_SHA256") ?? "";
    public static string Mode = "single";
    public static string Room = "";
    public static string RoomMap = "";
    public static int SpawnIndex;
    public static bool IsRoomHost;
    public static bool IsSpectating;
    public static string RacerId = "";
    public static string FullName = "";
    public static bool HasLauncher;

    private static bool parsed;

    public static void EnsureParsed()
    {
        if (!parsed)
            Parse();
    }

    public static void SetRoom(string room, bool isHost, string map = "")
    {
        Room = string.IsNullOrWhiteSpace(room) ? string.Empty : room.Trim().ToUpperInvariant();
        IsRoomHost = isHost;
        if (!string.IsNullOrWhiteSpace(map))
            RoomMap = map.Trim();
        if (!string.IsNullOrWhiteSpace(Room))
            HasLauncher = true;
    }

    public static void ResetRoomState()
    {
        Room = string.Empty;
        RoomMap = string.Empty;
        SpawnIndex = 0;
        IsRoomHost = false;
        IsSpectating = false;
    }

    private static int ParsePort(string raw, int fallback = 9000) =>
        int.TryParse(raw, out int value) && value is > 0 and <= 65535 ? value : fallback;

    private static bool ParseBool(string raw, bool fallback) =>
        bool.TryParse(raw, out bool value) ? value : fallback;

    private static string ReadAndClearSessionToken()
    {
        string token = Environment.GetEnvironmentVariable("DANTOPHONG_SESSION_TOKEN") ?? "";
        Environment.SetEnvironmentVariable("DANTOPHONG_SESSION_TOKEN", null);
        return token;
    }

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
    private static void Parse()
    {
        if (parsed)
            return;

        parsed = true;
        ApplyEditorConfigFallback();

        string[] args = Environment.GetCommandLineArgs();
        for (int i = 0; i < args.Length - 1; i++)
        {
            switch (args[i])
            {
                case "--user":
                    if (!string.IsNullOrWhiteSpace(args[i + 1]))
                    {
                        User = args[++i].Trim();
                        HasLauncher = true;
                    }
                    break;
                case "--host":
                    if (!string.IsNullOrWhiteSpace(args[i + 1]))
                    {
                        Host = args[++i].Trim();
                        HasLauncher = true;
                    }
                    break;
                case "--port":
                    Port = ParsePort(args[++i], Port);
                    break;
                case "--udp-port":
                    UdpPort = ParsePort(args[++i], UdpPort);
                    break;
                case "--tls":
                    UseTls = ParseBool(args[++i], UseTls);
                    break;
                case "--cert-sha":
                case "--cert-sha256":
                    if (!string.IsNullOrWhiteSpace(args[i + 1]))
                        CertificateThumbprintSha256 = args[++i].Trim();
                    break;
                case "--mode":
                    if (!string.IsNullOrWhiteSpace(args[i + 1]))
                    {
                        Mode = args[++i].Trim();
                        HasLauncher = true;
                    }
                    break;
                case "--room":
                    if (!string.IsNullOrWhiteSpace(args[i + 1]))
                    {
                        Room = args[++i].Trim();
                        HasLauncher = true;
                    }
                    break;
            }
        }
    }

    private static void ApplyEditorConfigFallback()
    {
        if (!Application.isEditor)
            return;

        string configPath = Path.Combine(Application.streamingAssetsPath, "launcher.json");
        if (!File.Exists(configPath))
            return;

        try
        {
            string json = File.ReadAllText(configPath);
            EditorLauncherConfig config = JsonUtility.FromJson<EditorLauncherConfig>(json);
            if (config == null)
                return;

            if (!string.IsNullOrWhiteSpace(config.host))
                Host = config.host.Trim();
            if (config.port is > 0 and <= 65535)
                Port = config.port;
            if (config.udpPort is > 0 and <= 65535)
                UdpPort = config.udpPort;
            if (json.IndexOf("\"useTls\"", StringComparison.OrdinalIgnoreCase) >= 0)
                UseTls = config.useTls;
            if (!string.IsNullOrWhiteSpace(config.certificateThumbprintSha256))
                CertificateThumbprintSha256 = config.certificateThumbprintSha256.Trim();
        }
        catch (Exception exception)
        {
            Debug.LogWarning("[LauncherArgs] Could not read StreamingAssets/launcher.json: " + exception.Message);
        }
    }

#pragma warning disable 0649
    [Serializable]
    private sealed class EditorLauncherConfig
    {
        public string host;
        public int port;
        public int udpPort;
        public bool useTls;
        public string certificateThumbprintSha256;
    }
#pragma warning restore 0649
}