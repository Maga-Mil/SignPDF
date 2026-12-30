using Xunit;

namespace SignPdf.Tests;

/// <summary>Збій запису не має зачепити файл користувача.</summary>
public sealed class SafeFileTests : IDisposable
{
    private static readonly byte[] _original = [.. Enumerable.Repeat((byte)1, 5000)];
    private static readonly byte[] _signed = [.. Enumerable.Repeat((byte)2, 8000)];

    private readonly string _folder = Directory.CreateDirectory(Path.Combine(TestSetup.Folder, $"{Guid.NewGuid():N}")).FullName;
    private readonly string _target;

    public SafeFileTests()
    {
        _target = Path.Combine(_folder, "документ.pdf");
        File.WriteAllBytes(_target, _original);
    }

    public void Dispose()
    {
        foreach (string file in Directory.GetFiles(_folder)) File.SetAttributes(file, FileAttributes.Normal);
        Directory.Delete(_folder, true);
    }

    [Fact]
    public void Creates_a_new_file()
    {
        File.Delete(_target);
        SafeFile.Write(_target, _signed);
        AssertOnlyFile(_signed);
    }

    [Fact]
    public void Replaces_an_existing_file()
    {
        SafeFile.Write(_target, _signed);
        AssertOnlyFile(_signed);
    }

    [Fact]
    public void Read_only_file_stays_intact()
    {
        File.SetAttributes(_target, FileAttributes.ReadOnly);
        Assert.ThrowsAny<Exception>(() => SafeFile.Write(_target, _signed));
        AssertOnlyFile(_original);
    }

    [Fact]
    public void File_locked_by_another_program_stays_intact()
    {
        using (new FileStream(_target, FileMode.Open, FileAccess.Read, FileShare.Read))
            Assert.ThrowsAny<IOException>(() => SafeFile.Write(_target, _signed));
        AssertOnlyFile(_original);
    }

    [Fact]
    public void Overwrites_in_place_when_the_file_cannot_be_replaced()
    {
        using (BlockReplace()) SafeFile.Write(_target, _signed);
        AssertOnlyFile(_signed);
    }

    [Fact]
    public void Interrupted_overwrite_restores_the_original()
    {
        int calls = 0;
        using (BlockReplace())
        {
            var error = Assert.Throws<IOException>(() => SafeFile.Write(_target, _signed, (source, target) =>
            {
                if (++calls == 1) WriteHalfAndFail(source, target);
                File.Copy(source, target, true);
            }));
            Assert.Equal("диск зник", error.Message);
        }
        Assert.Equal(2, calls);
        AssertOnlyFile(_original);
    }

    [Fact]
    public void Backup_is_kept_when_the_original_cannot_be_restored()
    {
        string backup = $"{_target}.signpdf.bak";
        using (BlockReplace())
        {
            var error = Assert.Throws<IOException>(() => SafeFile.Write(_target, _signed, WriteHalfAndFail));
            Assert.Contains(backup, error.Message);
        }
        Assert.Equal(_original, File.ReadAllBytes(backup));
    }

    [Fact]
    public void Retry_after_a_failure_does_not_destroy_the_old_backup()
    {
        string backup = $"{_target}.signpdf.bak";
        using (BlockReplace())
        {
            Assert.Throws<IOException>(() => SafeFile.Write(_target, _signed, WriteHalfAndFail));
            SafeFile.Write(_target, _signed);
        }
        Assert.Equal(_signed, File.ReadAllBytes(_target));
        Assert.Equal(_original, File.ReadAllBytes(backup));
    }

    [Fact]
    public void Missing_folder_is_reported()
    {
        Assert.Throws<DirectoryNotFoundException>(() => SafeFile.Write(Path.Combine(_folder, "немає", "a.pdf"), _signed));
        AssertOnlyFile(_original);
    }

    /// <summary>Чужа програма тримає файл так, що перезаписати його можна, а замінити — ні.</summary>
    private FileStream BlockReplace() => new(_target, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);

    private static void WriteHalfAndFail(string source, string target)
    {
        byte[] data = File.ReadAllBytes(source);
        using (var stream = new FileStream(target, FileMode.Create, FileAccess.Write, FileShare.ReadWrite)) stream.Write(data, 0, data.Length / 2);
        throw new IOException("диск зник");
    }

    /// <summary>Вміст правильний, а тимчасових файлів поруч не лишилося.</summary>
    private void AssertOnlyFile(byte[] expected)
    {
        Assert.Equal([_target], Directory.GetFiles(_folder));
        Assert.Equal(expected, File.ReadAllBytes(_target));
    }
}
