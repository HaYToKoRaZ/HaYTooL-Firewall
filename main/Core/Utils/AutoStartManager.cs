using System;
using System.Diagnostics;
using System.IO;
using System.Security;
using Microsoft.Win32;

namespace GuvenlikDuvarim.Core.Utils
{
    /// <summary>
    /// Uygulama Yönetici hakkı gerektirdiği için HKCU\Run kaydı Windows oturum açılışında UAC nedeniyle
    /// sessizce atlanır. Bu yüzden otomatik başlatma "En Yüksek Ayrıcalıklarla" çalışan bir
    /// Zamanlanmış Görev (Task Scheduler, At Logon) ile yapılır.
    /// </summary>
    public static class AutoStartManager
    {
        private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
        private const string AppName = "HaYTooL Firewall";
        private const string TaskName = "HaYTooL Firewall AutoStart";

        public static bool IsAutoStartEnabled()
        {
            return TaskExists() || RunKeyExists();
        }

        private static bool RunKeyExists()
        {
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, false);
                return key?.GetValue(AppName) != null;
            }
            catch { return false; }
        }

        private static bool TaskExists()
        {
            return RunSchtasks($"/Query /TN \"{TaskName}\"", out _) == 0;
        }

        private static int RunSchtasks(string args, out string output)
        {
            output = "";
            try
            {
                var psi = new ProcessStartInfo
                {
                    FileName = "schtasks.exe",
                    Arguments = args,
                    CreateNoWindow = true,
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true
                };
                using var p = Process.Start(psi);
                if (p == null) return -1;
                output = p.StandardOutput.ReadToEnd() + p.StandardError.ReadToEnd();
                p.WaitForExit(15000);
                return p.ExitCode;
            }
            catch (Exception ex)
            {
                LogManager.Log($"schtasks çalıştırılamadı: {ex.Message}");
                return -1;
            }
        }

        public static bool SetAutoStart(bool enable, bool startMinimized = false)
        {
            try
            {
                string exePath = Environment.ProcessPath ?? Path.Combine(AppContext.BaseDirectory, "HaYTooL Firewall.exe");
                string runCommand = startMinimized ? $"\"{exePath}\" --tray" : $"\"{exePath}\"";

                // Eski HKCU\Run kaydını her durumda temizle (UAC nedeniyle çalışmıyordu, çift başlatmayı önler)
                using (var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, true))
                {
                    if (key?.GetValue(AppName) != null)
                    {
                        key.DeleteValue(AppName, false);
                        Guard.StartupGuardManager.RecordUserRemovedStartup(Startup.StartupManager.BuildRunUniqueKey(AppName, allUsers: false));
                    }
                }

                if (enable)
                {
                    string user = $"{Environment.UserDomainName}\\{Environment.UserName}";
                    string args = startMinimized ? "--tray" : "";
                    string argsXml = string.IsNullOrEmpty(args) ? "" : $"<Arguments>{SecurityElement.Escape(args)}</Arguments>";
                    string xml = $@"<?xml version=""1.0"" encoding=""UTF-16""?>
<Task version=""1.2"" xmlns=""http://schemas.microsoft.com/windows/2004/02/mit/task"">
  <RegistrationInfo><Description>HaYTooL Firewall oturum açılışında başlatılır.</Description></RegistrationInfo>
  <Triggers>
    <LogonTrigger><Enabled>true</Enabled><UserId>{SecurityElement.Escape(user)}</UserId><Delay>PT10S</Delay></LogonTrigger>
  </Triggers>
  <Principals>
    <Principal id=""Author""><UserId>{SecurityElement.Escape(user)}</UserId><LogonType>InteractiveToken</LogonType><RunLevel>HighestAvailable</RunLevel></Principal>
  </Principals>
  <Settings>
    <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>
    <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>
    <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>
    <AllowHardTerminate>true</AllowHardTerminate>
    <StartWhenAvailable>true</StartWhenAvailable>
    <ExecutionTimeLimit>PT0S</ExecutionTimeLimit>
    <Enabled>true</Enabled>
  </Settings>
  <Actions Context=""Author"">
    <Exec><Command>{SecurityElement.Escape(exePath)}</Command>{argsXml}<WorkingDirectory>{SecurityElement.Escape(Path.GetDirectoryName(exePath) ?? "")}</WorkingDirectory></Exec>
  </Actions>
</Task>";
                    string xmlPath = Path.Combine(Path.GetTempPath(), "haytool_autostart.xml");
                    File.WriteAllText(xmlPath, xml, System.Text.Encoding.Unicode);
                    int code = RunSchtasks($"/Create /TN \"{TaskName}\" /XML \"{xmlPath}\" /F", out string output);
                    try { File.Delete(xmlPath); } catch { }

                    if (code != 0)
                    {
                        LogManager.Log($"Zamanlanmış görev oluşturulamadı ({code}): {output}");
                        return false;
                    }

                    Guard.StartupGuardManager.RecordUserAuthorizedStartup(new Startup.StartupItemModel
                    {
                        UniqueKey = $"TASK|\\{TaskName.ToLowerInvariant()}",
                        Name = TaskName,
                        Command = runCommand,
                        CleanExePath = exePath,
                        IsEnabled = true
                    });
                }
                else
                {
                    if (TaskExists())
                    {
                        RunSchtasks($"/Delete /TN \"{TaskName}\" /F", out _);
                    }
                    Guard.StartupGuardManager.RecordUserRemovedStartup($"TASK|\\{TaskName.ToLowerInvariant()}");
                }
                return true;
            }
            catch (Exception ex)
            {
                LogManager.Log($"AutoStart ayarlama hatası: {ex.Message}");
                return false;
            }
        }
    }
}
