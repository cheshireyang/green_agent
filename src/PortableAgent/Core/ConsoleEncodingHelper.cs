using System.Runtime.InteropServices;
using System.Text;

namespace PortableAgent.Core;

public static class ConsoleEncodingHelper
{
    [DllImport("kernel32.dll")]
    private static extern bool SetConsoleCP(uint wCodePageID);

    [DllImport("kernel32.dll")]
    private static extern bool SetConsoleOutputCP(uint wCodePageID);

    public static void Apply()
    {
        var forceUtf8 = string.Equals(Environment.GetEnvironmentVariable("AGENT_FORCE_UTF8"), "1", StringComparison.Ordinal);
        var forceSystem = string.Equals(Environment.GetEnvironmentVariable("AGENT_FORCE_SYSTEM_CP"), "1", StringComparison.Ordinal);
        var utf8Friendly = forceUtf8 || (!forceSystem && IsUtf8FriendlyHost());

        if (utf8Friendly)
        {
            var utf8 = new UTF8Encoding(false);
            TrySetCodePage(65001);
            Console.InputEncoding = utf8;
            Console.OutputEncoding = utf8;
        }
        else
        {
            var system = Encoding.Default;
            TrySetCodePage((uint)system.CodePage);
            Console.InputEncoding = system;
            Console.OutputEncoding = system;
        }
    }

    private static bool IsUtf8FriendlyHost()
    {
        if (!string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("WT_SESSION"))) return true;
        if (!string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("TERM_PROGRAM"))) return true;
        if (!string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("ConEmuANSI"))) return true;
        if (!string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("ANSICON"))) return true;
        return false;
    }

    private static void TrySetCodePage(uint codePage)
    {
        try
        {
            SetConsoleCP(codePage);
            SetConsoleOutputCP(codePage);
        }
        catch
        {
            // ignore on non-windows or restricted hosts
        }
    }
}
