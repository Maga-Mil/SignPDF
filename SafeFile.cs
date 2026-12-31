using System;
using System.IO;

namespace SignPdf;

/// <summary>Запис файлу так, щоб збій на будь-якому кроці не зіпсував наявний файл.</summary>
static class SafeFile
{
    /// <summary>Пише дані в тимчасовий файл поруч і лише тоді замінює ним цільовий.</summary>
    /// <param name="copy">Копіювання з перезаписом; тести підміняють його, щоб імітувати збій.</param>
    public static void Write(string target, byte[] data, Action<string, string>? copy = null)
    {
        string temp = $"{target}.signpdf.tmp";
        bool existed = File.Exists(target);
        try
        {
            File.WriteAllBytes(temp, data);
            if (existed) Replace(temp, target, copy ?? CopyOver);
            else File.Move(temp, target);
        }
        finally
        {
            // Якщо оригінал зник під час невдалої заміни, тимчасовий файл — єдина копія документа.
            if (!existed || File.Exists(target)) TryDelete(temp);
        }
    }

    private static void Replace(string temp, string target, Action<string, string> copy)
    {
        try { File.Replace(temp, target, null); }
        catch (IOException) when (File.Exists(target)) { Overwrite(temp, target, copy); }   // деякі мережеві диски не вміють Replace
        catch (IOException ex)
        {
            // Windows може прибрати оригінал, але не встигнути перейменувати новий файл.
            try { File.Move(temp, target); }
            catch (Exception) { throw new IOException($"Замінити файл не вдалося. Підписаний документ лежить тут: {temp}", ex); }
        }
    }

    /// <summary>Пише поверх наявного файлу. Це не миттєво, тож спершу робимо резервну копію і в разі збою повертаємо її.</summary>
    private static void Overwrite(string temp, string target, Action<string, string> copy)
    {
        // Стара копія могла лишитися після збою й бути єдиною цілою — ніколи її не перезаписуємо.
        string backup = $"{target}.signpdf.bak";
        for (int i = 2; File.Exists(backup); i++) backup = $"{target}.signpdf ({i}).bak";
        try { File.Copy(target, backup); }
        catch (Exception)     // до оригіналу ще не торкалися
        {
            TryDelete(backup);
            throw;
        }

        try { copy(temp, target); }
        catch (Exception ex)
        {
            try { if (!SameContent(backup, target)) copy(backup, target); }
            catch (Exception) { throw new IOException($"Запис перервався, файл міг пошкодитися. Копія оригіналу лежить тут: {backup}", ex); }
            TryDelete(backup);
            throw;
        }
        TryDelete(backup);
    }

    private static void CopyOver(string source, string target) => File.Copy(source, target, true);

    private static bool SameContent(string first, string second) => File.ReadAllBytes(first).AsSpan().SequenceEqual(File.ReadAllBytes(second));

    private static void TryDelete(string path)
    {
        try { File.Delete(path); } catch (Exception) { }
    }
}
