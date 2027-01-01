using SaveApp.Media.Files;

namespace SaveApp.Media.Tests;

public class ContentTypesTests
{
    [Theory]
    [InlineData("image/png", "image/png")]
    [InlineData("Audio/MPEG", "audio/mpeg")]
    [InlineData("audio/x-m4a", "audio/x-m4a")]
    [InlineData("audio/ogg; codecs=opus", "audio/ogg")]
    public void ImagesAndAudio_AreAllowed(string type, string expected) => Assert.Equal(expected, ContentTypes.Normalize(type));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("png")]
    [InlineData("image/*")]
    [InlineData("image/png\r\nX-Header: 1")]
    [InlineData("text/html")]
    [InlineData("video/mp4")]
    [InlineData("imagex/png")]
    [InlineData("image/svg+xml")]
    [InlineData("IMAGE/SVG+XML; charset=utf-8")]
    [InlineData("image/other+xml")]
    public void OtherTypes_AreNot(string? type) => Assert.Null(ContentTypes.Normalize(type));
}
