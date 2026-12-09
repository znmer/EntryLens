using EntryLens.Services;
using Xunit;

namespace EntryLens.Tests;

/// <summary>
/// 词库下载：体积文案、目录项、进度换算。
/// 真的下载要联网，不放在单测里——这里钉住的是「界面上那几个数字怎么算」。
/// </summary>
public sealed class DictionaryDownloadTests
{
    [Theory]
    [InlineData(0, "0 B")]
    [InlineData(512, "512 B")]
    [InlineData(2048, "2.0 KB")]
    [InlineData(5 * 1024 * 1024, "5.0 MB")]
    [InlineData(216_765_132, "206.7 MB")]
    [InlineData(1024L * 1024 * 1024, "1.0 GB")]
    public void SizeText_UsesBinaryUnits(long bytes, string expected)
        => Assert.Equal(expected, DictionaryDownloader.SizeText(bytes));

    [Fact]
    public void Progress_PercentClampedAndFormatted()
    {
        var half = new DownloadProgress(10_000_000, 20_000_000, "下载中");
        Assert.Equal(50, half.Percent, 3);
        Assert.Equal("9.5 MB / 19.1 MB", half.SizeText);

        // 服务器没给总量时不能算出 100%，也不该显示「/ 0 MB」
        var unknown = new DownloadProgress(1024 * 1024, 0, "下载中");
        Assert.Equal(0, unknown.Percent, 3);
        Assert.Equal("1.0 MB", unknown.SizeText);
    }

    [Fact]
    public void Catalog_HasDownloadableEntry()
    {
        Assert.NotEmpty(DictionaryCatalog.All);

        foreach (var package in DictionaryCatalog.All)
        {
            Assert.False(string.IsNullOrWhiteSpace(package.Id));
            Assert.False(string.IsNullOrWhiteSpace(package.Name));

            // 必须是能匿名下的直链，且落地的是 SQLite 文件（程序只认 stardict 表）
            Assert.StartsWith("https://", package.Url);
            Assert.EndsWith(".db", package.FileName);

            // 体积是给界面显示的，不能是 0（否则进度条永远算不出百分比）
            Assert.True(package.DownloadBytes > 0);
        }
    }

    [Fact]
    public void Catalog_IdsAreUnique()
    {
        // 临时文件名是 Id 拼出来的，重名会让两次下载互相覆盖
        var ids = DictionaryCatalog.All.Select(p => p.Id).ToList();
        Assert.Equal(ids.Count, ids.Distinct().Count());
    }
}
