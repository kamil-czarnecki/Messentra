using System.Text;

namespace Messentra.Features.Explorer.Messages;

public enum BodyType
{
    Text,
    Binary
}

/// <summary>
/// A message body as the raw bytes stored on the broker. <see cref="BodyType.Text"/> bodies are valid UTF-8;
/// anything else (protobuf, gzip, ...) is <see cref="BodyType.Binary"/> and must be sent, exported and imported
/// as the original bytes - decoding it as text would replace invalid bytes and corrupt it.
/// </summary>
public sealed class MessageBody : IEquatable<MessageBody>
{
    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);
    private const string HexDigits = "0123456789ABCDEF";

    private string? _text;

    private MessageBody(BinaryData bytes, BodyType type)
    {
        Bytes = bytes;
        Type = type;
    }

    public BinaryData Bytes { get; }
    public BodyType Type { get; }

    public int Length => Bytes.ToMemory().Length;

    /// <summary>
    /// Text for text bodies; space separated hex bytes (e.g. "FF FE 00") for binary bodies. Built once per body:
    /// search and rendering read it repeatedly and the bytes never change.
    /// </summary>
    public string Text => _text ??= Type == BodyType.Text ? Bytes.ToString() : ToHex(Bytes.ToMemory());

    /// <summary>
    /// The same body (sharing its bytes) with its own <see cref="Text"/> cache, for showing a body that is kept
    /// long-term (e.g. in a summary) without keeping its display text alongside it.
    /// </summary>
    public MessageBody CopyForDisplay() => new(Bytes, Type);

    public static MessageBody FromBytes(BinaryData bytes) =>
        new(bytes, IsValidUtf8(bytes) ? BodyType.Text : BodyType.Binary);

    public static MessageBody FromText(string text) => new(BinaryData.FromString(text), BodyType.Text);

    public static MessageBody FromBase64(string base64) =>
        FromBytes(BinaryData.FromBytes(Convert.FromBase64String(base64)));

    public string ToBase64() => Convert.ToBase64String(Bytes.ToMemory().Span);

    // Writes "FF FE 00" straight into one string of the final size (no per-byte allocations)
    private static string ToHex(ReadOnlyMemory<byte> bytes) =>
        bytes.IsEmpty
            ? string.Empty
            : string.Create(bytes.Length * 3 - 1, bytes, static (chars, source) =>
            {
                var span = source.Span;
                for (var i = 0; i < span.Length; i++)
                {
                    var position = i * 3;
                    chars[position] = HexDigits[span[i] >> 4];
                    chars[position + 1] = HexDigits[span[i] & 0xF];
                    if (position + 2 < chars.Length)
                        chars[position + 2] = ' ';
                }
            });

    private static bool IsValidUtf8(BinaryData bytes)
    {
        try
        {
            StrictUtf8.GetCharCount(bytes.ToMemory().Span);
            return true;
        }
        catch (DecoderFallbackException)
        {
            return false;
        }
    }

    public bool Equals(MessageBody? other) =>
        other is not null && Type == other.Type && Bytes.ToMemory().Span.SequenceEqual(other.Bytes.ToMemory().Span);

    public override bool Equals(object? obj) => obj is MessageBody other && Equals(other);

    public override int GetHashCode()
    {
        var hash = new HashCode();
        hash.Add(Type);
        hash.AddBytes(Bytes.ToMemory().Span);
        return hash.ToHashCode();
    }
}
