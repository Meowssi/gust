using System.Text;
using Gust.Ai;

namespace Gust.Ai.Tests;

public sealed class AiKeyStoreTests : IDisposable
{
    private const string Key = "test-key-not-real-1234567890";
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "gust-ai-test-" + Guid.NewGuid().ToString("N"));
    private string KeyPath => Path.Combine(_dir, "sub", "ai-key.bin");

    public void Dispose()
    {
        if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true);
    }

    [Fact]
    public void Saves_And_Loads_The_Key()
    {
        var store = new AiKeyStore(KeyPath);
        Assert.False(store.HasKey);
        Assert.Null(store.Load());
        Assert.Null(store.Save("  " + Key + "\r\n"));
        Assert.True(store.HasKey);
        Assert.Equal(Key, new AiKeyStore(KeyPath).Load());
    }

    [Fact]
    public void The_File_Never_Holds_The_Key_In_Plain_Text()
    {
        Assert.Null(new AiKeyStore(KeyPath).Save(Key));
        var bytes = File.ReadAllBytes(KeyPath);
        foreach (var text in new[] { Encoding.UTF8.GetString(bytes), Encoding.Unicode.GetString(bytes), Convert.ToBase64String(bytes) })
            Assert.DoesNotContain(Key, text);
        Assert.Equal([KeyPath], Directory.GetFiles(Path.GetDirectoryName(KeyPath)!));
    }

    [Fact]
    public void Forget_Removes_It_And_Is_Harmless_Twice()
    {
        var store = new AiKeyStore(KeyPath);
        Assert.Null(store.Forget()); // never saved, folder not there
        store.Save(Key);
        Assert.Null(store.Forget());
        Assert.False(store.HasKey);
        Assert.Null(store.Load());
        Assert.Null(store.Forget());
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("short")]
    [InlineData("two words of key text")]
    [InlineData("line-one-of-key\nline-two")]
    [InlineData("kéy-with-an-accent-in-it")]
    public void Refuses_What_Cannot_Be_A_Key_Without_Echoing_It(string key)
    {
        var why = new AiKeyStore(KeyPath).Save(key);
        Assert.NotNull(why);
        if (key.Trim().Length > 0) Assert.DoesNotContain(key.Trim(), why);
        Assert.False(File.Exists(KeyPath));
    }

    [Fact]
    public void A_Damaged_File_Loads_As_No_Key()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(KeyPath)!);
        File.WriteAllText(KeyPath, "not encrypted at all");
        Assert.Null(new AiKeyStore(KeyPath).Load());
    }

    [Fact]
    public void Default_Path_Is_In_The_Users_Own_Local_Profile()
    {
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        Assert.Equal(Path.Combine(local, "Gust", "ai-key.bin"), AiKeyStore.DefaultPath);
    }
}
