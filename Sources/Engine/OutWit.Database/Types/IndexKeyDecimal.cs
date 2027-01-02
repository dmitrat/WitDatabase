using System.Buffers.Binary;

namespace OutWit.Database.Types;

/// <summary>
/// Writes a <see cref="decimal"/> as bytes that sort as the numbers do, one sequence of bytes for one
/// number.
/// </summary>
/// <remarks>
/// <para>
/// <b>In 15.1.0 and before, an index held the number as text.</b> Text sorts by digits, so <c>10.5</c> came
/// before <c>9</c> and <c>-1</c> before <c>-2</c>, and it keeps trailing zeros, so <c>1.5</c> and
/// <c>1.50</c> were two keys: a range left rows out, <c>MAX</c> was <c>999</c> where the table held
/// <c>1200</c>, and a <c>UNIQUE</c> column took the same number twice.
/// </para>
/// <para>
/// The form: one byte for the sign and the power of ten, then thirteen bytes for the digits. The digits
/// are brought to exactly 29 places, which is the longest a <see cref="decimal"/> has, so a number has
/// one form whatever its scale; 29 places take 97 bits. All fourteen bytes of a negative number are
/// inverted, because the larger its digits the smaller it is. Zero stands alone in the middle.
/// </para>
/// </remarks>
internal static class IndexKeyDecimal
{
    #region Constants

    /// <summary>The length of every key.</summary>
    public const int LENGTH = 1 + DIGITS_LENGTH;

    private const int DIGITS_LENGTH = 13;

    private const int PLACES = 29;

    private const int MAX_SCALE = 28;

    private const byte ZERO = 0x80;

    private static readonly UInt128 SMALLEST_OF_29_PLACES = Power(PLACES - 1);

    #endregion

    #region Functions

    /// <summary>
    /// Writes the key of a number.
    /// </summary>
    /// <param name="value">The number.</param>
    /// <param name="key">Where to write; exactly <see cref="LENGTH"/> bytes are written.</param>
    public static void Write(decimal value, Span<byte> key)
    {
        key = key[..LENGTH];
        key.Clear();

        Span<int> parts = stackalloc int[4];
        decimal.GetBits(value, parts);

        var digits = new UInt128((uint)parts[2], ((ulong)(uint)parts[1] << 32) | (uint)parts[0]);

        if (digits == UInt128.Zero)
        {
            key[0] = ZERO;
            return;
        }

        // The number is 0.DIGITS times ten to this power, once the digits fill all 29 places.
        var power = PLACES - ((parts[3] >> 16) & 0xFF);

        while (digits < SMALLEST_OF_29_PLACES)
        {
            digits *= 10;
            power--;
        }

        // From 1 to 57: the smallest number a decimal holds is 1e-28 and the largest has 29 places.
        key[0] = (byte)(ZERO + power + MAX_SCALE);

        Span<byte> wide = stackalloc byte[16];
        BinaryPrimitives.WriteUInt128BigEndian(wide, digits);
        wide[^DIGITS_LENGTH..].CopyTo(key[1..]);

        if (parts[3] >= 0)
            return;

        for (var i = 0; i < key.Length; i++)
            key[i] = (byte)~key[i];
    }

    #endregion

    #region Tools

    private static UInt128 Power(int places)
    {
        var result = UInt128.One;

        for (var i = 0; i < places; i++)
            result *= 10;

        return result;
    }

    #endregion
}
