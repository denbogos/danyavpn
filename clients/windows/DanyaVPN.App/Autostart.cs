using System.Diagnostics;
using System.Security;
using System.Security.Principal;
using System.Text;

namespace DanyaVPN;

/// <summary>
/// Автозапуск через Планировщик заданий (задача «DanyaVPN», при входе в Windows, с наивысшими правами) —
/// так при старте нет окна UAC. Использует полный XML-шаблон, чтобы Windows не останавливала задачу через 72 ч
/// и не срывала запуск от батареи. Откат: снять флажок или «schtasks /Delete /TN DanyaVPN /F».
/// </summary>
public static class Autostart
{
    const string Task = "DanyaVPN";
    static bool? _cache;

    static int Run(string args)
    {
        var p = Process.Start(new ProcessStartInfo("schtasks.exe", args)
        {
            CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true,
        })!;
        p.WaitForExit(10000);
        return p.ExitCode;
    }

    static string BuildTaskXml(string exePath, string workDir, string sid)
    {
        var exe = SecurityElement.Escape(exePath)!;
        var dir = SecurityElement.Escape(workDir)!;
        var user = SecurityElement.Escape(sid)!;
        return $"""
            <?xml version="1.0" encoding="UTF-16"?>
            <Task version="1.2" xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">
              <RegistrationInfo>
                <Description>DanyaVPN autostart</Description>
                <URI>\{Task}</URI>
              </RegistrationInfo>
              <Triggers>
                <LogonTrigger>
                  <Enabled>true</Enabled>
                  <UserId>{user}</UserId>
                  <Delay>PT5S</Delay>
                </LogonTrigger>
              </Triggers>
              <Principals>
                <Principal id="Author">
                  <UserId>{user}</UserId>
                  <LogonType>InteractiveToken</LogonType>
                  <RunLevel>HighestAvailable</RunLevel>
                </Principal>
              </Principals>
              <Settings>
                <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>
                <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>
                <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>
                <AllowHardTerminate>true</AllowHardTerminate>
                <StartWhenAvailable>true</StartWhenAvailable>
                <RunOnlyIfNetworkAvailable>false</RunOnlyIfNetworkAvailable>
                <IdleSettings>
                  <StopOnIdleEnd>false</StopOnIdleEnd>
                  <RestartOnIdle>false</RestartOnIdle>
                </IdleSettings>
                <AllowStartOnDemand>true</AllowStartOnDemand>
                <Enabled>true</Enabled>
                <Hidden>false</Hidden>
                <RunOnlyIfIdle>false</RunOnlyIfIdle>
                <WakeToRun>false</WakeToRun>
                <ExecutionTimeLimit>PT0S</ExecutionTimeLimit>
                <Priority>7</Priority>
                <RestartOnFailure>
                  <Interval>PT1M</Interval>
                  <Count>3</Count>
                </RestartOnFailure>
              </Settings>
              <Actions Context="Author">
                <Exec>
                  <Command>{exe}</Command>
                  <Arguments>--autostart</Arguments>
                  <WorkingDirectory>{dir}</WorkingDirectory>
                </Exec>
              </Actions>
            </Task>
            """;
    }

    public static bool IsOn() => _cache ??= Run($"/Query /TN \"{Task}\"") == 0;

    public static void Set(bool on)
    {
        int code;
        if (on)
        {
            var exe = Environment.ProcessPath!;
            var dir = Path.GetDirectoryName(exe) ?? AppContext.BaseDirectory;
            var sid = WindowsIdentity.GetCurrent().User?.Value
                ?? throw new InvalidOperationException("Не удалось определить SID текущего пользователя.");
            var xmlPath = Path.Combine(Path.GetTempPath(), $"danyavpn-task-{Guid.NewGuid():N}.xml");
            try
            {
                File.WriteAllText(xmlPath, BuildTaskXml(exe, dir, sid), Encoding.Unicode);
                code = Run($"/Create /TN \"{Task}\" /XML \"{xmlPath}\" /F");
            }
            finally
            {
                try { if (File.Exists(xmlPath)) File.Delete(xmlPath); } catch { }
            }
        }
        else
        {
            code = Run($"/Delete /TN \"{Task}\" /F");
        }
        _cache = null;
        if (code != 0)
            throw new InvalidOperationException("Не удалось изменить автозапуск (требуются права администратора).");
    }
}
