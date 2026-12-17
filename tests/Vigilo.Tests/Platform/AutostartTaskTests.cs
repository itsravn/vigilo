using System.Xml.Linq;
using Vigilo.Core.Platform;

namespace Vigilo.Tests.Platform;

public sealed class AutostartTaskTests
{
    private static readonly XNamespace Ns = "http://schemas.microsoft.com/windows/2004/02/mit/task";

    [Fact]
    public void Valid_XML_and_expected_settings()
    {
        var doc = XDocument.Parse(AutostartTask.BuildXml(@"C:\Program Files\Vigilo\Vigilo.App.exe", @"PC\kullanici"));
        var task = doc.Root!;

        Assert.Equal("HighestAvailable", task.Descendants(Ns + "RunLevel").Single().Value);
        Assert.Equal("PT0S", task.Descendants(Ns + "ExecutionTimeLimit").Single().Value);
        Assert.Equal("false", task.Descendants(Ns + "DisallowStartIfOnBatteries").Single().Value);
        Assert.Equal("false", task.Descendants(Ns + "StopIfGoingOnBatteries").Single().Value);
        Assert.Equal("PT15S", task.Descendants(Ns + "LogonTrigger").Single().Element(Ns + "Delay")!.Value);
        Assert.Equal("\"C:\\Program Files\\Vigilo\\Vigilo.App.exe\"", task.Descendants(Ns + "Command").Single().Value);
        Assert.Equal(@"C:\Program Files\Vigilo", task.Descendants(Ns + "WorkingDirectory").Single().Value);
    }

    [Fact]
    public void Special_characters_are_escaped()
    {
        string xml = AutostartTask.BuildXml(@"C:\Oyun & Araç\<v>\Vigilo.App.exe", @"PC\ali&veli");
        var doc = XDocument.Parse(xml);

        Assert.Equal(@"PC\ali&veli", doc.Descendants(Ns + "UserId").First().Value);
        Assert.Contains("Oyun & Araç", doc.Descendants(Ns + "Command").Single().Value, StringComparison.Ordinal);
    }

    [Fact]
    public void Empty_path_or_user_is_rejected()
    {
        Assert.Throws<ArgumentException>(() => AutostartTask.BuildXml("", "u"));
        Assert.Throws<ArgumentException>(() => AutostartTask.BuildXml("x.exe", ""));
    }

    private static readonly string[] Roots = [@"C:\Program Files", @"C:\Program Files (x86)"];

    [Theory]
    [InlineData(@"C:\Program Files\Vigilo\Vigilo.App.exe", true)]
    [InlineData(@"c:\program files\Vigilo\Vigilo.App.exe", true)]
    [InlineData(@"C:\Program Files (x86)\Vigilo\Vigilo.App.exe", true)]
    [InlineData(@"C:\Program FilesX\Vigilo.App.exe", false)]
    [InlineData(@"C:\Users\ali\Downloads\Vigilo\Vigilo.App.exe", false)]
    [InlineData(@"C:\Program Files\..\Users\ali\Vigilo.App.exe", false)]
    [InlineData(@"\\sunucu\Program Files\Vigilo.App.exe", false)]
    [InlineData(@"C:\Program Files\", false)]
    [InlineData("", false)]
    public void Yalnizca_korumali_klasordeki_exe_icin_gorev_kurulur(string path, bool expected) =>
        Assert.Equal(expected, AutostartTask.IsTrustedLocation(path, Roots));

    [Fact]
    public void Registered_task_command_is_compared_with_current_path()
    {
        string exe = @"C:\Program Files\Vigilo\Vigilo.App.exe";
        string xml = AutostartTask.BuildXml(exe, "PC\\u");
        Assert.True(AutostartTask.CommandMatches(xml, exe));
        Assert.True(AutostartTask.CommandMatches(xml, exe.ToUpperInvariant()));
        Assert.False(AutostartTask.CommandMatches(xml, @"D:\Eski\Vigilo.App.exe"));
        Assert.False(AutostartTask.CommandMatches("bozuk <", exe));
    }
}
