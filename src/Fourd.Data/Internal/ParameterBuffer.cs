using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Text;

namespace Fourd.Data.Internal;

/// <summary>The text of a statement and the values of its parameters, the way fdn_execute() wants them.</summary>
internal sealed class ParameterBuffer
{
    private byte[] _data = [];
    private int _length;

    internal int Count { get; private set; }

    internal ReadOnlySpan<byte> Data => _data.AsSpan(0, _length);

    /// <summary>
    /// Writes ? for every placeholder and collects the values. 4D refuses to bind NULL (error 1110), so that is
    /// written into the statement instead.
    /// </summary>
    internal string Bind(SqlStatement statement, FourdParameterCollection parameters)
    {
        Count = 0;
        _length = 0;
        if (statement.Placeholders.Length == 0)
        {
            return statement.Text;
        }

        var text = new StringBuilder(statement.Text.Length);
        var done = 0;
        Dictionary<string, object>? streams = null;
        for (var i = 0; i < statement.Placeholders.Length; i++)
        {
            var placeholder = statement.Placeholders[i];
            var parameter = placeholder.Name is { } name ? parameters.Find(name) : parameters.At(statement.FirstPosition + i);
            text.Append(statement.Text, done, placeholder.Offset - done);
            done = placeholder.Offset + placeholder.Length;

            var value = parameter.GetSendValue();
            if (value is Stream stream)
            {
                // It can be read once, but its name can occur several times.
                streams ??= [];
                var key = placeholder.Name?.ToUpperInvariant() ?? $"?{i}";
                if (!streams.TryGetValue(key, out var bytes))
                {
                    using var copy = new MemoryStream();
                    stream.CopyTo(copy);
                    streams.Add(key, bytes = copy.ToArray());
                }
                value = bytes;
            }
            if (value is null)
            {
                text.Append("NULL");
            }
            else
            {
                text.Append('?');
                Write(value);
                Count++;
            }
        }
        text.Append(statement.Text, done, statement.Text.Length - done);
        return text.ToString();
    }

    /// <summary>Accepts what <see cref="FourdParameter.GetSendValue"/> returns.</summary>
    private void Write(object value)
    {
        switch (value)
        {
            case bool b:
                BinaryPrimitives.WriteInt16LittleEndian(Fixed(WireType.Boolean, 2), b ? (short)1 : (short)0);
                break;
            case int i:
                BinaryPrimitives.WriteInt32LittleEndian(Fixed(WireType.Long, 4), i);
                break;
            case long l:
                BinaryPrimitives.WriteInt64LittleEndian(Fixed(WireType.Long8, 8), l);
                break;
            case double d:
                BinaryPrimitives.WriteDoubleLittleEndian(Fixed(WireType.Real, 8), d);
                break;
            case DateTime t:
            {
                var span = Fixed(WireType.Time, 8);
                BinaryPrimitives.WriteInt16LittleEndian(span, (short)t.Year);
                span[2] = (byte)t.Month;
                span[3] = (byte)t.Day;
                BinaryPrimitives.WriteUInt32LittleEndian(span[4..], (uint)(t.TimeOfDay.Ticks / TimeSpan.TicksPerMillisecond));
                break;
            }
            case TimeSpan t:
                BinaryPrimitives.WriteInt64LittleEndian(Fixed(WireType.Duration, 8), t.Ticks / TimeSpan.TicksPerMillisecond);
                break;
            case string s:
                MemoryMarshal.AsBytes(s.AsSpan()).CopyTo(Variable(WireType.String, s.Length, 2));
                break;
            case ReadOnlyMemory<byte> bytes:
                bytes.Span.CopyTo(Variable(WireType.Blob, bytes.Length, 1));
                break;
            case byte[] bytes:
                bytes.CopyTo(Variable(WireType.Blob, bytes.Length, 1));
                break;
            default:
                throw new NotSupportedException($"A parameter of type {value.GetType()} cannot be sent to 4D.");
        }
    }

    private Span<byte> Fixed(WireType type, int size)
    {
        var span = Reserve(4 + size);
        BinaryPrimitives.WriteInt32LittleEndian(span, (int)type);
        return span[4..];
    }

    private Span<byte> Variable(WireType type, int units, int unitSize)
    {
        var span = Reserve(checked(8 + units * unitSize));
        BinaryPrimitives.WriteInt32LittleEndian(span, (int)type);
        BinaryPrimitives.WriteInt32LittleEndian(span[4..], units);
        return span[8..];
    }

    private Span<byte> Reserve(int size)
    {
        var needed = checked(_length + size);
        if (needed > _data.Length)
        {
            Array.Resize(ref _data, (int)Math.Min(Array.MaxLength, Math.Max(needed, Math.Max(256L, _data.Length * 2L))));
        }
        var span = _data.AsSpan(_length, size);
        _length = needed;
        return span;
    }
}
