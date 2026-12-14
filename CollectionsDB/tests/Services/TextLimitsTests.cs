using CollectionsDB.Services.Llm;

namespace CollectionsService.Tests.Services;

public class TextLimitsTests
{
    [Fact]
    public void Truncate_Null_IsEmpty() => Assert.Equal("", TextLimits.Truncate(null, 5));

    [Theory]
    [InlineData("", 5, "")]
    [InlineData("abc", 5, "abc")]
    [InlineData("abcde", 5, "abcde")]
    [InlineData("abcdef", 5, "abcde…")]
    public void Truncate_CutsOnlyLongerText(string text, int max, string expected)
    {
        Assert.Equal(expected, TextLimits.Truncate(text, max));
    }

    [Fact]
    public void Truncate_NeverSplitsASurrogatePair()
    {
        // "ab😀c": the emoji is two chars at index 2-3. Cutting at 3 would keep only its high surrogate.
        var result = TextLimits.Truncate("ab😀c", 3);

        Assert.Equal("ab…", result);
    }
}

public class OllamaTimingsTests
{
    [Theory]
    [InlineData(0L, 0L)]
    [InlineData(999_999L, 0L)]
    [InlineData(1_000_000L, 1L)]
    [InlineData(2_500_000_000L, 2500L)]
    public void Ms_ConvertsNanoseconds(long ns, long ms) => Assert.Equal(ms, OllamaTimings.Ms(ns));
}
