using Xunit;
using YokWare.VanillaMenu;

namespace DarkwoodMP.PathB.Tests;

public class TextEditBufferTests
{
    [Fact]
    public void InsertMoveHomeEndDeleteAndBackspaceWorkAtCaret()
    {
        var buf = new TextEditBuffer();
        buf.Reset("hello world");
        buf.MoveLeft(word: true);
        Assert.Equal(6, buf.Caret);

        buf.InsertString("dark ", 64);
        Assert.Equal("hello dark world", buf.Text);
        Assert.Equal(11, buf.Caret);

        buf.MoveHome();
        Assert.Equal(0, buf.Caret);
        Assert.True(buf.Delete(word: true));
        Assert.Equal("dark world", buf.Text);

        buf.MoveEnd();
        Assert.True(buf.Backspace(word: true));
        Assert.Equal("dark ", buf.Text);
    }

    [Fact]
    public void SelectAllReplacesOrClearsAndRespectsMaxLength()
    {
        var buf = new TextEditBuffer();
        buf.Reset("abcdef");
        buf.SelectAllText();
        Assert.True(buf.SelectAll);

        buf.Insert('X', 4);
        Assert.Equal("X", buf.Text);
        Assert.False(buf.SelectAll);

        buf.InsertString("123456", 4);
        Assert.Equal("X123", buf.Text);
        Assert.Equal(4, buf.Caret);
    }
}
