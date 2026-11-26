using System.Runtime.InteropServices;

[assembly: DefaultDllImportSearchPaths(DllImportSearchPath.System32)]

namespace PrivacyMasker;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        if (!SetDefaultDllDirectories(0x800)) return 1;
        ApplicationConfiguration.Initialize();
        try
        {
            if (args is ["--self-test", var output])
                return SelfTest.Run(output);
            using var form = new MainForm();
            Application.Run(form);
            return 0;
        }
        finally { OcrAssets.CleanUp(); }
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetDefaultDllDirectories(uint flags);
}

