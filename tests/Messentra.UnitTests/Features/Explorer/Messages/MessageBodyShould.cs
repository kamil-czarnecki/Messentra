using System.Text;
using Messentra.Features.Explorer.Messages;
using Shouldly;
using Xunit;

namespace Messentra.UnitTests.Features.Explorer.Messages;

public sealed class MessageBodyShould
{
    [Fact]
    public void CopyForDisplay_SharingTheBytesButNotTheTextCache()
    {
        // Arrange
        var body = MessageBody.FromBytes(BinaryData.FromBytes(new byte[] { 0xFF, 0x01 }));

        // Act
        var copy = body.CopyForDisplay();

        // Assert
        copy.ShouldNotBeSameAs(body);
        copy.ShouldBe(body);
        copy.Bytes.ShouldBeSameAs(body.Bytes);
        copy.Text.ShouldBe("FF 01");
    }

    [Fact]
    public void BeTextWithUnchangedContent_WhenBytesAreValidUtf8()
    {
        // Arrange
        const string json = "{\"note\":\"zażółć\"}";

        // Act
        var body = MessageBody.FromBytes(BinaryData.FromString(json));

        // Assert
        body.Type.ShouldBe(BodyType.Text);
        body.Text.ShouldBe(json);
    }

    [Fact]
    public void BeBinaryShownAsHex_WhenBytesAreNotValidUtf8()
    {
        // Arrange
        byte[] bytes = [0xFF, 0xFE, 0x00, 0x80, 0x1F, 0x8B];

        // Act
        var body = MessageBody.FromBytes(BinaryData.FromBytes(bytes));

        // Assert
        body.Type.ShouldBe(BodyType.Binary);
        body.Text.ShouldBe("FF FE 00 80 1F 8B");
        body.Length.ShouldBe(6);
        body.Bytes.ToArray().ShouldBe(bytes);
    }

    [Fact]
    public void BeEmptyText_WhenBodyIsEmpty()
    {
        // Arrange
        var bytes = BinaryData.FromBytes(Array.Empty<byte>());

        // Act
        var body = MessageBody.FromBytes(bytes);

        // Assert
        body.Type.ShouldBe(BodyType.Text);
        body.Text.ShouldBe(string.Empty);
    }

    [Fact]
    public void KeepUtf8ByteOrderMark_WhenTextStartsWithIt()
    {
        // Arrange
        byte[] bytes = [.. Encoding.UTF8.GetPreamble(), .. Encoding.UTF8.GetBytes("hello")];

        // Act
        var body = MessageBody.FromBytes(BinaryData.FromBytes(bytes));

        // Assert
        body.Type.ShouldBe(BodyType.Text);
        BinaryData.FromString(body.Text).ToArray().ShouldBe(bytes);
    }

    [Fact]
    public void RoundTripBinaryBodyThroughBase64()
    {
        // Arrange
        var body = MessageBody.FromBytes(BinaryData.FromBytes(new byte[] { 0xFF, 0x00, 0x80 }));

        // Act
        var restored = MessageBody.FromBase64(body.ToBase64());

        // Assert
        restored.ShouldBe(body);
        restored.Type.ShouldBe(BodyType.Binary);
    }

    [Fact]
    public void ReuseDisplayText_WhenReadRepeatedly()
    {
        // Arrange
        var body = MessageBody.FromText(new string('x', 10_000));

        // Act
        var first = body.Text;
        var second = body.Text;

        // Assert
        ReferenceEquals(first, second).ShouldBeTrue();
    }

    [Fact]
    public void ReuseHexText_WhenBinaryBodyIsReadRepeatedly()
    {
        // Arrange
        var body = MessageBody.FromBytes(BinaryData.FromBytes(new byte[] { 0xFF, 0x00, 0x80 }));

        // Act
        var first = body.Text;
        var second = body.Text;

        // Assert
        ReferenceEquals(first, second).ShouldBeTrue();
    }

    [Fact]
    public void FormatHexWithoutPerByteAllocations()
    {
        // Arrange
        var bytes = new byte[256 * 1024];
        Array.Fill(bytes, (byte)0xFF);
        var body = MessageBody.FromBytes(BinaryData.FromBytes(bytes));
        var hexStringSize = (long)(bytes.Length * 3 - 1) * sizeof(char);

        // Act
        var before = GC.GetAllocatedBytesForCurrentThread();
        var hex = body.Text;
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        // Assert
        hex.Length.ShouldBe(bytes.Length * 3 - 1);
        allocated.ShouldBeLessThan(hexStringSize * 2);
    }

    [Fact]
    public void BeEqual_WhenBytesAreEqual()
    {
        // Arrange
        var first = MessageBody.FromText("same");
        var second = MessageBody.FromBytes(BinaryData.FromString("same"));

        // Act
        var areEqual = first.Equals(second) && first.GetHashCode() == second.GetHashCode();

        // Assert
        areEqual.ShouldBeTrue();
    }
}
