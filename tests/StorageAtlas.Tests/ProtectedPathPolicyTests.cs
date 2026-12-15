using StorageAtlas.Domain.Policies;

namespace StorageAtlas.Tests;

public sealed class ProtectedPathPolicyTests
{
    private readonly ProtectedPathPolicy _policy = new();

    [Theory]
    [InlineData(@"C:\")]
    [InlineData(@"D:\")]
    [InlineData(@"C:")]
    [InlineData(@"C:\Windows")]
    [InlineData(@"C:\Windows\System32\notepad.exe")]
    [InlineData(@"c:\program files")]
    [InlineData(@"C:\Program Files\Common Files")]
    [InlineData(@"C:\Program Files (x86)\TestApp")]
    [InlineData(@"D:\$Recycle.Bin")]
    [InlineData(@"E:\$Recycle.Bin\S-1-5-21\file.tmp")]
    [InlineData(@"C:\System Volume Information")]
    [InlineData(@"F:\System Volume Information\WPSettings.dat")]
    public void IsProtected_ReturnsTrue_ForProtectedSystemAndVolumePaths(string path)
    {
        Assert.True(_policy.IsProtected(path));
    }

    [Theory]
    [InlineData(@"C:\Users\Developer\Downloads\archive.zip")]
    [InlineData(@"D:\Projects\StorageAtlas\README.md")]
    [InlineData(@"E:\Backup\Photos\2026")]
    public void IsProtected_ReturnsFalse_ForNormalUserPaths(string path)
    {
        Assert.False(_policy.IsProtected(path));
    }
}
