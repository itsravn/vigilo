using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace Vigilo.App;

/// <summary>WinExe bir süreçten konsola yazabilmek için üst konsola bağlanır.</summary>
internal static partial class NativeConsole
{
    private const int AttachParentProcess = -1;

    public static void AttachToParentOrCreate()
    {
        // Çıktı bir dosyaya/boruya yönlendirilmişse tanıtıcı zaten geçerlidir; konsola bağlanmaya gerek yok.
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
            // Yönlendirilmiş çıktıda kodlama ayarlanamaz; UTF-8 yazıcı yeterli.
        }
    }

    /// <summary>
    /// Yalnızca üst süreç bir konsoldaysa (PowerShell, dotnet run) ona bağlanır; yeni pencere açmaz.
    /// Tepside çalışan öz testin ilerlemesini konsola yazmak için.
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

    /// <summary>Üst konsol yoksa kendi konsol penceresini açar.</summary>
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

    /// <summary>Konsola bağlıysa saatli bir satır yazar; değilse hiçbir şey yapmaz.</summary>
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
            // Konsol kapatıldıysa yazmayı bırak.
            Attached = false;
        }
    }

    /// <summary>
    /// Çıktı bir boruya yönlendirilmişse (PowerShell "| Out-Host", "> dosya") okuyan taraf baytları üst
    /// konsolun kod sayfasıyla (Türkçe Windows'ta çoğunlukla 857) çözer; UTF-8 yazarsak "ş" "┼ş" görünür.
    /// Bu yüzden üst konsolun kod sayfası öğrenilip onunla yazılır. Konsola doğrudan yazarken UTF-8 kullanılır.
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
