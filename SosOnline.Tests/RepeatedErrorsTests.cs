using System.Linq;
using Xunit;

namespace SosOnline.Tests;

public class RepeatedErrorsTests
{
    [Fact]
    public void AFloodKeepsTheFirstCopiesThenPowersOfTen()
    {
        var errors = new RepeatedErrors();
        var kept = Enumerable.Range(1, 100_000).Where(_ => errors.Keep("NaN collider", out string _)).ToArray();
        Assert.Equal(new[] { 1, 2, 3, 4, 5, 10, 100, 1000, 10_000, 100_000 }, kept);
    }

    [Fact]
    public void EachMessageHasItsOwnCount()
    {
        var errors = new RepeatedErrors();
        for (int i = 0; i < 50; i++) errors.Keep("one", out _);
        Assert.True(errors.Keep("two", out string note));
        Assert.Equal("", note);
    }

    [Fact]
    public void TheNoteSaysWhichCopyItIs()
    {
        var errors = new RepeatedErrors();
        string note = "";
        for (int i = 0; i < 100; i++) errors.Keep("one", out note);
        Assert.Contains("100", note);
    }

    [Fact]
    public void MessagesThatNeverRepeatAreAllKept()
    {
        var errors = new RepeatedErrors();
        for (int i = 0; i < RepeatedErrors.MaxMessages * 3; i++) Assert.True(errors.Keep("error " + i, out _));
        Assert.True(errors.Keep(null, out _));
    }
}
