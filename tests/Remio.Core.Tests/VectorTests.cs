using System.Text.Json;
using Remio.Core.Sync;

namespace Remio.Core.Tests;

/// The shared vectors of remio-core: server, web, Android and Apple pass the same ones.
public class VectorTests
{
    private static JsonElement Vectors()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "remio-core", "vectors", "sync.json"))) dir = dir.Parent;
        return JsonDocument.Parse(File.ReadAllText(Path.Combine(dir!.FullName, "remio-core", "vectors", "sync.json"))).RootElement;
    }

    [Fact]
    public void HlcParse()
    {
        foreach (var v in Vectors().GetProperty("hlc_parse").EnumerateArray())
        {
            var input = v.GetProperty("in").GetString()!;
            var got = Hlc.Parse(input);
            if (v.TryGetProperty("invalid", out _)) Assert.True(got is null, input);
            else Assert.Equal(new Hlc(v.GetProperty("wall").GetInt64(), v.GetProperty("counter").GetInt32(), v.GetProperty("tag").GetString()!), got);
        }
    }

    [Fact]
    public void HlcCompare()
    {
        foreach (var v in Vectors().GetProperty("hlc_compare").EnumerateArray())
            Assert.Equal(v.GetProperty("cmp").GetInt32(), Math.Sign(Hlc.Compare(v.GetProperty("a").GetString()!, v.GetProperty("b").GetString()!)));
    }

    [Fact]
    public void FractionalBetween()
    {
        foreach (var v in Vectors().GetProperty("fractional_between").EnumerateArray())
        {
            string? a = v.GetProperty("a").GetString(), b = v.GetProperty("b").GetString();
            if (v.TryGetProperty("error", out _)) Assert.Throws<ArgumentException>(() => FractionalIndex.Between(a, b));
            else Assert.Equal(v.GetProperty("key").GetString(), FractionalIndex.Between(a, b));
        }
    }
}
