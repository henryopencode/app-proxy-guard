using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Windows.Forms;

namespace AppProxyGuard
{
    internal static class AntigravityLauncherProgram
    {
        [STAThread]
        private static int Main(string[] args)
        {
            string appId = AppConstants.DefaultAppId;
            List<string> forward = new List<string>();
            if (args != null)
            {
                for (int i = 0; i < args.Length; i++)
                {
                    if (args[i] == "--app" && i + 1 < args.Length)
                    {
                        appId = args[++i];
                    }
                    else if (!string.IsNullOrWhiteSpace(args[i]))
                    {
                        forward.Add(args[i]);
                    }
                }
            }

            // 1. Try forwarding to already-running RouteMonitor over named pipe
            if (TryForwardOverPipe(appId, forward.ToArray()))
            {
                return 0;
            }

            // 2. Otherwise start RouteMonitor with --launch
            string monitorExe = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "RouteMonitor.exe");
            if (!File.Exists(monitorExe))
            {
                monitorExe = Path.Combine(AppConstants.BinDirectory, "RouteMonitor.exe");
            }

            if (!File.Exists(monitorExe))
            {
                MessageBox.Show(
                    "请确认「代理监控」(RouteMonitor.exe) 仍在安装目录中。Antigravity 尚未启动。",
                    "无法打开代理监控",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Error);
                return 1;
            }

            try
            {
                List<string> launchArgs = new List<string> { "--launch", "--app", appId };
                launchArgs.AddRange(forward);

                ProcessStartInfo psi = new ProcessStartInfo();
                psi.FileName = monitorExe;
                psi.Arguments = CurlHelper.JoinArgs(launchArgs);
                psi.UseShellExecute = false;
                psi.CreateNoWindow = true;
                Process.Start(psi);
                return 0;
            }
            catch (Exception ex)
            {
                MessageBox.Show(
                    "启动代理监控失败：" + ex.Message + "\nAntigravity 尚未启动。",
                    "无法打开代理监控",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Error);
                return 1;
            }
        }

        private static bool TryForwardOverPipe(string appId, string[] forwardArgs)
        {
            try
            {
                using (NamedPipeClientStream client = new NamedPipeClientStream(".", AppConstants.MonitorPipeName, PipeDirection.InOut))
                {
                    client.Connect(500);
                    Dictionary<string, object> payload = new Dictionary<string, object>();
                    payload["action"] = "launch";
                    payload["app"] = appId;
                    payload["args"] = forwardArgs ?? new string[0];
                    string line = JsonHelper.Serialize(payload) + "\n";
                    byte[] bytes = Encoding.UTF8.GetBytes(line);
                    client.Write(bytes, 0, bytes.Length);
                    client.Flush();
                    return true;
                }
            }
            catch
            {
                return false;
            }
        }
    }
}
