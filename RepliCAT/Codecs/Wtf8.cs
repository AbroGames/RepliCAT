using System.Buffers;
using System.Text;
using System.Text.Unicode;

namespace RepliCAT.Codecs;

/// <summary>
/// Кодировка WTF-8: UTF-8, в котором одиночный суррогат кодируется своими тремя байтами
/// (<c>ED A0..BF 80..BF</c>), а не заменяется на U+FFFD. Поэтому любая строка передается без потерь.<br/>
/// Для строк без одиночных суррогатов байты совпадают с UTF-8. У каждой строки ровно одно представление:
/// пара суррогатов всегда кодируется четырьмя байтами, а две тройки байтов вместо нее считаются ошибкой.
/// </summary>
internal static class Wtf8
{
    private const int SurrogateByteCount = 3;

    /// <summary>
    /// Возвращает длину строки в байтах WTF-8.
    /// </summary>
    /// <param name="value">Строка</param>
    /// <returns>Число байт, которое запишет <see cref="GetBytes"/></returns>
    public static int GetByteCount(string value)
    {
        // UTF-8 считает одиночный суррогат как U+FFFD, а это те же три байта, что и сам суррогат в WTF-8
        return Encoding.UTF8.GetByteCount(value);
    }

    /// <summary>
    /// Кодирует строку в WTF-8.
    /// </summary>
    /// <param name="source">Строка, в том числе с одиночными суррогатами</param>
    /// <param name="destination">Буфер не меньше <see cref="GetByteCount"/> байт</param>
    /// <returns>Число записанных байт</returns>
    /// <exception cref="ArgumentException">Буфер слишком мал</exception>
    public static int GetBytes(ReadOnlySpan<char> source, Span<byte> destination)
    {
        int position = 0;
        while (true)
        {
            OperationStatus status = Utf8.FromUtf16(source, destination[position..], out int read, out int written,
                replaceInvalidSequences: false);
            position += written;
            if (status == OperationStatus.Done)
            {
                return position;
            }

            // Кроме одиночного суррогата, в UTF-16 некорректных данных не бывает
            if (status != OperationStatus.InvalidData || destination.Length - position < SurrogateByteCount)
            {
                throw new ArgumentException("Destination is too small.", nameof(destination));
            }

            char surrogate = source[read];
            destination[position++] = (byte)(0xE0 | (surrogate >> 12));
            destination[position++] = (byte)(0x80 | ((surrogate >> 6) & 0x3F));
            destination[position++] = (byte)(0x80 | (surrogate & 0x3F));
            source = source[(read + 1)..];
        }
    }

    /// <summary>
    /// Декодирует строку из WTF-8.
    /// </summary>
    /// <param name="source">Байты строки</param>
    /// <returns>Строка</returns>
    /// <exception cref="ReplicationFormatException">Байты не являются корректным WTF-8</exception>
    public static string GetString(ReadOnlySpan<byte> source)
    {
        return Utf8.IsValid(source) ? Encoding.UTF8.GetString(source) : GetStringWithSurrogates(source);
    }

    private static string GetStringWithSurrogates(ReadOnlySpan<byte> source)
    {
        // Символов UTF-16 никогда не больше, чем байт
        char[] rented = ArrayPool<char>.Shared.Rent(source.Length);
        try
        {
            int position = 0;
            while (true)
            {
                OperationStatus status = Utf8.ToUtf16(source, rented.AsSpan(position), out int read, out int written,
                    replaceInvalidSequences: false);
                position += written;
                if (status == OperationStatus.Done)
                {
                    return new string(rented, 0, position);
                }

                source = source[read..];
                if (status != OperationStatus.InvalidData || !TryReadSurrogate(source, out char surrogate) ||
                    (char.IsLowSurrogate(surrogate) && position > 0 && char.IsHighSurrogate(rented[position - 1])))
                {
                    throw new ReplicationFormatException("String contains an invalid byte sequence.");
                }

                rented[position++] = surrogate;
                source = source[SurrogateByteCount..];
            }
        }
        finally
        {
            ArrayPool<char>.Shared.Return(rented);
        }
    }

    private static bool TryReadSurrogate(ReadOnlySpan<byte> source, out char surrogate)
    {
        if (source.Length < SurrogateByteCount || source[0] != 0xED || (source[1] & 0xE0) != 0xA0 ||
            (source[2] & 0xC0) != 0x80)
        {
            surrogate = default;
            return false;
        }

        surrogate = (char)(0xD000 | ((source[1] & 0x3F) << 6) | (source[2] & 0x3F));
        return true;
    }
}
