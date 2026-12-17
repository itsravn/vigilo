using System.Security;
using System.Xml;
using System.Xml.Linq;

namespace Vigilo.Core.Platform;

/// <summary>
/// "Start with Windows": a Task Scheduler task. Runs at logon with highest privileges (for PawnIO),
/// so there is no UAC prompt on every start.
/// </summary>
public static class AutostartTask
{
    public const string TaskName = "Vigilo";

    /// <summary>Task definition for schtasks /Create /XML (UTF-16).</summary>
    /// <param name="exePath">Full path of the app.</param>
    /// <param name="userId">The user the task triggers for (DOMAIN\user). Stays in the local task definition, never sent anywhere.</param>
    public static string BuildXml(string exePath, string userId)
    {
        ArgumentException.ThrowIfNullOrEmpty(exePath);
        ArgumentException.ThrowIfNullOrEmpty(userId);
        string exe = SecurityElement.Escape(exePath);
        string user = SecurityElement.Escape(userId);
        string workDir = SecurityElement.Escape(DirectoryOf(exePath));
        return $"""
            <?xml version="1.0" encoding="UTF-16"?>
            <Task version="1.2" xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">
              <RegistrationInfo>
                <Description>Vigilo sistem sağlığı monitörü</Description>
              </RegistrationInfo>
              <Triggers>
                <LogonTrigger>
                  <Enabled>true</Enabled>
                  <UserId>{user}</UserId>
                  <Delay>PT15S</Delay>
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
                <ExecutionTimeLimit>PT0S</ExecutionTimeLimit>
                <AllowHardTerminate>true</AllowHardTerminate>
                <StartWhenAvailable>false</StartWhenAvailable>
                <IdleSettings>
                  <StopOnIdleEnd>false</StopOnIdleEnd>
                  <RestartOnIdle>false</RestartOnIdle>
                </IdleSettings>
                <Priority>7</Priority>
              </Settings>
              <Actions Context="Author">
                <Exec>
                  <Command>"{exe}"</Command>
                  <WorkingDirectory>{workDir}</WorkingDirectory>
                </Exec>
              </Actions>
            </Task>
            """;
    }

    /// <summary>Folder of a Windows path. Done by hand instead of Path.GetDirectoryName: XML generation is OS-independent (tests).</summary>
    private static string DirectoryOf(string path)
    {
        int slash = path.LastIndexOfAny(['\\', '/']);
        return slash > 0 ? path[..slash] : "";
    }

    /// <summary>
    /// Because the task runs with administrator rights, the exe must live in a folder only administrators can write
    /// (Program Files). Otherwise any process that replaces the exe or drops a DLL next to it becomes administrator at every
    /// logon without a UAC prompt. The path must not contain ".."; the root comparison is case-insensitive.
    /// </summary>
    public static bool IsTrustedLocation(string exePath, IReadOnlyList<string> protectedRoots)
    {
        ArgumentNullException.ThrowIfNull(protectedRoots);
        if (string.IsNullOrWhiteSpace(exePath) || exePath.Contains("..", StringComparison.Ordinal) || exePath.StartsWith(@"\\", StringComparison.Ordinal))
        {
            return false;
        }

        foreach (string root in protectedRoots)
        {
            if (string.IsNullOrWhiteSpace(root))
            {
                continue;
            }

            string prefix = root.TrimEnd('\\', '/') + "\\";
            if (exePath.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) && exePath.Length > prefix.Length)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Does the registered task (schtasks /Query /XML output) run this exe? False if the app was moved.</summary>
    public static bool CommandMatches(string taskXml, string exePath)
    {
        try
        {
            var doc = XDocument.Parse(taskXml);
            foreach (var command in doc.Descendants())
            {
                if (command.Name.LocalName == "Command")
                {
                    return string.Equals(command.Value.Trim().Trim('"'), exePath, StringComparison.OrdinalIgnoreCase);
                }
            }

            return false;
        }
        catch (XmlException)
        {
            return false;
        }
    }
}
