using System;
using System.Diagnostics;
using System.IO;
using System.Windows.Forms;

namespace UI.Services
{
    public sealed class GameLauncherService
    {
        private const string GameExeName = "DanToPhong.exe";

        public string ResolveGameExePath(string gameDirectory)
        {
            if (string.IsNullOrWhiteSpace(gameDirectory))
                throw new InvalidOperationException("Set gameDirectory in launcher.json.");

            string resolvedDirectory = Path.IsPathRooted(gameDirectory)
                ? gameDirectory
                : Path.Combine(AppContext.BaseDirectory, gameDirectory);
            return Path.Combine(Path.GetFullPath(resolvedDirectory), GameExeName);
        }

        // MỚI: không truyền coins nữa, game tự lấy dữ liệu từ server bằng token.
        public bool LaunchGame(
            string username,
            string token,
            string host,
            int port,
            int udpPort,
            bool useTls,
            string certificateThumbprintSha256,
            string gameDirectory,
            string mode,
            string roomId = "",
            Action? onGameExited = null)
        {
            string exePath;
            try
            {
                exePath = ResolveGameExePath(gameDirectory);
            }
            catch (Exception ex) when (ex is InvalidOperationException || ex is ArgumentException || ex is IOException)
            {
                MessageBox.Show(
                    $"Cấu hình gameDirectory trong launcher.json không hợp lệ:\n{ex.Message}",
                    "Lỗi cấu hình Launcher",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Error);
                return false;
            }

            if (!File.Exists(exePath))
            {
                MessageBox.Show(
                    $"Không tìm thấy {GameExeName} trong gameDirectory đã cấu hình:\n{exePath}",
                    "Launcher - Thiếu file game",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Warning);
                return false;
            }

            string safeUser = string.IsNullOrWhiteSpace(username) ? "player1" : username.Trim();
            string safeMode = string.IsNullOrWhiteSpace(mode) ? "single" : mode.Trim();
            if (string.IsNullOrWhiteSpace(host) || port is < 1 or > 65535 ||
                udpPort is < 1 or > 65535 || string.IsNullOrWhiteSpace(token))
            {
                MessageBox.Show("Thiếu host, port hoặc token hợp lệ từ phiên đăng nhập.", "Lỗi cấu hình kết nối",
                    MessageBoxButtons.OK, MessageBoxIcon.Error);
                return false;
            }

            string cleanThumbprint = (certificateThumbprintSha256 ?? string.Empty)
                .Trim()
                .Replace(":", string.Empty)
                .Replace("-", string.Empty)
                .ToUpperInvariant();

            string workingDir = Path.GetDirectoryName(exePath) ?? AppContext.BaseDirectory;
            var psi = new ProcessStartInfo
            {
                FileName = exePath,
                WorkingDirectory = workingDir,
                UseShellExecute = false
            };
            psi.ArgumentList.Add("--user"); psi.ArgumentList.Add(safeUser);
            psi.Environment["DANTOPHONG_SESSION_TOKEN"] = token;
            psi.Environment["DANTOPHONG_SERVER_CERT_SHA256"] = cleanThumbprint;
            psi.Environment["DANTOPHONG_UDP_PORT"] = udpPort.ToString();
            psi.ArgumentList.Add("--host"); psi.ArgumentList.Add(host);
            psi.ArgumentList.Add("--port"); psi.ArgumentList.Add(port.ToString());
            psi.ArgumentList.Add("--udp-port"); psi.ArgumentList.Add(udpPort.ToString());
            psi.ArgumentList.Add("--tls");
            psi.ArgumentList.Add(useTls ? "true" : "false");
            if (!string.IsNullOrEmpty(cleanThumbprint))
            {
                psi.ArgumentList.Add("--cert-sha");
                psi.ArgumentList.Add(cleanThumbprint);
            }
            psi.ArgumentList.Add("--mode"); psi.ArgumentList.Add(safeMode);
            if (!string.IsNullOrWhiteSpace(roomId))
            {
                psi.ArgumentList.Add("--room"); psi.ArgumentList.Add(roomId.Trim());
            }

            try
            {
                var process = new Process
                {
                    StartInfo = psi,
                    EnableRaisingEvents = true
                };

                if (onGameExited != null)
                {
                    int notified = 0;
                    process.Exited += (_, _) =>
                    {
                        try
                        {
                            if (System.Threading.Interlocked.Exchange(ref notified, 1) == 0)
                                onGameExited();
                        }
                        finally { process.Dispose(); }
                    };
                }
                else
                {
                    process.Exited += (_, _) => process.Dispose();
                }

                if (!process.Start())
                {
                    process.Dispose();
                    throw new InvalidOperationException("Windows không xác nhận game đã khởi chạy.");
                }
                return true;
            }
            catch (Exception ex)
            {
                MessageBox.Show(
                    $"Không thể khởi chạy game: {ex.Message}",
                    "Lỗi Launcher",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Error);
                return false;
            }
        }
    }
}