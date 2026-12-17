using System.Security;
using System.Xml;
using System.Xml.Linq;

namespace Vigilo.Core.Platform;

/// <summary>
/// "Windows ile başlat": Görev Zamanlayıcı görevi. Oturum açılışında, en yüksek yetkiyle (PawnIO için)
/// çalışır; böylece her açılışta UAC penceresi çıkmaz.
/// </summary>
public static class AutostartTask
{
    public const string TaskName = "Vigilo";

    /// <summary>schtasks /Create /XML için görev tanımı (UTF-16).</summary>
    /// <param name="exePath">Uygulamanın tam yolu.</param>
    /// <param name="userId">Görevin tetikleneceği kullanıcı (DOMAIN\kullanıcı). Yerel görev tanımında kalır, dışarı gönderilmez.</param>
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

    /// <summary>Windows yolunun klasörü. Path.GetDirectoryName yerine elle: XML üretimi işletim sisteminden bağımsız (test).</summary>
    private static string DirectoryOf(string path)
    {
        int slash = path.LastIndexOfAny(['\\', '/']);
        return slash > 0 ? path[..slash] : "";
    }

    /// <summary>
    /// Görev yönetici yetkisiyle çalışacağı için exe yalnızca yöneticilerin yazabildiği bir klasörde olmalı
    /// (Program Files). Aksi halde exe'yi veya yanına DLL bırakan herhangi bir süreç, her oturum açılışında
    /// UAC sorulmadan yönetici olur. Yol ".." içeremez; kök karşılaştırması büyük/küçük harf duyarsızdır.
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

    /// <summary>Kayıtlı görev (schtasks /Query /XML çıktısı) bu exe'yi mi çalıştırıyor? Uygulama taşındıysa false.</summary>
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
