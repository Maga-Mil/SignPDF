using System;
using System.Windows.Forms;
using Microsoft.Win32;

namespace SignPdf;

/// <summary>Пункт у меню Провідника. Лише HKCU — без прав адміністратора і без зміни програми за замовчуванням.</summary>
static class Shell
{
    public static bool IsRegistered
    {
        get
        {
            using RegistryKey? key = Registry.CurrentUser.OpenSubKey(Key);
            return key != null;
        }
    }

    public static void Register()
    {
        using RegistryKey key = Registry.CurrentUser.CreateSubKey(Key);
        key.SetValue("", "Підписати PDF");
        key.SetValue("Icon", $"\"{Application.ExecutablePath}\"");
        using RegistryKey command = key.CreateSubKey("command");
        command.SetValue("", Command);
    }

    public static void Unregister() => Registry.CurrentUser.DeleteSubKeyTree(Key, false);

    /// <summary>Якщо папку з програмою перенесли — оновити шлях.</summary>
    public static void FixPathIfMoved()
    {
        try
        {
            using (RegistryKey? key = Registry.CurrentUser.OpenSubKey(Key + @"\command"))
                if (key == null || (string?)key.GetValue("") == Command) return;
            Register();
        }
        catch (Exception) { }
    }

    private const string Key = @"Software\Classes\SystemFileAssociations\.pdf\shell\SignPdf";

    private static string Command => $"\"{Application.ExecutablePath}\" \"%1\"";
}

static class Program
{
    public const string Title = "Підпис PDF";

    [STAThread]
    private static void Main(string[] args)
    {
        ApplicationConfiguration.Initialize();     // DPI, стилі та рендер тексту — з SignPdf.csproj
        Application.ThreadException += (_, e) =>
        {
            string log = System.IO.Path.Combine(Settings.Root, "error.log");
            try { System.IO.File.AppendAllText(log, $"{DateTime.Now}\r\n{e.Exception}\r\n\r\n"); } catch (Exception) { }
            MessageBox.Show($"Сталася помилка: {e.Exception.Message}\n\nПодробиці: {log}", Title, MessageBoxButtons.OK, MessageBoxIcon.Warning);
        };
        try { Application.Run(new MainForm(args.Length > 0 ? args[0] : null)); }
        catch (DllNotFoundException) { MessageBox.Show("Поруч із SignPdf.exe має лежати pdfium.dll (розпакуйте архів повністю).", Title); }
    }
}
