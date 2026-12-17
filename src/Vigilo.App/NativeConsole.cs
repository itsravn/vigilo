using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace Vigilo.App;

/// <summary>Attaches to the parent console so a WinExe process can write to it.</summary>
internal static partial class NativeConsole
{
    private const int AttachParentProcess = -1;

    public static void AttachToParentOrCreate()
    {
        // If output is redirected to a file/pipe the handle is already valid; no need to attach to a console.
        if (!Console.IsOutputRedirected && !AttachConsole(AttachParentProcess))
        {
            AllocConsole();
        }

        var stdout = new StreamWriter(Console.OpenStandardOutput(), WriterEncoding()) { AutoFlush = true };
        Console.SetOut(stdout);
        try
        {
            Console.OutputEncoding = Encoding.UTF8;
        }
        catch (IOException)
        {
            // Encoding cannot be set on redirected output; a UTF-8 writer is enough.
        }
    }

    /// <summary>
    /// Attaches only if the parent process is in a console (PowerShell, dotnet run); never opens a new window.
    /// Used to print the progress of the self-test that runs in the tray.
    /// </summary>
    public static bool TryAttachParent()
    {
        if (!Console.IsOutputRedirected && !AttachConsole(AttachParentProcess))
        {
            return false;
        }

        var stdout = new StreamWriter(Console.OpenStandardOutput(), WriterEncoding()) { AutoFlush = true };
        Console.SetOut(stdout);
        try
        {
            Console.OutputEncoding = Encoding.UTF8;
        }
        catch (IOException)
        {
        }

        Attached = true;
        return true;
    }

    public static bool Attached { get; private set; }

    /// <summary>Opens its own console window if there is no parent console.</summary>
    public static bool CreateOwn()
    {
        if (!AllocConsole())
        {
            return false;
        }

        var stdout = new StreamWriter(Console.OpenStandardOutput(), WriterEncoding()) { AutoFlush = true };
        Console.SetOut(stdout);
        try
        {
            Console.OutputEncoding = Encoding.UTF8;
        }
        catch (IOException)
        {
        }

        Attached = true;
        return true;
    }

    /// <summary>Writes a timestamped line if attached to a console; otherwise does nothing.</summary>
    public static void Log(string message)
    {
        if (!Attached)
        {
            return;
        }

        try
        {
            Console.Out.WriteLine(DateTime.Now.ToString("HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture) + "  " + message);
        }
        catch (IOException)
        {
            // Stop writing if the console was closed.
            Attached = false;
        }
    }

    /// <summary>
    /// When output is redirected to a pipe (PowerShell "| Out-Host", "> file") the reader decodes the bytes with the
    /// parent console's code page (usually 857 on Turkish Windows); if we write UTF-8, "ş" shows up as "┼ş".
    /// So the parent console's code page is looked up and used. UTF-8 is used when writing to the console directly.
    /// </summary>
    private static Encoding WriterEncoding()
    {
        if (!Console.IsOutputRedirected)
        {
            return new UTF8Encoding(false);
        }

        uint codePage = 0;
        if (AttachConsole(AttachParentProcess))
        {
            codePage = GetConsoleOutputCP();
            FreeConsole();
        }

        if (codePage is 0 or 65001)
        {
            return new UTF8Encoding(false);
        }

        try
        {
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
            return Encoding.GetEncoding((int)codePage);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException)
        {
            return new UTF8Encoding(false);
        }
    }

    [LibraryImport("kernel32.dll")]
    private static partial uint GetConsoleOutputCP();

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool FreeConsole();

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool AttachConsole(int processId);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool AllocConsole();
}
