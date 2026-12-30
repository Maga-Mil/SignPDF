using System.Runtime.CompilerServices;
using System.Text;
using Xunit.Sdk;
using Xunit.v3;

// PDFium не потокобезпечний, а налаштування спільні на весь процес.
[assembly: Parallelization(Mode = ParallelMode.None)]

namespace SignPdf.Tests;

/// <summary>Підміняє %APPDATA%\SignPdf тимчасовою папкою, щоб тести не торкалися справжніх підписів і налаштувань.</summary>
static class TestSetup
{
    public static readonly string Folder = Path.Combine(Path.GetTempPath(), $"SignPdf.Tests.{Guid.NewGuid():N}");

    [ModuleInitializer]
    public static void Initialize()
    {
        Directory.CreateDirectory(Folder);
        // Settings читає файл один раз, тому вміст для SettingsTests готуємо наперед.
        File.WriteAllLines(Path.Combine(Folder, "settings.ini"), [@"dir.test=C:\a=b\c", "width.Підпис=синій=55.5"], Encoding.UTF8);
        AppContext.SetData(Settings.FolderOverride, Folder);
        AppDomain.CurrentDomain.ProcessExit += (_, _) =>
        {
            try { Directory.Delete(Folder, true); } catch (IOException) { }
        };
    }
}
